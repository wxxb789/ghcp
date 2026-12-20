namespace Ghcp.Harness

module SelfTestTrust =

    open System

    /// Trust-guard failing fixture case -> the rule id that case must produce.
    let trustExpectations : (string * string * string) list =
        [ "trust-guard", "fail-ban-x509store", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-accept-any", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-custom-validation", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-certificate-trust", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-allow-unknown", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-chain-policy", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-chain-policy-coalesce", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-server-chain", "TRUST.banned-store-access"
          "trust-guard", "fail-certificate-context", "TRUST.banned-certificate-context"
          "trust-guard", "fail-verification-flags", "TRUST.banned-verification-flags"
          "trust-guard", "fail-snapshot-readwrite", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-mutation", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-other-receiver", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-openflag-cast", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-chained-call", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-three-args", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-openflag-add", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-openflag-complement", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-method-group", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-store-alias", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-multiline-ctor", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-interpolated-hole", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-verbatim-hole", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-raw-hole", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-unicode-escape", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-snapshot", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-tests", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-hole", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-verbatim-quote", "TRUST.unicode-escape"
          "trust-guard", "fail-shadow-openflags", "TRUST.shadow-trust-type"
          "trust-guard", "fail-shadow-x509store", "TRUST.shadow-trust-type"
          "trust-guard", "fail-shadow-storename", "TRUST.shadow-trust-type"
          "trust-guard", "fail-shadow-storelocation", "TRUST.shadow-trust-type"
          "trust-guard", "fail-extension-open", "TRUST.shadow-trust-type"
          "trust-guard", "fail-callback-allowlist", "TRUST.remote-callback-allowlist"
          "trust-guard", "fail-allowlist-missing", "TRUST.allowlist-missing"
          "trust-guard", "fail-handler-factory-new", "TRUST.handler-factory-allowlist"
          "trust-guard", "fail-handler-factory-httpclienthandler", "TRUST.handler-factory-allowlist"
          "trust-guard", "fail-handler-factory-add", "TRUST.handler-factory-allowlist"
          "trust-guard", "fail-macos-persist-key", "TRUST.macos-key-storage"
          "trust-guard", "fail-macos-machine-key", "TRUST.macos-key-storage" ]

    let lexerCases () : (string * Lazy<bool * string>) list =
        let squash (value: string) : string =
            let chars =
                System.Linq.Enumerable.ToArray(
                    System.Linq.Enumerable.Where(
                        value,
                        System.Func<char, bool>(fun character -> not (Char.IsWhiteSpace character))
                    )
                )

            String(chars)

        let check (label: string) (source: string) (expected: string) =
            label, lazy (
                let actual = CSharpDeclarations.codeOnly source |> squash
                let expected = squash expected
                actual = expected, sprintf "expected '%s' got '%s'" expected actual)

        [ check
              "lexer.interpolated-regular"
              "$\"a {One} b {{Two}} c {Three:N2} d {Four,5} e\""
              "OneThreeFour,"
          check
              "lexer.interpolated-verbatim"
              "$@\"x {{A}} {One} \"\"{Two:N2}\"\" {Three,5} end\" + @$\"{Four} {{B}}\""
              "OneTwoThree,+Four"
          check
              "lexer.interpolated-raw"
              "$\"\"\"x {\"skip\"} {One} {\"nested\"} {Two:N2} end\"\"\""
              "OneTwo"
          check
              "lexer.interpolated-raw-multi-dollar"
              "$$\"\"\"{\"key\":\"{{path}}\"}\"\"\""
              "path"
          check
              "lexer.interpolated-format-alignment"
              "$\"{x:N2} {y,5} {z,-5} {w, 3:N2}\""
              "xy,z,-w,"
          check
              "lexer.nested-string-in-hole"
              "$\"a {Wrap(@\"{NoHole}\" + $\"{Inner}\")} b\""
              "Wrap(+Inner)"
          check
              "lexer.verbatim-quote-literal"
              "var q = @\"\"\"\"; Danger(); var r = 1;"
              "var q = ; Danger(); var r = ;"
          check
              "lexer.interpolated-verbatim-quote-literal"
              "var q = $@\"\"\"\"; Danger();"
              "var q = ; Danger();"
          check
              "lexer.interpolated-verbatim-quote-run-hole"
              "var q = @$\"\"\"{X}\"\" a\"; Danger();"
              "var q = X; Danger();"
          check
              "lexer.verbatim-quote-run"
              "var q = @\"\"\"a\"\" b\"; Danger(); var r = @\"\"\"\";"
              "var q = ; Danger(); var r = ;" ]
