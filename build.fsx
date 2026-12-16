#!/usr/bin/env -S dotnet fsi

#load ".harness/All.fsx"

open System
open Ghcp.Harness

let code =
    try
        Cli.main (fsi.CommandLineArgs |> Array.skip 1)
    with ex ->
        Console.Error.WriteLine("BUILD FAILED: " + ex.Message)
        1

exit code
