namespace Ghcp.Harness

module CaseResults =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Text.Json

    let evidenceDirectory root = Path.Combine(root, "docs", "evidence", "0007a-canonical-ir-chat-translation")

    let selfTestPath root = Path.Combine(root, "artifacts", "selftest.json")
    let smokePath root = Path.Combine(root, "artifacts", "smoke.json")
    let selfTestOriginFile = "selftest.ci-run.json"

    let private expectedSelfTestPath root = Path.Combine(evidenceDirectory root, "selftest-expected.json")

    let listExpectedSelfTests root = Console.Out.Write(File.ReadAllText(expectedSelfTestPath root))

    let select name filter cases =
        match filter with
        | Some expected -> cases |> List.filter (fun case -> name case = expected)
        | None -> cases

    let exitCode passed cases =
        if not (List.isEmpty cases) && List.forall passed cases then 0 else 1

    let zeroMatchProof () =
        let run filter = select fst (Some filter) [ ("control", true) ] |> exitCode snd
        "self-test.zero-match", run "control" = 0 && run "no-such-case" = 1, "an exact filter without a matching case exits 1"

    let write (path: string) (cases: seq<string * bool>) =
        let rows =
            [| for name, passed in cases -> {| name = name; status = if passed then "pass" else "fail" |} |]
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath path)) |> ignore
        let options = JsonSerializerOptions(WriteIndented = true, NewLine = "\n")
        File.WriteAllText(path, JsonSerializer.Serialize({| schema = 1; cases = rows |}, options) + "\n")

    let verifySelfTests root path (extra: string seq) =
        use expectedStream = File.OpenRead(expectedSelfTestPath root)
        use expected = JsonDocument.Parse expectedStream
        use stream = File.OpenRead path
        use results = JsonDocument.Parse stream
        let data = results.RootElement
        if data.GetProperty("schema").GetInt32() <> 1 then
            raise (InvalidDataException(sprintf "%s has an unsupported self-test schema" path))

        let statuses = Dictionary<string, string>(StringComparer.Ordinal)
        for item in data.GetProperty("cases").EnumerateArray() do
            let name = item.GetProperty("name").GetString()
            let status = item.GetProperty("status").GetString()
            if String.IsNullOrWhiteSpace name || not (statuses.TryAdd(name, status)) then
                raise (InvalidDataException(sprintf "%s has an empty or duplicate case name" path))
            match status with
            | "pass" | "fail" | "not-run" -> ()
            | _ -> raise (InvalidDataException(sprintf "%s has invalid status for %s" path name))

        let verifyPassing name =
            match statuses.TryGetValue name with
            | true, "pass" -> ()
            | _ -> raise (InvalidDataException(sprintf "%s has no passing case %s" path name))

        for item in expected.RootElement.EnumerateArray() do
            verifyPassing (item.GetString())
        for name in extra do
            verifyPassing name
