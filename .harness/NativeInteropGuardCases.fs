namespace Ghcp.Harness

module NativeInteropGuardCases =

    open System
    open System.IO
    open System.Reflection.PortableExecutable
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

    let private writeFileAs root name fileName (bytes: byte array) =
        let directory = Path.Combine(root, "dependency-content", name)
        Directory.CreateDirectory directory |> ignore
        let path = Path.Combine(directory, fileName)
        File.WriteAllBytes(path, bytes)
        directory

    let private writeFile root name (bytes: byte array) = writeFileAs root name "ghcp.exe" bytes

    let cases (root: string) (scratch: Lazy<string>) =
        let case name check =
            "dependency-guard.CL-7." + name, [], check

        let hash = String('a', 64)
        let entry file rid length fileHash =
            sprintf """{"rid":"%s","zipPath":"runtimes/%s/native/%s.dll","length":%d,"fileSha256":"%s","prefixSha256":"%s","unsignedImageSha256":"%s"}""" rid rid file length fileHash hash hash
        let validEntries =
            [ entry "msalruntime" "win-x64" 4096 hash
              entry "msalruntime_arm64" "win-arm64" 4096 hash ]
        let manifestError name version packageHash entries =
            let invalidRoot = Path.Combine(scratch.Value, "dependency-pins-" + name)
            let invalidPins = Path.Combine(invalidRoot, ".harness", "msal-pins.json")
            Directory.CreateDirectory(Path.GetDirectoryName invalidPins) |> ignore
            File.WriteAllText(
                invalidPins,
                sprintf """{"version":"%s","packageSha256":"%s","entries":[%s]}""" version packageHash (String.concat "," entries))
            let directory = Path.Combine(scratch.Value, "dependency-content", "pins-" + name)
            Directory.CreateDirectory directory |> ignore
            try
                DependencyGuard.binaryFindings invalidRoot directory |> ignore
                "accepted"
            with ex -> ex.Message

        let state = lazy (
            let version, _, pins = NativeInteropFetch.readPins root
            let image = pins |> List.find (fun pin -> pin.Rid = "win-x64")
            let cache = NativeInteropFetch.cache root
            let imagePath = Path.Combine(cache, image.Rid, Path.GetFileName image.ZipPath)
            let package = Path.Combine(cache, $"microsoft.identity.client.nativeinterop.{version}.nupkg")
            let winX64 = Host.hostRuntimeIdentifier () = "win-x64"
            let onWindows = OperatingSystem.IsWindows()
            let ci = String.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase)
            let hasUnpackedDlls = File.Exists imagePath
            let hasPackage = File.Exists package
            // The prefix and unsigned-image checks only need the cached image bytes, so they run on every
            // host that has them, and any Windows CI runner must have them, not only win-x64. The NativeAOT
            // fixture itself unpacks the fetched package, so it needs that package and a win-x64 host, and
            // never the unpacked image.
            let contentStatus = cacheStatus hasUnpackedDlls onWindows ci
            let fixtureStatus = cacheStatus (hasPackage && winX64) winX64 ci
            version, imagePath, contentStatus, fixtureStatus)

        [ for name, hasCache, windows, ci, expected in
              [ "no-cache", false, false, true, NoCache
                "ci-requires-cache", false, true, true, Required
                "cache-present", true, true, true, Run ] do
              yield case name (lazy (
                  let actual = cacheStatus hasCache windows ci
                  actual = expected, string actual))

          yield case "invalid-pins" (lazy (
              let invalidRoot = Path.Combine(scratch.Value, "dependency-invalid-pins")
              let invalidPins = Path.Combine(invalidRoot, ".harness", "msal-pins.json")
              Directory.CreateDirectory(Path.GetDirectoryName invalidPins) |> ignore
              File.WriteAllText(invalidPins, """{"version":"0","packageSha256":"","entries":[]}""")
              let directory = Path.Combine(scratch.Value, "dependency-content", "invalid-pins")
              Directory.CreateDirectory directory |> ignore
              let result =
                  try
                      DependencyGuard.binaryFindings invalidRoot directory |> ignore
                      "accepted"
                  with ex -> ex.Message
              result = "Cannot read both msalruntime RID pins", result))

          yield case "invalid-version-pin" (lazy (
              let result = manifestError "version" "0.20" hash validEntries
              result = "Invalid msalruntime version pin", result))

          yield case "invalid-package-hash-pin" (lazy (
              let result = manifestError "package-hash" "0.20.7" (String('A', 64)) validEntries
              result = "Invalid msalruntime packageSha256 pin", result))

          yield case "invalid-file-hash-pin" (lazy (
              let entries =
                  [ entry "msalruntime" "win-x64" 4096 "abc"
                    entry "msalruntime_arm64" "win-arm64" 4096 hash ]
              let result = manifestError "file-hash" "0.20.7" hash entries
              result = "Invalid msalruntime win-x64 fileSha256 pin", result))

          yield case "invalid-length-pin" (lazy (
              let entries =
                  [ entry "msalruntime" "win-x64" 0 hash
                    entry "msalruntime_arm64" "win-arm64" 1 hash ]
              let result = manifestError "length" "0.20.7" hash entries
              result = "Invalid msalruntime win-x64 length pin", result))

          yield case "short-length-pin" (lazy (
              let entries =
                  [ entry "msalruntime" "win-x64" 4095 hash
                    entry "msalruntime_arm64" "win-arm64" 4096 hash ]
              let result = manifestError "short-length" "0.20.7" hash entries
              result = "Invalid msalruntime win-x64 length pin", result))

          yield case "duplicate-pin-key" (lazy (
              let invalidRoot = Path.Combine(scratch.Value, "dependency-duplicate-pins")
              let invalidPins = Path.Combine(invalidRoot, ".harness", "msal-pins.json")
              Directory.CreateDirectory(Path.GetDirectoryName invalidPins) |> ignore
              File.WriteAllText(
                  invalidPins,
                  sprintf """{"version":"0.20.7","version":"0.20.7","packageSha256":"%s","entries":[%s]}""" hash (String.concat "," validEntries))
              let directory = Path.Combine(scratch.Value, "dependency-content", "duplicate-pins")
              Directory.CreateDirectory directory |> ignore
              let result =
                  try
                      DependencyGuard.binaryFindings invalidRoot directory |> ignore
                      "accepted"
                  with ex -> ex.Message
              result <> "accepted", result))

          yield case "utf16" (lazy (
              let directory =
                  writeFile scratch.Value "utf16"
                      (Encoding.Unicode.GetBytes("msalruntime https://www.nuget.org/packages/Microsoft.Identity.Client.NativeInterop.dll/License"))
              let findings = DependencyGuard.binaryFindings root directory
              findings.IsEmpty, sprintf "%d findings" findings.Length))

          yield case "mixed-case-name" (lazy (
              let directory =
                  writeFileAs scratch.Value "mixed-case" "Ghcp.Exe"
                      (Encoding.UTF8.GetBytes("Microsoft.Identity.Client.NativeInterop.dll"))
              let findings = DependencyGuard.binaryFindings root directory
              let messages = findings |> List.map (fun finding -> finding.Message)
              messages = [ "compiled-in NativeInterop module" ], sprintf "%A" messages))

          yield case "prefix" (lazy (
              let _, imagePath, contentStatus, _ = state.Value
              match contentStatus with
              | Required -> false, "run msalruntime-fetch"
              | NoCache -> false, "not run (no cache)"
              | Run ->
                  let contents = System.GC.AllocateUninitializedArray<byte>(int (FileInfo(imagePath).Length))
                  use imageStream = File.OpenRead imagePath
                  imageStream.ReadExactly contents
                  let prefix = System.GC.AllocateUninitializedArray<byte> 4099
                  prefix.[0] <- 0uy
                  prefix.[1] <- 1uy
                  prefix.[2] <- 2uy
                  Array.Copy(contents, 0, prefix, 3, 4096)
                  let directory = writeFile scratch.Value "prefix" prefix
                  let findings = DependencyGuard.binaryFindings root directory
                  let messages = findings |> List.map (fun finding -> finding.Message)
                  messages = [ "embedded pinned msalruntime image" ], sprintf "%A" messages))

          yield case "unsigned" (lazy (
              let _, imagePath, contentStatus, _ = state.Value
              match contentStatus with
              | Required -> false, "run msalruntime-fetch"
              | NoCache -> false, "not run (no cache)"
              | Run ->
                  let contents = System.GC.AllocateUninitializedArray<byte>(int (FileInfo(imagePath).Length))
                  use imageStream = File.OpenRead imagePath
                  imageStream.ReadExactly contents
                  use input = new MemoryStream(contents)
                  use pe = new PEReader(input)
                  let header = pe.PEHeaders.PEHeaderStartOffset
                  let security = header + 144
                  let certificate = pe.PEHeaders.PEHeader.CertificateTableDirectory.RelativeVirtualAddress
                  let unsigned = System.GC.AllocateUninitializedArray<byte> certificate
                  Array.Copy(contents, unsigned, certificate)
                  Array.Clear(unsigned, header + 64, 4)
                  Array.Clear(unsigned, security, 8)
                  let prefixed = System.GC.AllocateUninitializedArray<byte>(certificate + 3)
                  prefixed.[0] <- 0uy
                  prefixed.[1] <- 1uy
                  prefixed.[2] <- 2uy
                  Array.Copy(unsigned, 0, prefixed, 3, certificate)
                  let directory = writeFile scratch.Value "unsigned" prefixed
                  let findings = DependencyGuard.binaryFindings root directory
                  let messages = findings |> List.map (fun finding -> finding.Message)
                  messages = [ "embedded pinned msalruntime image" ], sprintf "%A" messages))

          yield case "native-fixture" (lazy (
              let version, _, _, fixtureStatus = state.Value
              match fixtureStatus with
              | Required -> false, "run msalruntime-fetch"
              | NoCache -> false, "not run (no cache)"
              | Run ->
                  let cache = NativeInteropFetch.cache root
                  let fixture = Path.Combine(scratch.Value, "native-interop-fixture")
                  Directory.CreateDirectory fixture |> ignore
                  File.WriteAllText(Path.Combine(fixture, "Fixture.csproj"), project version)
                  File.WriteAllText(Path.Combine(fixture, "Program.cs"), "return 0;")
                  let config = Path.Combine(fixture, "nuget.config")
                  File.WriteAllText(
                      config,
                      sprintf
                          """<configuration>
  <packageSources>
    <clear />
    <add key="local" value="%s" />
  </packageSources>
  <auditSources>
    <clear />
  </auditSources>
</configuration>"""
                          (System.Security.SecurityElement.Escape cache))
                  let runDotNet args =
                      Proc.runCapture fixture DotNet.environment (Some(TimeSpan.FromMinutes 10.)) "dotnet" args
                  let restore = runDotNet [ "restore"; "-r"; "win-x64"; "--configfile"; config ]
                  if restore.ExitCode <> 0 then
                      false, Output.combined restore.Stdout restore.Stderr
                  else
                      let directory = Path.Combine(scratch.Value, "dependency-content", "native-fixture")
                      Directory.CreateDirectory directory |> ignore
                      let publish = runDotNet [ "publish"; "--no-restore"; "-c"; "Release"; "-r"; "win-x64"; "-o"; directory ]
                      if publish.ExitCode <> 0 then
                          false, Output.combined publish.Stdout publish.Stderr
                      else
                          let findings = DependencyGuard.binaryFindings root directory
                          let messages = findings |> List.map (fun finding -> finding.Message)
                          messages = [ "compiled-in NativeInterop module" ], sprintf "%A" messages)) ]
