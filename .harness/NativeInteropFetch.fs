namespace Ghcp.Harness

module NativeInteropFetch =

    open System
    open System.Buffers
    open System.IO
    open System.IO.Compression
    open System.Net.Http
    open System.Reflection.PortableExecutable
    open System.Security.Cryptography
    open System.Text.Json
    open System.Threading

    type Pin =
        { Rid: string
          ZipPath: string
          Length: int
          FileHash: string
          PrefixHash: string
          UnsignedHash: string }

    let cache root = Path.Combine(root, "artifacts", "msalruntime")

    let private isSemver (text: string) =
        if String.IsNullOrEmpty text then
            false
        else
            match Version.TryParse text with
            | true, version ->
                version.Major >= 0
                && version.Minor >= 0
                && version.Build >= 0
                && version.Revision = -1
                && String.Equals(text, version.ToString(), StringComparison.Ordinal)
            | _ -> false

    let private isLowerSha256 (text: string) =
        if String.IsNullOrEmpty text || text.Length <> 64 then
            false
        else
            try
                String.Equals(Convert.ToHexStringLower(Convert.FromHexString text), text, StringComparison.Ordinal)
            with :? FormatException ->
                false

    let readPins root =
        let path = Path.Combine(root, ".harness", "msal-pins.json")
        use document = JsonDocument.Parse(File.ReadAllText path, JsonDocumentOptions(AllowDuplicateProperties = false))
        let manifest = document.RootElement
        let version = manifest.GetProperty("version").GetString()
        let packageSha256 = manifest.GetProperty("packageSha256").GetString()
        let entries =
            [ for item in manifest.GetProperty("entries").EnumerateArray() ->
                { Rid = item.GetProperty("rid").GetString()
                  ZipPath = item.GetProperty("zipPath").GetString()
                  Length = item.GetProperty("length").GetInt32()
                  FileHash = item.GetProperty("fileSha256").GetString()
                  PrefixHash = item.GetProperty("prefixSha256").GetString()
                  UnsignedHash = item.GetProperty("unsignedImageSha256").GetString() } ]
        if (entries |> List.map (fun pin -> pin.Rid) |> List.sort) <> [ "win-arm64"; "win-x64" ] then
            failwith "Cannot read both msalruntime RID pins"
        elif not (isSemver version) then
            failwith "Invalid msalruntime version pin"
        elif not (isLowerSha256 packageSha256) then
            failwith "Invalid msalruntime packageSha256 pin"
        else
            for pin in entries do
                if String.IsNullOrWhiteSpace pin.ZipPath then
                    failwithf "Invalid msalruntime %s zipPath pin" pin.Rid
                if pin.Length < 4096 then
                    failwithf "Invalid msalruntime %s length pin" pin.Rid
                if not (isLowerSha256 pin.FileHash) then
                    failwithf "Invalid msalruntime %s fileSha256 pin" pin.Rid
                if not (isLowerSha256 pin.PrefixHash) then
                    failwithf "Invalid msalruntime %s prefixSha256 pin" pin.Rid
                if not (isLowerSha256 pin.UnsignedHash) then
                    failwithf "Invalid msalruntime %s unsignedImageSha256 pin" pin.Rid
            version, packageSha256, entries

    let hash (buffer: byte array) =
        Convert.ToHexStringLower(SHA256.HashData buffer)

    let unsignedHash (bytes: byte array) (offset: int) =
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
                    let image = System.GC.AllocateUninitializedArray<byte>(int finish)
                    Array.Copy(bytes, offset, image, 0, int finish)
                    Array.Clear(image, headers.PEHeaderStartOffset + 64, 4)
                    Array.Clear(image, certificate, 8)
                    Some(hash image)
        with :? BadImageFormatException -> None

    let run root feed =
        let version, packageHash, pins = readPins root
        let filename = sprintf "microsoft.identity.client.nativeinterop.%s.nupkg" version
        let defaultUrl = sprintf "https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/%s/%s" version filename
        let url = Uri(defaultArg feed defaultUrl, UriKind.Absolute)
        if url.Scheme <> Uri.UriSchemeHttps then failwith "msalruntime-fetch requires an HTTPS feed"

        use deadline = new CancellationTokenSource(TimeSpan.FromSeconds 120.)
        use client = new HttpClient(Timeout = Timeout.InfiniteTimeSpan)
        use response =
            client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .GetAwaiter().GetResult()
        response.EnsureSuccessStatusCode() |> ignore
        use stream = response.Content.ReadAsStream()
        use data = new MemoryStream()
        let limit = 64 * 1024 * 1024
        let buffer = ArrayPool<byte>.Shared.Rent 65536

        try
            let mutable count = stream.ReadAsync(buffer, 0, buffer.Length, deadline.Token).GetAwaiter().GetResult()
            while count > 0 do
                if data.Length + int64 count > int64 limit then failwith "msalruntime nupkg exceeds 64 MiB"
                data.Write(buffer, 0, count)
                count <- stream.ReadAsync(buffer, 0, buffer.Length, deadline.Token).GetAwaiter().GetResult()
        finally
            ArrayPool<byte>.Shared.Return buffer

        let packageBytes = data.ToArray()
        if hash packageBytes <> packageHash then failwith "msalruntime nupkg pin mismatch"
        use packageStream = new MemoryStream(packageBytes, false)
        use zip = new ZipArchive(packageStream, ZipArchiveMode.Read, true)
        let staging = Directory.CreateTempSubdirectory("ghcp-msal-fetch-")

        try
            let verified =
                [ for pin in pins ->
                    let entry = zip.GetEntry pin.ZipPath
                    if isNull entry || entry.Length <> int64 pin.Length then failwithf "%s entry length mismatch" pin.Rid
                    use input = entry.Open()
                    let bytes = System.GC.AllocateUninitializedArray<byte>(pin.Length)
                    input.ReadExactly bytes
                    if input.ReadByte() <> -1 then failwithf "%s inflated length mismatch" pin.Rid
                    if bytes.Length < 4096 then failwithf "%s image length mismatch" pin.Rid
                    let prefix = System.GC.AllocateUninitializedArray<byte>(4096)
                    Array.Copy(bytes, 0, prefix, 0, 4096)
                    if hash bytes <> pin.FileHash
                       || hash prefix <> pin.PrefixHash
                       || unsignedHash bytes 0 <> Some pin.UnsignedHash then
                        failwithf "%s image pin mismatch" pin.Rid
                    let staged = Path.Combine(staging.FullName, pin.Rid, Path.GetFileName pin.ZipPath)
                    Directory.CreateDirectory(Path.GetDirectoryName staged) |> ignore
                    File.WriteAllBytes(staged, bytes)
                    pin, staged ]

            let directory = cache root
            Directory.CreateDirectory directory |> ignore
            File.WriteAllBytes(Path.Combine(directory, filename), packageBytes)
            for pin, staged in verified do
                let ridDirectory = Path.Combine(directory, pin.Rid)
                Directory.CreateDirectory ridDirectory |> ignore
                let target = Path.Combine(ridDirectory, Path.GetFileName pin.ZipPath)
                File.Copy(staged, target, true)
                printfn "%s: %d bytes; file, prefix and unsigned-image SHA-256 pins match" pin.Rid pin.Length
            printfn "%s: %d bytes; nupkg SHA-256 pin matches (%O)" version packageBytes.Length url
        finally
            Directory.Delete(staging.FullName, recursive = true)
