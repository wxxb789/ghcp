namespace Ghcp.Harness

open Markdig.Syntax.Inlines
open Microsoft.CodeAnalysis

/// Package-typed ParsedText producers. They live in the analyzer-only companion file and reach the
/// private ParsedText constructor through the one binding `ParsedText.Unsafe.wrap`.
[<AutoOpen>]
module ParsedTextProducers =

    type ParsedText with
        static member ofSyntaxValueText (token: SyntaxToken) : ParsedText = ParsedText.Unsafe.wrap token.ValueText

        static member ofSyntaxValueText (symbol: ISymbol) : ParsedText = ParsedText.Unsafe.wrap symbol.Name

        static member ofMarkdigLiteral (literal: LiteralInline) : ParsedText =
            ParsedText.Unsafe.wrap (literal.Content.ToString())
