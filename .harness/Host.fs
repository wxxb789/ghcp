namespace Ghcp.Harness

module Host =

    open System
    open System.Runtime.InteropServices

    let hostRuntimeIdentifier () : string =
        let operatingSystem =
            if OperatingSystem.IsWindows() then "win"
            elif OperatingSystem.IsMacOS() then "osx"
            elif OperatingSystem.IsLinux() then "linux"
            else failwith "unsupported host operating system"

        let architecture =
            match RuntimeInformation.OSArchitecture with
            | Architecture.X64 -> "x64"
            | Architecture.Arm64 -> "arm64"
            | Architecture.X86 -> "x86"
            | other -> failwithf "unsupported host architecture: %O" other

        operatingSystem + "-" + architecture

    let executableSuffix () : string = if OperatingSystem.IsWindows() then ".exe" else ""

    let machineLabel () : string =
        Identifier.words (Environment.MachineName) |> String.concat ""

    let osLabel () : string = RuntimeInformation.OSDescription

    let logicalCores () : int = Environment.ProcessorCount
