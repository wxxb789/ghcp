namespace Ghcp.Harness

open System.Collections.Generic
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax
open Microsoft.CodeAnalysis.Operations

module RuleOperations =

    let all (source: ScanSource) : IOperation seq =
        seq {
            let roots = HashSet<IOperation>(HashIdentity.Reference)

            for node in source.Tree.GetRoot().DescendantNodes() do
                let executable =
                    match node with
                    | :? ArrowExpressionClauseSyntax as arrow -> arrow.Expression :> SyntaxNode
                    | :? GlobalStatementSyntax as globalStatement -> globalStatement.Statement :> SyntaxNode
                    | :? BlockSyntax
                    | :? EqualsValueClauseSyntax
                    | :? PrimaryConstructorBaseTypeSyntax
                    | :? AttributeSyntax -> node
                    | _ -> null

                if not (isNull executable) then
                    let operation = source.SemanticModel.GetOperation(executable)

                    if not (isNull operation) then
                        let mutable root = operation

                        while not (isNull root.Parent) do
                            root <- root.Parent

                        if roots.Add root then
                            for item in root.DescendantsAndSelf() do
                                if obj.ReferenceEquals(item.Syntax.SyntaxTree, source.Tree) then
                                    yield item
        }

    let isStringToken (token: SyntaxToken) =
        match token.Parent with
        | :? LiteralExpressionSyntax as literal ->
            literal.IsKind(SyntaxKind.StringLiteralExpression)
            || literal.IsKind(SyntaxKind.Utf8StringLiteralExpression)
        | :? InterpolatedStringTextSyntax -> token.IsKind(SyntaxKind.InterpolatedStringTextToken)
        | _ -> false
