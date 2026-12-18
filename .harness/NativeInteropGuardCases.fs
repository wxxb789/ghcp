namespace Ghcp.Harness

module NativeInteropGuardCases =

    open System
    open System.IO
    open System.Text

    type CacheStatus = Run | NoCache | Required

    let cacheStatus hasCache windows ci =
        if hasCache then Run
        elif windows && ci then Required
        else NoCache

    let private project version =
        $"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <AssemblyName>ghcp</AssemblyName>
    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Identity.Client.NativeInterop" Version="{version}" ExcludeAssets="native;build;buildTransitive" />
    <TrimmerRootAssembly Include="Microsoft.Identity.Client.NativeInterop" />
  </ItemGroup>
</Project>"""

    let expectations : (string * string * string) list =
        [ "platform-guard", "fail-native-load", "R9.native-library-load"
          "platform-guard", "fail-native-try-load", "R9.native-library-load"
          "platform-guard", "fail-native-static", "R9.native-library-load"
          "dependency-guard", "fail-identity-package", "DEPEND.prohibited-source" ]

    let run root scratch record recordNotRun =
        let case name = "dependency-guard.CL-7." + name
        for name, cache, windows, ci, expected in
            [ "no-cache", false, false, true, NoCache
              "ci-requires-cache", false, true, true, Required
              "cache-present", true, true, true, Run ] do
            let actual = cacheStatus cache windows ci
            record (case name) (actual = expected) (string actual)

        let version, _, pins = NativeInteropFetch.readPins root
        let image = pins |> List.find (fun pin -> pin.Rid = "win-x64")
        let cache = NativeInteropFetch.cache root
        let imagePath = Path.Combine(cache, image.Rid, Path.GetFileName image.ZipPath)
        let package = Path.Combine(cache, $"microsoft.identity.client.nativeinterop.{version}.nupkg")
        let winX64 = Host.hostRuntimeIdentifier () = "win-x64"
        let ci = String.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase)
        let state = cacheStatus (winX64 && File.Exists imagePath && File.Exists package) winX64 ci
        let directory = Path.Combine(scratch, "dependency-content")
        Directory.CreateDirectory directory |> ignore
        let invalidRoot = Path.Combine(scratch, "dependency-invalid-pins")
        let invalidPins = Path.Combine(invalidRoot, "src/Ghcp/Platform/Windows/MsalRuntimePins.cs")
        Directory.CreateDirectory(Path.GetDirectoryName invalidPins) |> ignore
        File.WriteAllText(invalidPins, "invalid pins")
        let invalidResult =
            try
                DependencyGuard.binaryFindings invalidRoot directory |> ignore
                "accepted"
            with ex -> ex.Message
        record (case "invalid-pins") (invalidResult = "Cannot read both msalruntime RID pins") invalidResult

        let file = Path.Combine(directory, "ghcp.exe")
        let check name expected =
            let findings = DependencyGuard.binaryFindings root directory
            let actual = findings |> List.map (fun finding -> finding.Message)
            record (case name) (actual = expected) (sprintf "%A" actual)
        File.WriteAllBytes(file, Encoding.Unicode.GetBytes("msalruntime https://www.nuget.org/packages/Microsoft.Identity.Client.NativeInterop.dll/License"))
        check "utf16" []

        match state with
        | Required -> record (case "native-fixture") false "run msalruntime-fetch"
        | NoCache -> recordNotRun (case "native-fixture") "no cache"
        | Run ->
            let contents = File.ReadAllBytes imagePath
            let expected = [ "embedded pinned msalruntime image" ]
            File.WriteAllBytes(file, Array.append [| 0uy; 1uy; 2uy |] contents.[0..4095])
            check "prefix" expected

            use input = new MemoryStream(contents)
            use pe = new Reflection.PortableExecutable.PEReader(input)
            let header = pe.PEHeaders.PEHeaderStartOffset
            let security = header + 144
            let unsigned = contents.[0..pe.PEHeaders.PEHeader.CertificateTableDirectory.RelativeVirtualAddress - 1]
            unsigned.AsSpan(header + 64, 4).Clear()
            unsigned.AsSpan(security, 8).Clear()
            File.WriteAllBytes(file, Array.append [| 0uy; 1uy; 2uy |] unsigned)
            check "unsigned" expected
            File.Delete file

            let fixture = Path.Combine(scratch, "native-interop-fixture")
            Directory.CreateDirectory fixture |> ignore
            File.WriteAllText(Path.Combine(fixture, "Fixture.csproj"), project version)
            File.WriteAllText(Path.Combine(fixture, "Program.cs"), "return 0;")
            let runDotNet args =
                Proc.runCapture fixture [] (Some(TimeSpan.FromMinutes 10.)) "dotnet" args
            let restore = runDotNet [ "restore"; "-r"; "win-x64"; "--source"; cache ]
            if restore.ExitCode <> 0 then
                record (case "native-fixture") false (Output.combined restore.Stdout restore.Stderr)
            else
                let publish = runDotNet [ "publish"; "--no-restore"; "-c"; "Release"; "-r"; "win-x64"; "-o"; directory ]
                if publish.ExitCode <> 0 then
                    record (case "native-fixture") false (Output.combined publish.Stdout publish.Stderr)
                else
                    check "native-fixture" [ "compiled-in NativeInterop module" ]
