namespace Ghcp.Harness

module CaseResults =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Text.Json

    let evidenceRelativeDirectory = "docs/evidence/0007a-canonical-ir-chat-translation"
    let evidenceDirectory root = Path.Combine(root, evidenceRelativeDirectory)

    let selfTestPath root = Path.Combine(root, "artifacts", "selftest.json")
    let smokePath root = Path.Combine(root, "artifacts", "smoke.json")
    let selfTestOriginFile = "selftest.ci-run.json"

    let private expectedSelfTestPath root = Path.Combine(evidenceDirectory root, "selftest-expected.json")

    let listExpectedSelfTests root = Console.Out.Write(File.ReadAllText(expectedSelfTestPath root))

    let verifySelfTests (expected: JsonElement) path (bytes: ReadOnlyMemory<byte>) =
        if expected.GetArrayLength() = 0 then
            raise (InvalidDataException("selftest-expected.json has no required self-test cases"))

        use results = JsonDocument.Parse(bytes, JsonDocumentOptions(AllowDuplicateProperties = false))
        let data = results.RootElement
        if data.GetProperty("schema").GetInt32() <> 1 then
            raise (InvalidDataException(sprintf "%s has an unsupported self-test schema" path))

        let names = HashSet<string>(StringComparer.Ordinal)
        let passingNames = HashSet<string>(StringComparer.Ordinal)
        for item in data.GetProperty("cases").EnumerateArray() do
            let name = item.GetProperty("name").GetString()
            let passed = item.GetProperty("passed").GetBoolean()
            let notRun =
                match item.TryGetProperty("notRun") with
                | true, value -> value.GetBoolean()
                | _ -> false
            if String.IsNullOrWhiteSpace name || not (names.Add name) then
                raise (InvalidDataException(sprintf "%s has an empty or duplicate case name" path))
            if not passed && not notRun then
                raise (InvalidDataException(sprintf "%s reports failed case %s" path name))
            if passed && not notRun then
                passingNames.Add name |> ignore

        for item in expected.EnumerateArray() do
            let name = item.GetString()
            if not (passingNames.Contains name) then
                raise (InvalidDataException(sprintf "%s has no passing case %s" path name))
