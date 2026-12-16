#!/usr/bin/env -S dotnet fsi

// Thin dispatcher (<=30 LOC): all harness behavior lives under .harness/.
#load ".harness/Output.fs"
#load ".harness/MsBuild.fs"
#load ".harness/Proc.fs"
#load ".harness/Repo.fs"
#load ".harness/Host.fs"
#load ".harness/DotNet.fs"
#load ".harness/CSharpDeclarations.fs"
#load ".harness/LocGuard.fs"
#load ".harness/NamingGuard.fs"
#load ".harness/SelfTest.fs"
#load ".harness/Publish.fs"
#load ".harness/Smoke.fs"
#load ".harness/BenchMacro.fs"
#load ".harness/Gate.fs"
#load ".harness/Cli.fs"

open System
open Ghcp.Harness

let code =
    try
        Cli.main (fsi.CommandLineArgs |> Array.skip 1)
    with ex ->
        Console.Error.WriteLine("BUILD FAILED: " + ex.Message)
        1

exit code
