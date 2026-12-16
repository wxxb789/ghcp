namespace Ghcp.Harness

module LocGuard =

    open System
    open System.IO

    type LocFinding =
        { Rule: string
          Path: string
          Lines: int
          Message: string }

    let private sourceExtensions = [ ".cs"; ".fs"; ".fsx"; ".ts"; ".svelte"; ".css" ]

    let private excludedDirectorySegments =
        [ "/obj/"
          "/bin/"
          "/node_modules/"
          "/.git/"
          "/artifacts/"
          "/TestResults/"
          "/BenchmarkDotNet.Artifacts/"
          "/ui/dist/" ]

    let private isSourceFile (relativePath: string) : bool =
        sourceExtensions
        |> List.exists (fun extension -> relativePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        && not (relativePath.EndsWith(".g.cs", StringComparison.Ordinal))
        && not (relativePath.EndsWith(".generated.ts", StringComparison.Ordinal))

    let private isExcluded (relativePath: string) : bool =
        let normalized = "/" + relativePath

        List.exists (fun (segment: string) -> normalized.Contains(segment, StringComparison.Ordinal)) excludedDirectorySegments
        || relativePath.StartsWith("bench/scenarios/", StringComparison.Ordinal)
        || relativePath.StartsWith(".harness/fixtures/", StringComparison.Ordinal)
        || (relativePath.StartsWith("tests/", StringComparison.Ordinal)
            && relativePath.Contains("/Fixtures/", StringComparison.Ordinal))

    let enumerateSourceFiles (root: string) : string list =
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        |> Seq.map (fun fullPath -> Path.GetRelativePath(root, fullPath).Replace('\\', '/'))
        |> Seq.filter (fun relativePath -> isSourceFile relativePath && not (isExcluded relativePath))
        |> Seq.sort
        |> Seq.toList

    let ratchetPath (root: string) : string = Path.Combine(root, ".harness", "loc-ratchet.txt")

    let readRatchet (root: string) : Map<string, int> =
        let path = ratchetPath root

        if not (File.Exists path) then
            Map.empty
        else
            File.ReadAllLines path
            |> Array.choose (fun line ->
                let trimmed = line.Trim()

                if trimmed.Length = 0 || trimmed.StartsWith("#", StringComparison.Ordinal) then
                    None
                else
                    match trimmed.Split('\t') with
                    | [| pathPart; countPart |] ->
                        match Int32.TryParse(countPart.Trim()) with
                        | true, value -> Some(pathPart.Trim().Replace('\\', '/'), value)
                        | _ -> None
                    | _ -> None)
            |> Map.ofArray

    let scan (root: string) : LocFinding list =
        let ratchet = readRatchet root
        let findings = ResizeArray<LocFinding>()
        let seen = System.Collections.Generic.HashSet<string>()

        let add rule relativePath lines message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  Lines = lines
                  Message = message }

        for relativePath in enumerateSourceFiles root do
            let lines = Repo.lineCount (Path.Combine(root, relativePath))

            match Map.tryFind relativePath ratchet with
            | Some allowed ->
                seen.Add relativePath |> ignore

                if allowed > 1000 then
                    add "LOC.ratchet-stale" relativePath allowed "ratchet entry is above the hard cap"

                if lines > allowed then
                    add "LOC.ratchet-grow" relativePath lines (sprintf "file grew from %d to %d lines" allowed lines)

                if lines <= 800 then
                    add "LOC.ratchet-stale" relativePath lines "ratchet entry is below the 800-line threshold"
            | None ->
                if lines > 1000 then
                    add "LOC.cap" relativePath lines (sprintf "hand-written file has %d lines (cap 1000)" lines)
                elif lines > 800 then
                    add "LOC.ratchet-missing" relativePath lines (sprintf "file crossed 800 lines (%d) without a ratchet entry" lines)

        for KeyValue(relativePath, allowed) in ratchet do
            if not (seen.Contains relativePath) then
                add "LOC.ratchet-stale" relativePath allowed "ratchet entry does not match a scanned source file"

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Rule)
        |> Seq.toList
