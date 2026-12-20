namespace Ghcp.Harness

module DependencyGuard =

    open System
    open System.IO
    open System.Text.Json

    type Finding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let private prefixRule (prefix: string) : RuleText =
        RuleText.ofRuleTable
            { Rule = "DEPEND.prohibited-binary"
              Value = prefix }

    let private startsWithPrefix (prefix: string) (text: string) : bool =
        let parsed =
            ParsedText.ofJsonString (JsonSerializer.SerializeToElement text)

        ParsedText.startsWith (parsed, prefixRule prefix)

    let private normalizedHead (fileName: string) : string =
        Identifier.words fileName |> List.tryHead |> Option.defaultValue ""

    let binaryFindings (directory: string) : Finding list =
        Repo.treeFiles directory
        |> List.choose (fun path ->
            let file = Path.GetFileName path
            let normalized = normalizedHead file

            if startsWithPrefix "msalruntime" normalized || startsWithPrefix "microsoft.identity.client" normalized then
                Some
                    { Rule = "DEPEND.prohibited-binary"
                      Path = path
                      Line = 0
                      Message = "prohibited published file name" }
            else
                None)
