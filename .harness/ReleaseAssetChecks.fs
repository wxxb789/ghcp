namespace Ghcp.Harness

module ReleaseAssetChecks =

    open System
    open System.Formats.Tar
    open System.IO
    open System.IO.Compression
    open System.Security.Cryptography
    open System.Text

    let require condition detail = if not condition then failwith detail

    let private noticesName = "THIRD_PARTY_NOTICES.md"
    let private expectedTime = DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)

    let hashStream (source: Stream) : string =
        SHA256.HashData source |> Convert.ToHexStringLower

    let sameBytes (first: string) (second: string) : bool =
        let firstInfo, secondInfo = FileInfo first, FileInfo second
        firstInfo.Length = secondInfo.Length
        && (use left = File.OpenRead first
            use right = File.OpenRead second
            String.Equals(hashStream left, hashStream right, StringComparison.Ordinal))

    /// Verifies one archive entry against the file whose bytes it must carry.
    let assertEntryMatchesFile (length: int64) (source: Stream) (expectedPath: string) (expectedLength: int64) : unit =
        require (length = expectedLength) "archive entry has the wrong length"
        use expected = File.OpenRead expectedPath
        require (String.Equals(hashStream source, hashStream expected, StringComparison.Ordinal))
            "archive entry bytes do not match the input file"

    let assertNotices (expectedPath: string) length source =
        assertEntryMatchesFile length source expectedPath (FileInfo expectedPath).Length
        let text = File.ReadAllText expectedPath
        require (ReleaseText.contains text "Copyright (c) Microsoft Corporation"
                 && ReleaseText.contains text "Licensed under the MIT License")
            "archive notices lack the Microsoft MIT notice"

    let assertArchive path binaryName binaryPath noticesPath =
        let checkName actual expected =
            require (actual = expected) (sprintf "archive entry %s is missing or out of order (found %s)" expected actual)
        let checkTime valid name =
            require valid (sprintf "archive mtime for %s is not 2020-01-01T00:00:00Z" name)
        use stream = File.OpenRead path
        if Path.GetExtension path = ".zip" then
            use zip = new ZipArchive(stream, ZipArchiveMode.Read)
            let checkEntry index name mode check =
                require (zip.Entries.Count > index) (sprintf "missing %s archive entry" name)
                let entry = zip.Entries[index]
                checkName entry.FullName name
                // ZIP stores the fixed DOS timestamp without an offset.
                checkTime (entry.LastWriteTime.DateTime = expectedTime.DateTime) name
                require ((entry.ExternalAttributes >>> 16) &&& 0o7777 = mode) (sprintf "archive mode for %s is not %o" name mode)
                use content = entry.Open()
                check entry.Length content
            checkEntry 0 binaryName 0o755 (fun length content ->
                assertEntryMatchesFile length content binaryPath (FileInfo binaryPath).Length)
            checkEntry 1 noticesName 0o644 (assertNotices noticesPath)
            require (zip.Entries.Count = 2) "archive contains unexpected extra entries"
        else
            use gzip = new GZipStream(stream, CompressionMode.Decompress)
            use tar = new TarReader(gzip)
            let checkEntry name mode check =
                match tar.GetNextEntry() with
                | null -> failwithf "missing %s archive entry" name
                | entry ->
                    checkName entry.Name name
                    checkTime (entry.ModificationTime = expectedTime) name
                    require (entry.EntryType = TarEntryType.RegularFile) (sprintf "%s is not a regular tar entry" name)
                    require (int entry.Mode = mode) (sprintf "archive mode for %s is not %o" name mode)
                    let owner = entry :?> PosixTarEntry
                    require (owner.Uid = 0 && owner.Gid = 0 && owner.UserName = "" && owner.GroupName = "")
                        (sprintf "archive owner for %s is not normalized" name)
                    check entry.Length entry.DataStream
            checkEntry binaryName 0o755 (fun length content ->
                assertEntryMatchesFile length content binaryPath (FileInfo binaryPath).Length)
            checkEntry noticesName 0o644 (assertNotices noticesPath)
            require (isNull (tar.GetNextEntry())) "archive contains unexpected extra entries"

    let hashLine path =
        use stream = File.OpenRead path
        sprintf "%s  %s\n" (hashStream stream) (Path.GetFileName path)
