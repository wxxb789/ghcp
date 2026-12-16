namespace Ghcp.Harness

module MsBuild =

    open System.IO

    [<Literal>]
    let NodeReuseArgument = "-nr:false"

    [<Literal>]
    let SharedCompilationArgument = "-p:UseSharedCompilation=false"

    let private capturedVerbs = Set.ofList [ "build"; "test"; "publish"; "pack" ]

    let private switchedVerbs = Set.ofList [ "build"; "publish"; "pack" ]

    let private isDotnet (executable: string) : bool =
        System.String.Equals(Path.GetFileNameWithoutExtension executable, "dotnet", System.StringComparison.OrdinalIgnoreCase)

    let needsGuards (executable: string) (arguments: string list) : bool =
        isDotnet executable
        && (match arguments with
            | verb :: _ -> capturedVerbs.Contains verb
            | [] -> false)

    let private isSharedCompilationSwitch (argument: string) : bool =
        argument.StartsWith("-p:UseSharedCompilation=", System.StringComparison.OrdinalIgnoreCase)
        || argument.StartsWith("/p:UseSharedCompilation=", System.StringComparison.OrdinalIgnoreCase)

    let private switchesFor (executable: string) (arguments: string list) : string list =
        if not (isDotnet executable) then
            []
        else
            match arguments with
            | verb :: rest when switchedVerbs.Contains verb ->
                [ if not (List.contains NodeReuseArgument rest) then
                      NodeReuseArgument
                  if not (List.exists isSharedCompilationSwitch rest) then
                      SharedCompilationArgument ]
            | "test" :: rest when not (List.contains "--no-build" rest) ->
                [ if not (List.exists isSharedCompilationSwitch rest) then
                      SharedCompilationArgument ]
            | _ -> []

    let argumentsFor (executable: string) (arguments: string list) : string list =
        match switchesFor executable arguments, arguments with
        | [], _ -> arguments
        | switches, verb :: rest -> verb :: switches @ rest
        | _, [] -> arguments

    let listEnvironmentFor (executable: string) (arguments: string list) (environment: (string * string) list) : (string * string) list =
        if needsGuards executable arguments then
            ("MSBUILDDISABLENODEREUSE", "1") :: ("DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER", "1") :: environment
        else
            environment
