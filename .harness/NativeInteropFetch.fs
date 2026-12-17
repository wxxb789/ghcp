namespace Ghcp.Harness

module NativeInteropFetch =

    open System
    open System.IO
    open System.IO.Compression
    open System.Net.Http
    open System.Reflection.PortableExecutable
    open System.Security.Cryptography
    open System.Text.RegularExpressions

    type Pin =
        { Rid: string
          ZipPath: string
          Length: int
          FileHash: string
          PrefixHash: string
          UnsignedHash: string }

    let cache root = Path.Combine(root, "artifacts", "msalruntime")

    let readPins root =
        let pins = File.ReadAllText(Path.Combine(root, "src/Ghcp/Platform/Windows/MsalRuntimePins.cs"))
        let constant name pattern =
            let hit = Regex.Match(pins, "const string " + name + " = \"(" + pattern + ")\";")
            if not hit.Success then failwithf "Cannot read msalruntime %s pin" name
            hit.Groups.[1].Value

        let entries =
            Regex.Matches(pins, """new\(\s*"(win-(?:x64|arm64))",\s*"(runtimes/[^"]+)",\s*(\d+),\s*"([a-f0-9]{64})",\s*"([a-f0-9]{64})",\s*"([a-f0-9]{64})"\);""")
            |> Seq.cast<Match>
            |> Seq.map (fun m ->
                { Rid = m.Groups.[1].Value
                  ZipPath = m.Groups.[2].Value
                  Length = Int32.Parse m.Groups.[3].Value
                  FileHash = m.Groups.[4].Value
                  PrefixHash = m.Groups.[5].Value
                  UnsignedHash = m.Groups.[6].Value })
            |> Seq.toList

        if (entries |> List.map (fun pin -> pin.Rid) |> List.sort) <> [ "win-arm64"; "win-x64" ] then
            failwith "Cannot read both msalruntime RID pins"

        constant "Version" @"\d+\.\d+\.\d+", constant "PackageSha256" "[a-f0-9]{64}", entries

    let hash (buffer: ReadOnlySpan<byte>) =
        Convert.ToHexStringLower(SHA256.HashData buffer)

    let unsignedHash (bytes: byte array) offset =
        try
            use source = new MemoryStream(bytes, offset, bytes.Length - offset)
            use pe = new PEReader(source)
            let headers = pe.PEHeaders
            let header = headers.PEHeader
            if isNull header then None
            else
                let finish =
                    headers.SectionHeaders
                    |> Seq.fold (fun size section -> max size (int64 section.PointerToRawData + int64 section.SizeOfRawData))
                        (int64 header.SizeOfHeaders)
                let certificate = headers.PEHeaderStartOffset + (if header.Magic = PEMagic.PE32Plus then 144 else 128)
                if finish < int64 certificate + 8L || finish > int64 source.Length then None
                else
                    let image = bytes.AsSpan(offset, int finish).ToArray()
                    image.AsSpan(headers.PEHeaderStartOffset + 64, 4).Clear()
                    image.AsSpan(certificate, 8).Clear()
                    Some(hash (ReadOnlySpan image))
        with :? BadImageFormatException -> None

    let run root feed =
        let version, packageHash, pins = readPins root
        let filename = sprintf "microsoft.identity.client.nativeinterop.%s.nupkg" version
        let defaultUrl = sprintf "https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/%s/%s" version filename
        let url = Uri(defaultArg feed defaultUrl, UriKind.Absolute)
        if url.Scheme <> Uri.UriSchemeHttps then failwith "msalruntime-fetch requires an HTTPS feed"

        use client = new HttpClient(Timeout = TimeSpan.FromSeconds 120.)
        use response = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult()
        response.EnsureSuccessStatusCode() |> ignore
        use stream = response.Content.ReadAsStream()
        use data = new MemoryStream()
        let limit = 64 * 1024 * 1024
        let buffer = Array.zeroCreate<byte> 65536
        let mutable count = stream.Read(buffer, 0, buffer.Length)
        while count > 0 do
            if data.Length + int64 count > int64 limit then failwith "msalruntime nupkg exceeds 64 MiB"
            data.Write(buffer, 0, count)
            count <- stream.Read(buffer, 0, buffer.Length)
        if hash (ReadOnlySpan(data.GetBuffer(), 0, int data.Length)) <> packageHash then
            failwith "msalruntime nupkg pin mismatch"
        data.Position <- 0L
        use zip = new ZipArchive(data, ZipArchiveMode.Read, true)
        let verified =
            pins |> List.map (fun pin ->
                let entry = zip.GetEntry pin.ZipPath
                if isNull entry || entry.Length <> int64 pin.Length then failwithf "%s entry length mismatch" pin.Rid
                use input = entry.Open()
                let bytes = Array.zeroCreate<byte> pin.Length
                input.ReadExactly bytes
                if input.ReadByte() <> -1 then failwithf "%s inflated length mismatch" pin.Rid
                if bytes.Length < 4096 || hash (ReadOnlySpan bytes) <> pin.FileHash
                   || hash (ReadOnlySpan(bytes, 0, 4096)) <> pin.PrefixHash
                   || unsignedHash bytes 0 <> Some pin.UnsignedHash then
                    failwithf "%s image pin mismatch" pin.Rid
                pin, bytes)

        let directory = cache root
        Directory.CreateDirectory directory |> ignore
        File.WriteAllBytes(Path.Combine(directory, filename), data.ToArray())
        for pin, bytes in verified do
            let ridDirectory = Path.Combine(directory, pin.Rid)
            Directory.CreateDirectory ridDirectory |> ignore
            File.WriteAllBytes(Path.Combine(ridDirectory, Path.GetFileName pin.ZipPath), bytes)
            printfn "%s: %d bytes; file, prefix and unsigned-image SHA-256 pins match" pin.Rid bytes.Length
        printfn "%s: %d bytes; nupkg SHA-256 pin matches (%O)" version data.Length url
