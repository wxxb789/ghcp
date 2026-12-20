namespace Ghcp.Harness

module HarnessList =

    open System
    open System.IO

    /// The only header recorded in a list file's history (0002c); dropped by a reader whose base still has it.
    let historicalHeaders : string list = [ "# Frozen goal stems, read at the merge base (Goal 0002c)." ]

    /// Opens a `.harness/*.txt` list file relative to the repository root.
    let file (root: string) (relative: string) : HarnessListFile =
        HarnessListFile.wrap (Path.Combine(root, relative))

    /// One exact entry per non-empty line, in file order.
    let read (source: HarnessListFile) : string list =
        (File.ReadAllText(HarnessListFile.value source)).Split([| "\r\n"; "\n" |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.toList
