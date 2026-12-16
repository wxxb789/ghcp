namespace Ghcp.Harness

module LocGuard =

    open System
    open System.IO

    type LocFinding =
        { Rule: string
          Path: string
          LineCount: int
          Message: string }

    let HardCap = 1000
    let RatchetThreshold = 800

    let enumerateSourceFiles (root: string) : string list =
        Repo.enumerateSourceFiles root [] [ ".cs"; ".fs"; ".fsx"; ".ts"; ".svelte"; ".css" ]
        |> List.filter (fun relativePath ->
            not (relativePath.EndsWith(".g.cs", StringComparison.Ordinal))
            && not (relativePath.EndsWith(".generated.ts", StringComparison.Ordinal)))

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

        let add rule relativePath lineCount message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  LineCount = lineCount
                  Message = message }

        for relativePath in enumerateSourceFiles root do
            let lines = Repo.lineCount (Path.Combine(root, relativePath))

            match Map.tryFind relativePath ratchet with
            | Some allowed ->
                seen.Add relativePath |> ignore

                if allowed > HardCap then
                    add "LOC.ratchet-stale" relativePath allowed "ratchet entry is above the hard cap"

                if lines > allowed then
                    add "LOC.ratchet-grow" relativePath lines (sprintf "file grew from %d to %d lines" allowed lines)

                if lines <= RatchetThreshold then
                    add "LOC.ratchet-stale" relativePath lines (sprintf "ratchet entry is below the %d-line threshold" RatchetThreshold)
            | None ->
                if lines > HardCap then
                    add "LOC.cap" relativePath lines (sprintf "hand-written file has %d lines (cap %d)" lines HardCap)
                elif lines > RatchetThreshold then
                    add "LOC.ratchet-missing" relativePath lines (sprintf "file crossed %d lines (%d) without a ratchet entry" RatchetThreshold lines)

        for KeyValue(relativePath, allowed) in ratchet do
            if not (seen.Contains relativePath) then
                add "LOC.ratchet-stale" relativePath allowed "ratchet entry does not match a scanned source file"

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Rule)
        |> Seq.toList
