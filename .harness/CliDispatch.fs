namespace Ghcp.Harness

/// The in-process command entry point, installed by `Cli.main` when the process starts. The self-test
/// case modules load before `Cli.fs` — the CLI dispatch needs every command — so they reach the
/// dispatcher through here instead of a command-line round trip through `dotnet fsi`.
module CliDispatch =

    let mutable private runner : (string -> string list -> int) option = None

    /// Records the dispatcher this invocation serves its in-process checks with.
    let install (run: string -> string list -> int) : unit = runner <- Some run

    let runInProcess (root: string) (arguments: string list) : int =
        match runner with
        | Some run -> run root arguments
        | None -> failwith "no in-process CLI dispatcher is installed; run this through Cli.main"
