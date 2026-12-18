namespace Ghcp.Harness

/// Mock capture layout shared by `test`, `smoke`, the gate scanner and the deprecated-field guard.
module MockCaptures =

    open System.IO

    let directory (root: string) : string = Path.Combine(root, "artifacts", "mock-captures")

    let testDirectory (root: string) : string = Path.Combine(directory root, "test")

    let suiteDirectory (root: string) (project: string) : string =
        Path.Combine(testDirectory root, Path.GetFileNameWithoutExtension project)

    let smokeDirectory (root: string) : string = Path.Combine(directory root, "smoke")

    let fileCount (directory: string) : int =
        if Directory.Exists directory then
            Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.AllDirectories) |> Seq.length
        else
            0

    let coverage (root: string) : (string * int) list =
        [ "test", fileCount (testDirectory root)
          "smoke", fileCount (smokeDirectory root) ]

    let missingSources (root: string) : string list =
        coverage root
        |> List.choose (fun (name, count) -> if count < 1 then Some name else None)

    let coverageDetail (root: string) : string =
        coverage root
        |> List.map (fun (name, count) -> sprintf "%s %d capture files >= 1" name count)
        |> String.concat ", "
