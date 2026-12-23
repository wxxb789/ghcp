namespace Ghcp.Harness

module DependencyGuard =

    open System
    open System.IO
    open System.IO.Enumeration
    open System.Collections.Generic
    open System.Text

    type Finding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let trackedFindings root =
        Repo.trackedFiles root
        |> List.filter (fun path ->
            let name = Path.GetFileName path
            let extension = Path.GetExtension name
            let documentation =
                String.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase)
                || String.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)
            not documentation
            && (FileSystemName.MatchesSimpleExpression("msalruntime*".AsSpan(), name.AsSpan(), ignoreCase = true)
                || (FileSystemName.MatchesSimpleExpression("microsoft.identity.*.nupkg".AsSpan(), name.AsSpan(), ignoreCase = true))))
        |> List.map (fun path ->
            { Rule = "DEPEND.tracked-native"; Path = path; Line = 0; Message = "prohibited tracked native artifact" })

    let private moduleBytes =
        use stream = new MemoryStream(Encoding.UTF8.GetBytes "Microsoft.Identity.Client.NativeInterop.dll", false)
        let reader = new BinaryReader(stream)
        let values = ResizeArray<int>()
        while stream.Position < stream.Length do
            values.Add(int (reader.ReadByte()))
        List.ofSeq values

    let private readBytes path =
        let length = int (FileInfo(path).Length)
        let bytes = System.GC.AllocateUninitializedArray<byte> length
        use stream = File.OpenRead path
        stream.ReadExactly bytes
        bytes

    let private containsModule (bytes: byte array) =
        let pattern = List.toArray moduleBytes
        let patternLength = pattern.Length
        use stream = new MemoryStream(bytes, false)
        let reader = new BinaryReader(stream)
        let mutable matched = 0
        let mutable found = false
        while not found && stream.Position < stream.Length do
            let current = int (reader.ReadByte())
            if current = pattern.[matched] then
                matched <- matched + 1
                if matched = patternLength then found <- true
            elif current = pattern.[0] then
                matched <- 1
            else
                matched <- 0
        found

    let private containsPinnedImage (pins: NativeInteropFetch.Pin list) (bytes: byte array) =
        let prefixes = pins |> List.map (fun pin -> pin.PrefixHash) |> set
        let unsigned = pins |> List.map (fun pin -> pin.UnsignedHash) |> set
        let length = bytes.Length
        use stream = new MemoryStream(bytes, false)
        let reader = new BinaryReader(stream)
        let mutable previous = -1
        let mutable index = 0
        let mutable found = false
        while not found && index < length do
            let current = int (reader.ReadByte())
            if previous = 0x4D && current = 0x5A then
                let offset = index - 1
                if offset <= length - 64 then
                    let saved = stream.Position
                    stream.Position <- int64 offset + 60L
                    let pe = reader.ReadInt32()
                    let peOffset = int64 offset + int64 pe
                    if pe >= 64 && peOffset >= 0L && peOffset <= int64 length - 4L then
                        stream.Position <- peOffset
                        let signature = reader.ReadUInt32()
                        if signature = 0x4550u then
                            let prefixMatch =
                                offset <= length - 4096
                                && (let prefix = System.GC.AllocateUninitializedArray<byte> 4096
                                    Array.Copy(bytes, offset, prefix, 0, 4096)
                                    prefixes.Contains(NativeInteropFetch.hash prefix))
                            found <-
                                prefixMatch
                                || (NativeInteropFetch.unsignedHash bytes offset |> Option.exists unsigned.Contains)
                    stream.Position <- saved
            previous <- current
            index <- index + 1
        found

    let binaryFindings (root: string) (directory: string) : Finding list =
        let _, _, pins = NativeInteropFetch.readPins root
        let options = EnumerationOptions(RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = enum<FileAttributes> 0)

        [ for pattern in [ "msalruntime*"; "microsoft.identity.client*" ] do
              for path in Directory.EnumerateFiles(directory, pattern, options) do
                  yield
                      { Rule = "DEPEND.prohibited-binary"
                        Path = PathText.relative (RepoPath.wrap directory) (RepoPath.wrap path)
                        Line = 0
                        Message = "prohibited published file name" }
          for path in Directory.EnumerateFiles(directory, "*", options) do
              let file = Path.GetFileName path
              if
                  String.Equals(file, "ghcp", StringComparison.OrdinalIgnoreCase)
                  || String.Equals(file, "ghcp.exe", StringComparison.OrdinalIgnoreCase)
              then
                  let bytes = readBytes path
                  let message =
                      if containsModule bytes then
                          Some "compiled-in NativeInterop module"
                      elif containsPinnedImage pins bytes then
                          Some "embedded pinned msalruntime image"
                      else None
                  match message with
                  | Some text ->
                      yield
                          { Rule = "DEPEND.prohibited-binary"
                            Path = PathText.relative (RepoPath.wrap directory) (RepoPath.wrap path)
                            Line = 0
                            Message = text }
                  | None -> () ]
        |> List.sortBy _.Path
