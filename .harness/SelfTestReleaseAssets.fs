namespace Ghcp.Harness

module SelfTestReleaseAssets =

    open System
    open System.IO
    open System.Text
    open ReleaseAssetChecks

    [<Literal>]
    let SuiteName = "release-assets"

    let private runCase name action =
        name, lazy (
            let scratch = Directory.CreateTempSubdirectory("ghcp-selftest-release-")
            try
                try true, action scratch.FullName
                with ex -> false, ex.Message
            finally scratch.Delete(recursive = true))

    let private archive root =
        let binary = [| 0uy; 42uy; 255uy |]
        let noticeText = "Copyright (c) Microsoft Corporation\nLicensed under the MIT License\n©\n"
        let input = Path.Combine(root, "input")
        let notices = Path.Combine(root, "notice.md")
        let first = Path.Combine(root, "first")
        let second = Path.Combine(root, "second")
        Directory.CreateDirectory input |> ignore
        File.WriteAllText(notices, noticeText)
        File.WriteAllText(Path.Combine(root, "THIRD_PARTY_NOTICES.md"), noticeText)

        let run rid tag output =
            use stdout = new StringWriter()
            use stderr = new StringWriter()
            let status = ReleaseAssets.runArchive stdout stderr root rid tag input notices output
            status, stdout.ToString(), stderr.ToString()

        let build rid extension output =
            let status, stdout, stderr = run rid "v1" output
            require (status = 0 && stderr = "") ("archive creation failed: " + stderr)
            let path = Path.Combine(output, sprintf "ghcp-v1-%s%s" rid extension)
            require (Directory.GetFileSystemEntries output |> Array.contains path) (sprintf "missing %s release archive" rid)
            require (stdout = hashLine path) "archive stdout is not the lowercase SHA-256, two spaces and filename followed by LF"
            path, stdout

        let reject rid tag detail expected =
            let status, stdout, stderr = run rid tag first
            require (status = 1 && stdout = "" && String.Equals(stderr, expected + Environment.NewLine, StringComparison.Ordinal)) detail

        File.WriteAllBytes(Path.Combine(input, "unused.dbg"), binary)
        File.WriteAllBytes(Path.Combine(input, "unused.pdb"), binary)
        Directory.CreateDirectory(Path.Combine(input, "unused.dSYM")) |> ignore
        Directory.CreateDirectory second |> ignore
        for rid, binaryName, extension in [ "win-x64", "ghcp.exe", ".zip"; "linux-x64", "ghcp", ".tar.gz" ] do
            let binaryPath = Path.Combine(input, binaryName)
            File.WriteAllBytes(binaryPath, binary)
            let path, stdout = build rid extension first
            assertArchive path binaryName binaryPath notices
            File.WriteAllText(Path.Combine(second, Path.GetFileName path), "stale archive")
            let again, secondStdout = build rid extension second
            require (secondStdout = stdout && sameBytes path again) "second archive build is not byte-identical"
            File.Delete binaryPath

        reject "win-x64" "v1" "release-assets did not diagnose a missing binary" ("release-assets: missing binary ghcp.exe in " + input)
        let binaryPath = Path.Combine(input, "ghcp.exe")
        File.WriteAllBytes(binaryPath, [||])
        reject "win-x64" "v1" "release-assets did not diagnose an empty binary" ("release-assets: empty binary " + binaryPath)
        File.WriteAllBytes(binaryPath, binary)
        File.Delete notices
        reject "win-x64" "v1" "release-assets did not diagnose a missing notices file" ("release-assets: missing notices file " + notices)
        File.WriteAllText(notices, "")
        reject "win-x64" "v1" "release-assets did not diagnose an empty notices file" ("release-assets: empty notices file " + notices)
        File.WriteAllText(notices, "Copyright (c) Microsoft Corporation")
        reject "win-x64" "v1" "release-assets did not diagnose unmarked notices" ("release-assets: notices file lacks Microsoft MIT notice markers: " + notices)
        File.WriteAllText(notices, noticeText)
        use invalid = new FileStream(notices, FileMode.Append, FileAccess.Write, FileShare.None)
        invalid.WriteByte(0xffuy)
        invalid.Dispose()
        reject "win-x64" "v1" "release-assets accepted invalid UTF-8 notices" ("release-assets: notices file is not valid UTF-8: " + notices)
        File.WriteAllText(notices, noticeText)
        let unexpected = Path.Combine(input, "msalruntime.dll")
        File.WriteAllBytes(unexpected, binary)
        reject "win-x64" "v1" "release-assets did not reject unexpected msalruntime.dll" ("release-assets: unexpected input file " + unexpected)
        File.Delete unexpected
        reject "win/.." "v1" "release-assets accepted an unsafe rid" "release-assets: invalid rid: expected a nonempty ASCII token using only letters, digits, '.', '_' or '-'"
        reject "win-x64" "v1 tag" "release-assets accepted an unsafe tag" "release-assets: invalid tag: expected a nonempty ASCII token using only letters, digits, '.', '_' or '-'"
        "ZIP and tar.gz entries, fixed metadata, repeatability, SHA-256 and invalid-input diagnostics"

    let private checksums root =
        let input = Path.Combine(root, "input")
        let output = Path.Combine(root, "nested", "SHA256SUMS")
        Directory.CreateDirectory input |> ignore
        let run () =
            use stderr = new StringWriter()
            let status = ReleaseAssets.runChecksums stderr root input output
            status, stderr.ToString()
        let expectEmpty detail =
            let status, stderr = run ()
            let expected = "release-checksums: no archives found in " + input + Environment.NewLine
            require (status = 1 && stderr = expected && not (File.Exists output)) detail
        expectEmpty "release-checksums did not reject an empty directory"
        File.WriteAllText(Path.Combine(input, "notes.txt"), "not an archive")
        File.WriteAllText(Path.Combine(input, "SHA256SUMS"), "stale")
        Directory.CreateDirectory(Path.Combine(input, "not-a-file.zip")) |> ignore
        expectEmpty "release-checksums did not reject a directory containing only ignored entries"

        let windows = Path.Combine(input, "ghcp-v1-win-x64.zip")
        let linux = Path.Combine(input, "ghcp-v1-linux-x64.tar.gz")
        let ordinalFirst = Path.Combine(input, "Z-release.zip")
        File.WriteAllText(windows, "zip fixture")
        File.WriteAllText(linux, "tar.gz fixture")
        File.WriteAllText(ordinalFirst, "uppercase name sorts first ordinally")
        let status, stderr = run ()
        require (status = 0 && stderr = "") ("checksum creation failed: " + stderr)
        let expected = hashLine ordinalFirst + hashLine linux + hashLine windows
        require (File.ReadAllText output = expected)
            "checksums must contain ordinally sorted lowercase SHA-256 lines with exactly two spaces, LF and no BOM"
        require ((FileInfo output).Length = int64 (Encoding.UTF8.GetByteCount expected))
            "checksums must be UTF-8 without a BOM"

        File.WriteAllText(linux, "replacement tar.gz fixture")
        let status, stderr = run ()
        require (status = 0 && stderr = "") ("checksum replacement failed: " + stderr)
        let replacement = hashLine ordinalFirst + hashLine linux + hashLine windows
        require (File.ReadAllText output = replacement) "checksum replacement did not update the existing file"
        "SHA256SUMS ordinal order, exact hashes and format, replacement and ignored inputs"

    let private archiveName = SuiteName + ".archive"
    let private checksumsName = SuiteName + ".checksums"
    let caseNames = [ archiveName; checksumsName ]
    let cases () = [ runCase archiveName archive; runCase checksumsName checksums ]
