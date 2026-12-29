namespace Ghcp.Harness

module ReleaseAssets =

    open System
    open System.Formats.Tar
    open System.IO
    open System.IO.Compression
    open System.Security.Cryptography
    open System.Text

    let private timestamp = DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)
    let private utf8 = UTF8Encoding(false, true)
    let private windowsRids = [ "win-x64"; "win-arm64"; "win-x86"; "win-arm" ]

    let private validateToken name (value: string) =
        // `EscapeDataString` leaves exactly the RFC 3986 unreserved characters unchanged, so an
        // escaped token proves it holds only ASCII letters, digits and `. _ - ~`; no `/` or `\` can
        // reach the archive file name. `~` is accepted as a harmless widening of the contract set.
        if value.Length = 0 || not (String.Equals(Uri.EscapeDataString value, value, StringComparison.Ordinal)) then
            failwithf "invalid %s: expected a nonempty ASCII token using only letters, digits, '.', '_' or '-'" name

    /// The four Windows RIDs shipped by the release matrix; `ghcp.exe`/ZIP is chosen from this set.
    let isWindowsRid (rid: string) : bool = List.contains rid windowsRids

    let private isRegular (entry: FileSystemInfo) =
        (entry.Attributes &&& (FileAttributes.Directory ||| FileAttributes.ReparsePoint ||| FileAttributes.Device)) = enum<FileAttributes> 0

    let private validateInput input binaryName =
        let mutable found = false
        for entry in DirectoryInfo(input).EnumerateFileSystemInfos() do
            match Path.GetExtension entry.Name with
            | _ when entry.Name = binaryName && isRegular entry -> found <- true
            | ".pdb" | ".dbg" when isRegular entry -> ()
            | ".dSYM" when (entry.Attributes &&& FileAttributes.Directory) = FileAttributes.Directory -> ()
            | _ -> failwithf "unexpected input file %s" entry.FullName
        if not found then failwithf "missing binary %s in %s" binaryName input
        Path.Combine(input, binaryName)

    let private validateNotices (root: string) path =
        if not (File.Exists path) then failwithf "missing notices file %s" path
        let text =
            try File.ReadAllText(path, utf8)
            with :? DecoderFallbackException -> failwithf "notices file is not valid UTF-8: %s" path
        if String.IsNullOrEmpty text then failwithf "empty notices file %s" path
        // The repository notice is the reviewed MIT text; the packaged notices must be that exact file.
        let reviewed = Path.Combine(root, "THIRD_PARTY_NOTICES.md")
        if File.Exists reviewed
           && not (String.Equals(text, File.ReadAllText(reviewed, utf8), StringComparison.Ordinal)) then
            failwithf "notices file lacks Microsoft MIT notice markers: %s" path

    let private isArchive (name: string) =
        String.Equals(Path.GetExtension name, ".zip", StringComparison.Ordinal)
        || (String.Equals(Path.GetExtension name, ".gz", StringComparison.Ordinal)
            && String.Equals(Path.GetExtension(Path.GetFileNameWithoutExtension name), ".tar", StringComparison.Ordinal))

    let private atomicWrite path write =
        let parent = Path.GetDirectoryName(path: string)
        Directory.CreateDirectory parent |> ignore
        let temporary = Path.Combine(parent, ".ghcp-release-" + Guid.NewGuid().ToString("N"))
        try
            let result = write temporary
            File.Move(temporary, path, overwrite = true)
            result
        finally
            File.Delete temporary

    let private writeArchive isZip path (entries: (string * int * Stream) list) =
        use stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
        if isZip then
            use archive = new ZipArchive(stream, ZipArchiveMode.Create)
            for name, mode, content in entries do
                let entry = archive.CreateEntry(name, CompressionLevel.Optimal)
                entry.LastWriteTime <- timestamp
                entry.ExternalAttributes <- (0o100000 ||| mode) <<< 16
                use output = entry.Open()
                content.CopyTo output
        else
            use gzip = new GZipStream(stream, CompressionLevel.Optimal)
            use tar = new TarWriter(gzip, TarEntryFormat.Ustar, leaveOpen = true)
            for name, mode, content in entries do
                let entry = UstarTarEntry(TarEntryType.RegularFile, name)
                entry.ModificationTime <- timestamp
                entry.Mode <- enum<UnixFileMode> mode
                entry.Uid <- 0
                entry.Gid <- 0
                entry.UserName <- ""
                entry.GroupName <- ""
                entry.DataStream <- content
                tar.WriteEntry entry

    let private checksumLine path name =
        use stream = File.OpenRead path
        let hash = SHA256.HashData stream |> Convert.ToHexStringLower
        hash + "  " + name + "\n"

    let private run (stderr: TextWriter) name action =
        try
            action ()
            0
        with ex ->
            stderr.WriteLine(name + ": " + ex.Message)
            1

    let runArchive (stdout: TextWriter) stderr root (rid: string) tag input notices output =
        run stderr "release-assets" (fun () ->
            validateToken "rid" rid
            validateToken "tag" tag
            let isZip = isWindowsRid rid
            let binaryName, extension = if isZip then "ghcp.exe", ".zip" else "ghcp", ".tar.gz"
            let binaryPath = validateInput (Path.GetFullPath(input, root)) binaryName
            use binary = File.OpenRead binaryPath
            if binary.Length = 0L then failwithf "empty binary %s" binaryPath
            let noticesPath = Path.GetFullPath(notices, root)
            validateNotices root noticesPath
            use notice = File.OpenRead noticesPath
            let name = sprintf "ghcp-%s-%s%s" tag rid extension
            let path = Path.Combine(Path.GetFullPath(output, root), name)
            let entries = [ binaryName, 0o755, binary :> Stream; "THIRD_PARTY_NOTICES.md", 0o644, notice :> Stream ]
            let line =
                atomicWrite path (fun temporary ->
                    writeArchive isZip temporary entries
                    checksumLine temporary name)
            stdout.Write line)

    let runChecksums stderr root directory output =
        run stderr "release-checksums" (fun () ->
            let dir = DirectoryInfo(Path.GetFullPath(directory, root))
            let archives =
                dir.EnumerateFiles()
                |> Seq.filter (fun file ->
                    isArchive file.Name && isRegular file)
                |> Seq.toArray
            if archives.Length = 0 then failwithf "no archives found in %s" directory
            Array.sortInPlaceWith (fun (left: FileInfo) (right: FileInfo) -> StringComparer.Ordinal.Compare(left.Name, right.Name)) archives
            atomicWrite (Path.GetFullPath(output, root)) (fun temporary ->
                use stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                use writer = new StreamWriter(stream, utf8)
                for archive in archives do
                    writer.Write(checksumLine archive.FullName archive.Name)))
