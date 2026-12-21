namespace Ghcp.CodecTests;

/// <summary>
/// Parses a committed generator script into a TypeScript/JavaScript AST and resolves identifier
/// references through lexical scopes. A call counts for provenance only when its callee resolves to
/// a value/namespace binding imported from a <c>ghc-proxy/src/</c> module; local declarations that
/// shadow an imported name resolve to the local binding instead.
/// </summary>
internal static partial class TypeScriptModuleAnalyzer
{
    internal sealed record Analysis(
        bool ImportsGhcProxySource,
        bool CallsOracleEntrypoint,
        IReadOnlyList<string> ImportedBindings);

    private static readonly HashSet<(string Module, string Export)> ApprovedOracleEntrypoints =
    [
        ("src/server.ts", "createServer"),
        ("src/server.ts", "toErrorResponse"),
        ("src/lib/error.ts", "throwUpstreamError"),
        ("src/transform/responses-upstream.ts", "createResponsesTerminalObservers"),
        ("src/transform/responses-upstream.ts", "shapeResponsesUpstreamPayload"),
        ("src/ingest/validation/responses.ts", "parseResponsesPayload"),
        ("src/ingest/validation/responses.ts", "parseResponsesInputTokensPayload"),
    ];

    internal static Analysis Analyze(string source)
    {
        var parser = new Parser(source);
        List<Stmt> statements = parser.ParseProgram();
        bool importsGhc = false;
        var importedBindings = new SortedSet<string>(StringComparer.Ordinal);
        var moduleScope = new Scope(parent: null, isFunction: true);

        foreach (Stmt statement in statements)
        {
            if (statement is not ImportStmt import)
            {
                continue;
            }

            string? module = GhcProxyModule(import.Specifier);
            bool fromGhcProxy = import.Specifier.Contains("ghc-proxy/src/", StringComparison.Ordinal);
            importsGhc |= fromGhcProxy;
            if (import.TypeOnly)
            {
                continue;
            }

            foreach (ImportBinding binding in import.Bindings)
            {
                if (module is not null)
                {
                    moduleScope.Declare(
                        binding.Local,
                        binding.Namespace
                            ? new Binding(BindingKind.GhcNamespace, module, null)
                            : new Binding(BindingKind.GhcValue, module, binding.ImportedName));
                    importedBindings.Add(binding.Local);
                }
                else
                {
                    moduleScope.Declare(binding.Local, default);
                }
            }
        }

        var resolver = new Resolver();
        resolver.WalkStatements(statements, moduleScope);
        return new Analysis(importsGhc, resolver.CallsOracleEntrypoint, importedBindings.ToList());
    }

    private static string? GhcProxyModule(string specifier)
    {
        const string Marker = "ghc-proxy/";
        int marker = specifier.IndexOf(Marker, StringComparison.Ordinal);
        if (marker < 0 || (marker > 0 && specifier[marker - 1] != '/'))
        {
            return null;
        }

        string module = specifier[(marker + Marker.Length)..];
        int suffix = module.IndexOfAny(['?', '#']);
        if (suffix >= 0)
        {
            module = module[..suffix];
        }

        return module.StartsWith("src/", StringComparison.Ordinal) ? module : null;
    }

    private static bool IsApprovedOracleEntrypoint(string module, string exportName) =>
        ApprovedOracleEntrypoints.Contains((module, exportName));

    private enum BindingKind
    {
        Local,
        GhcValue,
        GhcNamespace,
    }

    private readonly record struct Binding(BindingKind Kind, string? Module = null, string? ExportName = null);

    private sealed class Scope(Scope? parent, bool isFunction)
    {
        private readonly Dictionary<string, Binding> _bindings = new(StringComparer.Ordinal);

        public Scope? Parent { get; } = parent;

        public bool IsFunction { get; } = isFunction;

        public void Declare(string name, Binding binding) => _bindings[name] = binding;

        public Binding Resolve(string name)
        {
            for (Scope? scope = this; scope is not null; scope = scope.Parent)
            {
                if (scope._bindings.TryGetValue(name, out Binding binding))
                {
                    return binding;
                }
            }

            return default;
        }
    }

    private sealed class Resolver
    {
        public bool CallsOracleEntrypoint { get; private set; }

        public void WalkStatements(List<Stmt> statements, Scope scope)
        {
            Predeclare(statements, scope);
            foreach (Stmt statement in statements)
            {
                WalkStatement(statement, scope);
            }
        }

        private static Scope FunctionScopeOf(Scope scope)
        {
            Scope current = scope;
            while (!current.IsFunction && current.Parent is not null)
            {
                current = current.Parent;
            }

            return current;
        }

        private static void Predeclare(List<Stmt> statements, Scope scope)
        {
            Scope functionScope = FunctionScopeOf(scope);
            foreach (Stmt statement in statements)
            {
                switch (statement)
                {
                    case FunctionDeclStmt function:
                        scope.Declare(function.Name, default);
                        break;
                    case ClassDeclStmt type:
                        scope.Declare(type.Name, default);
                        break;
                    case VariableStmt variable:
                        Scope target = variable.Kind == "var" ? functionScope : scope;
                        foreach (VariableDeclarator declarator in variable.Declarators)
                        {
                            DeclarePattern(declarator.Target, target);
                        }

                        break;
                }
            }
        }

        private static void DeclarePattern(Pattern pattern, Scope scope)
        {
            switch (pattern)
            {
                case IdentifierPattern identifier:
                    scope.Declare(identifier.Name, default);
                    break;
                case AssignmentPattern assignment:
                    DeclarePattern(assignment.Target, scope);
                    break;
                case RestPattern rest:
                    DeclarePattern(rest.Argument, scope);
                    break;
                case ObjectPattern obj:
                    foreach (ObjectPatternProperty property in obj.Properties)
                    {
                        DeclarePattern(property.Value, scope);
                    }

                    break;
                case ArrayPattern array:
                    foreach (Pattern? element in array.Elements)
                    {
                        if (element is not null)
                        {
                            DeclarePattern(element, scope);
                        }
                    }

                    break;
            }
        }

        private void WalkStatement(Stmt statement, Scope scope)
        {
            switch (statement)
            {
                case ImportStmt:
                case EmptyStmt:
                case BreakStmt:
                case ContinueStmt:
                    break;
                case BlockStmt block:
                    WalkStatements(block.Statements, new Scope(scope, isFunction: false));
                    break;
                case VariableStmt variable:
                    foreach (VariableDeclarator declarator in variable.Declarators)
                    {
                        WalkPatternExpressions(declarator.Target, scope);
                        WalkExpression(declarator.Init, scope);
                    }

                    break;
                case FunctionDeclStmt function:
                    WalkFunction(function.Params, function.Body, arrowBody: null, scope);
                    break;
                case ClassDeclStmt type:
                    WalkMethods(type.Methods, scope);
                    break;
                case IfStmt branch:
                    WalkExpression(branch.Test, scope);
                    WalkStatement(branch.Consequent, scope);
                    if (branch.Alternate is not null)
                    {
                        WalkStatement(branch.Alternate, scope);
                    }

                    break;
                case ForStmt loop:
                    {
                        var loopScope = new Scope(scope, isFunction: false);
                        if (loop.Init is not null)
                        {
                            Predeclare([loop.Init], loopScope);
                            WalkStatement(loop.Init, loopScope);
                        }

                        WalkExpression(loop.Test, loopScope);
                        WalkExpression(loop.Update, loopScope);
                        WalkStatement(loop.Body, loopScope);
                        break;
                    }
                case ForEachStmt loop:
                    {
                        WalkExpression(loop.Right, scope);
                        var loopScope = new Scope(scope, isFunction: false);
                        if (loop.Declaration is not null)
                        {
                            Predeclare([loop.Declaration], loopScope);
                            WalkStatement(loop.Declaration, loopScope);
                        }

                        if (loop.Pattern is not null)
                        {
                            DeclarePattern(loop.Pattern, loopScope);
                            WalkPatternExpressions(loop.Pattern, loopScope);
                        }

                        WalkStatement(loop.Body, loopScope);
                        break;
                    }
                case WhileStmt loop:
                    WalkExpression(loop.Test, scope);
                    WalkStatement(loop.Body, scope);
                    break;
                case DoWhileStmt loop:
                    WalkStatement(loop.Body, scope);
                    WalkExpression(loop.Test, scope);
                    break;
                case ReturnStmt ret:
                    WalkExpression(ret.Argument, scope);
                    break;
                case ThrowStmt thrown:
                    WalkExpression(thrown.Argument, scope);
                    break;
                case TryStmt attempt:
                    WalkStatements(attempt.Body.Statements, new Scope(scope, isFunction: false));
                    if (attempt.Catch is { } clause)
                    {
                        var catchScope = new Scope(scope, isFunction: false);
                        if (clause.Param is not null)
                        {
                            DeclarePattern(clause.Param, catchScope);
                            WalkPatternExpressions(clause.Param, catchScope);
                        }

                        WalkStatements(clause.Body.Statements, catchScope);
                    }

                    if (attempt.Finalizer is not null)
                    {
                        WalkStatements(attempt.Finalizer.Statements, new Scope(scope, isFunction: false));
                    }

                    break;
                case SwitchStmt switchStatement:
                    {
                        WalkExpression(switchStatement.Discriminant, scope);
                        var switchScope = new Scope(scope, isFunction: false);
                        foreach (SwitchCase item in switchStatement.Cases)
                        {
                            Predeclare(item.Statements, switchScope);
                        }

                        foreach (SwitchCase item in switchStatement.Cases)
                        {
                            WalkExpression(item.Test, switchScope);
                            foreach (Stmt inner in item.Statements)
                            {
                                WalkStatement(inner, switchScope);
                            }
                        }

                        break;
                    }
                case ExpressionStmt expression:
                    WalkExpression(expression.Expression, scope);
                    break;
            }
        }

        private void WalkFunction(
            List<Pattern> parameters,
            BlockStmt? body,
            Expr? arrowBody,
            Scope parent)
        {
            var functionScope = new Scope(parent, isFunction: true);
            foreach (Pattern parameter in parameters)
            {
                DeclarePattern(parameter, functionScope);
            }

            foreach (Pattern parameter in parameters)
            {
                WalkPatternExpressions(parameter, functionScope);
            }

            if (body is not null)
            {
                Predeclare(body.Statements, functionScope);
                foreach (Stmt statement in body.Statements)
                {
                    WalkStatement(statement, functionScope);
                }
            }
            else
            {
                WalkExpression(arrowBody, functionScope);
            }
        }

        private void WalkMethods(List<ClassMethod> methods, Scope parent)
        {
            foreach (ClassMethod method in methods)
            {
                WalkFunction(method.Params, method.Body, arrowBody: null, parent);
            }
        }

        private void WalkPatternExpressions(Pattern pattern, Scope scope)
        {
            switch (pattern)
            {
                case IdentifierPattern:
                    break;
                case AssignmentPattern assignment:
                    WalkPatternExpressions(assignment.Target, scope);
                    WalkExpression(assignment.Default, scope);
                    break;
                case RestPattern rest:
                    WalkPatternExpressions(rest.Argument, scope);
                    break;
                case ObjectPattern obj:
                    foreach (ObjectPatternProperty property in obj.Properties)
                    {
                        WalkExpression(property.ComputedKey, scope);
                        WalkPatternExpressions(property.Value, scope);
                        WalkExpression(property.Default, scope);
                    }

                    break;
                case ArrayPattern array:
                    foreach (Pattern? element in array.Elements)
                    {
                        if (element is not null)
                        {
                            WalkPatternExpressions(element, scope);
                        }
                    }

                    break;
            }
        }

        private void WalkExpression(Expr? expression, Scope scope)
        {
            switch (expression)
            {
                case null:
                case IdentifierExpr:
                case LiteralExpr:
                    break;
                case TemplateExpr template:
                    foreach (Expr part in template.Expressions)
                    {
                        WalkExpression(part, scope);
                    }

                    break;
                case ArrayExpr array:
                    foreach (Expr element in array.Elements)
                    {
                        WalkExpression(element, scope);
                    }

                    break;
                case ObjectExpr obj:
                    foreach (ObjectProperty property in obj.Properties)
                    {
                        WalkExpression(property.ComputedKey, scope);
                        WalkExpression(property.Value, scope);
                    }

                    break;
                case FunctionExpr function:
                    WalkFunctionExpression(function, scope);
                    break;
                case ClassExpr type:
                    WalkClassExpression(type, scope);
                    break;
                case CallExpr call:
                    CheckCall(call.Callee, scope);
                    WalkExpression(call.Callee, scope);
                    foreach (Expr argument in call.Arguments)
                    {
                        WalkExpression(argument, scope);
                    }

                    break;
                case MemberExpr member:
                    WalkExpression(member.Object, scope);
                    WalkExpression(member.ComputedProperty, scope);
                    break;
                case UnaryExpr unary:
                    WalkExpression(unary.Argument, scope);
                    break;
                case BinaryExpr binary:
                    WalkExpression(binary.Left, scope);
                    WalkExpression(binary.Right, scope);
                    break;
                case ConditionalExpr conditional:
                    WalkExpression(conditional.Test, scope);
                    WalkExpression(conditional.Consequent, scope);
                    WalkExpression(conditional.Alternate, scope);
                    break;
                case AwaitExpr awaitExpression:
                    WalkExpression(awaitExpression.Argument, scope);
                    break;
                case SpreadExpr spread:
                    WalkExpression(spread.Argument, scope);
                    break;
                case SequenceExpr sequence:
                    foreach (Expr item in sequence.Expressions)
                    {
                        WalkExpression(item, scope);
                    }

                    break;
            }
        }

        private void WalkFunctionExpression(FunctionExpr function, Scope parent)
        {
            if (function.Name is not null)
            {
                var namedScope = new Scope(parent, isFunction: true);
                namedScope.Declare(function.Name, default);
                WalkFunction(function.Params, function.Body, function.ArrowBody, namedScope);
                return;
            }

            WalkFunction(function.Params, function.Body, function.ArrowBody, parent);
        }

        private void WalkClassExpression(ClassExpr type, Scope parent)
        {
            if (type.Name is null)
            {
                WalkMethods(type.Methods, parent);
                return;
            }

            var classScope = new Scope(parent, isFunction: false);
            classScope.Declare(type.Name, default);
            WalkMethods(type.Methods, classScope);
        }

        private void CheckCall(Expr callee, Scope scope)
        {
            switch (callee)
            {
                case IdentifierExpr identifier:
                    {
                        Binding binding = scope.Resolve(identifier.Name);
                        if (binding.Kind == BindingKind.GhcValue
                            && binding.Module is not null
                            && binding.ExportName is not null
                            && IsApprovedOracleEntrypoint(binding.Module, binding.ExportName))
                        {
                            CallsOracleEntrypoint = true;
                        }
                    }

                    break;
                case MemberExpr member:
                    {
                        string? propertyName = member.PropertyName
                            ?? (member.ComputedProperty as LiteralExpr)?.StringValue;
                        if (propertyName is not null && member.Object is IdentifierExpr rootIdentifier)
                        {
                            Binding binding = scope.Resolve(rootIdentifier.Name);
                            if (binding.Kind == BindingKind.GhcNamespace
                                && binding.Module is not null
                                && IsApprovedOracleEntrypoint(binding.Module, propertyName))
                            {
                                CallsOracleEntrypoint = true;
                            }
                        }

                        break;
                    }
            }
        }
    }

    private abstract record Node;

    private abstract record Stmt : Node;

    private abstract record Expr : Node;

    private abstract record Pattern : Node;

    private sealed record ImportBinding(string Local, string? ImportedName, bool Namespace);

    private sealed record ImportStmt(List<ImportBinding> Bindings, string Specifier, bool TypeOnly) : Stmt;

    private sealed record BlockStmt(List<Stmt> Statements) : Stmt;

    private sealed record VariableDeclarator(Pattern Target, Expr? Init);

    private sealed record VariableStmt(string Kind, List<VariableDeclarator> Declarators) : Stmt;

    private sealed record FunctionDeclStmt(string Name, List<Pattern> Params, BlockStmt Body, bool IsAsync) : Stmt;

    private sealed record ClassDeclStmt(string Name, List<ClassMethod> Methods) : Stmt;

    private sealed record ClassMethod(string Name, List<Pattern> Params, BlockStmt Body);

    private sealed record IfStmt(Expr Test, Stmt Consequent, Stmt? Alternate) : Stmt;

    private sealed record ForStmt(Stmt? Init, Expr? Test, Expr? Update, Stmt Body) : Stmt;

    private sealed record ForEachStmt(VariableStmt? Declaration, Pattern? Pattern, Expr Right, Stmt Body) : Stmt;

    private sealed record WhileStmt(Expr Test, Stmt Body) : Stmt;

    private sealed record DoWhileStmt(Stmt Body, Expr Test) : Stmt;

    private sealed record ReturnStmt(Expr? Argument) : Stmt;

    private sealed record ThrowStmt(Expr Argument) : Stmt;

    private sealed record TryStmt(BlockStmt Body, CatchClause? Catch, BlockStmt? Finalizer) : Stmt;

    private sealed record CatchClause(Pattern? Param, BlockStmt Body);

    private sealed record SwitchStmt(Expr Discriminant, List<SwitchCase> Cases) : Stmt;

    private sealed record SwitchCase(Expr? Test, List<Stmt> Statements);

    private sealed record ExpressionStmt(Expr Expression) : Stmt;

    private sealed record EmptyStmt : Stmt;

    private sealed record BreakStmt : Stmt;

    private sealed record ContinueStmt : Stmt;

    private sealed record IdentifierPattern(string Name) : Pattern;

    private sealed record AssignmentPattern(Pattern Target, Expr Default) : Pattern;

    private sealed record RestPattern(Pattern Argument) : Pattern;

    private sealed record ObjectPatternProperty(bool Rest, Expr? ComputedKey, Pattern Value, Expr? Default);

    private sealed record ObjectPattern(List<ObjectPatternProperty> Properties) : Pattern;

    private sealed record ArrayPattern(List<Pattern?> Elements) : Pattern;

    private sealed record IdentifierExpr(string Name) : Expr;

    private sealed record LiteralExpr(string? StringValue) : Expr;

    private sealed record TemplateExpr(List<Expr> Expressions) : Expr;

    private sealed record ArrayExpr(List<Expr> Elements) : Expr;

    private sealed record ObjectProperty(bool Spread, Expr? ComputedKey, Expr Value);

    private sealed record ObjectExpr(List<ObjectProperty> Properties) : Expr;

    private sealed record FunctionExpr(
        string? Name,
        List<Pattern> Params,
        BlockStmt? Body,
        Expr? ArrowBody,
        bool IsAsync) : Expr;

    private sealed record ClassExpr(string? Name, List<ClassMethod> Methods) : Expr;

    private sealed record CallExpr(Expr Callee, List<Expr> Arguments, bool IsNew, bool Optional) : Expr;

    private sealed record MemberExpr(Expr Object, string? PropertyName, Expr? ComputedProperty, bool Optional) : Expr;

    private sealed record UnaryExpr(string Operator, Expr Argument) : Expr;

    private sealed record BinaryExpr(string Operator, Expr Left, Expr Right) : Expr;

    private sealed record ConditionalExpr(Expr Test, Expr Consequent, Expr Alternate) : Expr;

    private sealed record AwaitExpr(Expr Argument) : Expr;

    private sealed record SpreadExpr(Expr Argument) : Expr;

    private sealed record SequenceExpr(List<Expr> Expressions) : Expr;
}
