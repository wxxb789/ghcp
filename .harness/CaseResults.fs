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

    let verifySelfTests root path (bytes: ReadOnlyMemory<byte>) =
        use expectedStream = File.OpenRead(expectedSelfTestPath root)
        use expected = JsonDocument.Parse expectedStream
        if expected.RootElement.GetArrayLength() = 0 then
            raise (InvalidDataException(sprintf "%s has no required self-test cases" (expectedSelfTestPath root)))

        use results = JsonDocument.Parse bytes
        let data = results.RootElement
        if data.GetProperty("schema").GetInt32() <> 1 then
            raise (InvalidDataException(sprintf "%s has an unsupported self-test schema" path))

        let names = HashSet<string>(StringComparer.Ordinal)
        for item in data.GetProperty("cases").EnumerateArray() do
            let name = item.GetProperty("name").GetString()
            let passed = item.GetProperty("passed").GetBoolean()
            if String.IsNullOrWhiteSpace name || not (names.Add name) then
                raise (InvalidDataException(sprintf "%s has an empty or duplicate case name" path))
            if not passed then
                raise (InvalidDataException(sprintf "%s reports failed case %s" path name))

        for item in expected.RootElement.EnumerateArray() do
            let name = item.GetString()
            if not (names.Contains name) then
                raise (InvalidDataException(sprintf "%s has no passing case %s" path name))
