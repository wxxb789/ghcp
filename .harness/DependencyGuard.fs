namespace Ghcp.Harness

module DependencyGuard =

    open System
    open System.Buffers.Binary
    open System.IO
    open System.Text
    open System.Text.Json
    open System.Text.RegularExpressions
    open System.Xml
    open System.Xml.Linq

    type Finding = { Rule: string; Path: string; Line: int; Message: string }

    let private prohibited (prefix: string) (name: string) =
        name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)

    let private identityClient name = prohibited "Microsoft.Identity.Client" name

    let private identityClientPattern =
        Regex(@"(?<![\w.])Microsoft\.Identity\.Client[\w.-]*", RegexOptions.IgnoreCase ||| RegexOptions.CultureInvariant)

    let private identityPackagePattern =
        Regex(@"(?<![\w.])Microsoft\.Identity\.[\w.-]+", RegexOptions.IgnoreCase ||| RegexOptions.CultureInvariant)

    let trackedFindings root =
        Repo.trackedFiles root
        |> List.choose (fun path ->
            let name = Path.GetFileName path
            let extension = Path.GetExtension(name).ToLowerInvariant()
            if (prohibited "msalruntime" name && extension <> ".cs" && extension <> ".md")
               || (prohibited "microsoft.identity." name && extension = ".nupkg") then
                Some { Rule = "DEPEND.tracked-native"; Path = path; Line = 0; Message = "prohibited tracked native artifact" }
            else
                None)

    let private sourceFinding path line name =
        { Rule = "DEPEND.prohibited-source"
          Path = path
          Line = line
          Message = sprintf "prohibited dependency %s" name }

    let scan root =
        Repo.enumerateSourceFiles root [] [ "proj"; ".props"; ".targets"; "packages.lock.json"; ".cs" ]
        |> List.collect (fun path ->
            let full = Path.Combine(root, path)
            if path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) then
                let code = File.ReadAllText full |> CSharpDeclarations.codeOnly
                identityClientPattern.Matches code
                |> Seq.cast<Match>
                |> Seq.map (fun m -> sourceFinding path (1 + (code.Substring(0, m.Index) |> Seq.filter ((=) '\n') |> Seq.length)) m.Value)
                |> Seq.toList
            elif String.Equals(Path.GetFileName path, "packages.lock.json", StringComparison.OrdinalIgnoreCase) then
                use stream = File.OpenRead full
                use json = JsonDocument.Parse stream

                let rec scanJson (value: JsonElement) =
                    seq {
                        if value.ValueKind = JsonValueKind.Object then
                            for property in value.EnumerateObject() do
                                if identityPackagePattern.IsMatch property.Name then
                                    yield sourceFinding path 0 property.Name
                                yield! scanJson property.Value
                        elif value.ValueKind = JsonValueKind.Array then
                            for item in value.EnumerateArray() do
                                yield! scanJson item
                    }

                scanJson json.RootElement |> Seq.toList
            else
                let document = XDocument.Load(full, LoadOptions.SetLineInfo)
                seq {
                    for element in document.Descendants() do
                        for attribute in element.Attributes() do
                            let matched = identityPackagePattern.Match attribute.Value
                            if matched.Success then
                                yield sourceFinding path ((attribute :> IXmlLineInfo).LineNumber) matched.Value
                        if not element.HasElements then
                            let matched = identityPackagePattern.Match element.Value
                            if matched.Success then
                                yield sourceFinding path ((element :> IXmlLineInfo).LineNumber) matched.Value
                } |> Seq.toList)

    let private nativeInteropModule = Encoding.UTF8.GetBytes "Microsoft.Identity.Client.NativeInterop.dll"

    let private containsPinnedImage (pins: NativeInteropFetch.Pin list) (bytes: byte array) =
        let prefixes = pins |> List.map (fun pin -> pin.PrefixHash) |> set
        let unsigned = pins |> List.map (fun pin -> pin.UnsignedHash) |> set
        let mutable offset = 0
        let mutable found = false
        while not found && offset <= bytes.Length - 64 do
            if bytes.[offset] = 0x4Duy && bytes.[offset + 1] = 0x5Auy then
                let pe = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 60, 4))
                if pe >= 64 && pe <= bytes.Length - offset - 4
                   && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + pe, 4)) = 0x4550u then
                    found <-
                        (offset <= bytes.Length - 4096 && prefixes.Contains(NativeInteropFetch.hash (ReadOnlySpan(bytes, offset, 4096))))
                        || (NativeInteropFetch.unsignedHash bytes offset |> Option.exists unsigned.Contains)
            offset <- offset + 1
        found

    let binaryFindings root directory =
        let _, _, pins = NativeInteropFetch.readPins root
        Repo.treeFiles directory
        |> List.choose (fun path ->
            let file = Path.GetFileName path
            if prohibited "msalruntime" file || identityClient file then
                Some { Rule = "DEPEND.prohibited-binary"; Path = path; Line = 0; Message = "prohibited published file name" }
            elif file = "ghcp" || file = "ghcp.exe" then
                let bytes = File.ReadAllBytes(Path.Combine(directory, path))
                let message =
                    if (ReadOnlySpan bytes).IndexOf(ReadOnlySpan nativeInteropModule) >= 0 then
                        Some "compiled-in NativeInterop module"
                    elif containsPinnedImage pins bytes then Some "embedded pinned msalruntime image"
                    else None
                message |> Option.map (fun text ->
                    { Rule = "DEPEND.prohibited-binary"; Path = path; Line = 0; Message = text })
            else
                None)
