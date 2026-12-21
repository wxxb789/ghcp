namespace Ghcp.CodecTests;

internal static partial class TypeScriptModuleAnalyzer
{
    private enum TokenKind
    {
        Identifier,
        String,
        Number,
        Template,
        Punct,
        EndOfFile,
    }

    private readonly record struct Token(
        TokenKind Kind,
        string Text,
        string? StringValue,
        IReadOnlyList<string>? TemplateParts,
        int Line);

    private sealed partial class Parser
    {
        private static readonly string[] MultiPunctuation =
        [
            ">>>=", "===", "!==", ">>>", "**=", "&&=", "||=", "??=", "<<=", ">>=",
            "...", "=>", "?.", "??", "&&", "||", "==", "!=", "<=", ">=", "++", "--",
            "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "**", "<<", ">>",
        ];

        private readonly List<Token> _tokens;
        private int _position;

        public Parser(string source)
        {
            _tokens = Tokenize(source);
        }

        private Token Current => _tokens[_position];

        public List<Stmt> ParseProgram()
        {
            var statements = new List<Stmt>();
            while (Current.Kind != TokenKind.EndOfFile)
            {
                if (Match(";"))
                {
                    continue;
                }

                statements.Add(ParseStatement());
            }

            return statements;
        }

        public Expr ParseExpressionOnly()
        {
            Expr expression = ParseExpression();
            if (Current.Kind != TokenKind.EndOfFile)
            {
                throw Error("unexpected token after expression");
            }

            return expression;
        }

        private Token Peek(int offset) =>
            _position + offset < _tokens.Count ? _tokens[_position + offset] : _tokens[^1];

        private Token Next() => _tokens[_position++];

        private bool Is(string text) => Current.Text == text;

        private bool IsIdentifier(string text) => Current.Kind == TokenKind.Identifier && Current.Text == text;

        private bool Match(string text)
        {
            if (Current.Text != text)
            {
                return false;
            }

            _position++;
            return true;
        }

        private void Expect(string text)
        {
            if (!Match(text))
            {
                throw Error($"expected '{text}'");
            }
        }

        private string ExpectIdentifier()
        {
            if (Current.Kind != TokenKind.Identifier)
            {
                throw Error("expected identifier");
            }

            return Next().Text;
        }

        private string ExpectPropertyName()
        {
            if (Current.Kind is TokenKind.Identifier or TokenKind.Number)
            {
                return Next().Text;
            }

            if (Current.Kind == TokenKind.String)
            {
                return Next().StringValue ?? string.Empty;
            }

            throw Error("expected property name");
        }

        private string ExpectString()
        {
            if (Current.Kind != TokenKind.String)
            {
                throw Error("expected string literal");
            }

            return Next().StringValue ?? string.Empty;
        }

        private InvalidOperationException Error(string message) =>
            new($"{message} at line {Current.Line} near '{Current.Text}'");

        private Stmt ParseStatement()
        {
            if (Match(";"))
            {
                return new EmptyStmt();
            }

            if (Is("{"))
            {
                return ParseBlock();
            }

            if (Is("import"))
            {
                return ParseImport();
            }

            if (Is("export"))
            {
                Next();
                if (Is("default"))
                {
                    Next();
                }

                return ParseStatement();
            }

            if (Is("const") || Is("let") || Is("var"))
            {
                return ParseVariableDeclaration(consumeSemicolon: true);
            }

            if (Is("function"))
            {
                return ParseFunctionDeclaration(isAsync: false);
            }

            if (Is("async") && Peek(1).Text == "function")
            {
                Next();
                return ParseFunctionDeclaration(isAsync: true);
            }

            if (Is("class"))
            {
                return ParseClassDeclaration();
            }

            if (Match("if"))
            {
                return ParseIf();
            }

            if (Match("for"))
            {
                Match("await");
                return ParseFor();
            }

            if (Match("while"))
            {
                return ParseWhile();
            }

            if (Match("do"))
            {
                return ParseDoWhile();
            }

            if (Match("return"))
            {
                return ParseReturn();
            }

            if (Match("throw"))
            {
                Expr argument = ParseExpression();
                Match(";");
                return new ThrowStmt(argument);
            }

            if (Match("try"))
            {
                return ParseTry();
            }

            if (Match("switch"))
            {
                return ParseSwitch();
            }

            if (Match("break"))
            {
                if (Current.Kind == TokenKind.Identifier)
                {
                    Next();
                }

                Match(";");
                return new BreakStmt();
            }

            if (Match("continue"))
            {
                if (Current.Kind == TokenKind.Identifier)
                {
                    Next();
                }

                Match(";");
                return new ContinueStmt();
            }

            Expr expression = ParseExpression();
            Match(";");
            return new ExpressionStmt(expression);
        }

        private ImportStmt ParseImport()
        {
            Expect("import");
            if (Current.Kind == TokenKind.String)
            {
                string sideEffect = ExpectString();
                Match(";");
                return new ImportStmt([], sideEffect, TypeOnly: false);
            }

            bool typeOnly = false;
            if (IsIdentifier("type") && (Peek(1).Text == "{" || Peek(1).Text == "*"))
            {
                Next();
                typeOnly = true;
            }

            var bindings = new List<ImportBinding>();
            while (!Is("from"))
            {
                if (Match("*"))
                {
                    Expect("as");
                    bindings.Add(new ImportBinding(ExpectIdentifier(), ImportedName: null, Namespace: true));
                }
                else if (Match("{"))
                {
                    while (!Is("}"))
                    {
                        bool memberTypeOnly = false;
                        if (IsIdentifier("type")
                            && Peek(1).Kind == TokenKind.Identifier
                            && Peek(1).Text != "as")
                        {
                            Next();
                            memberTypeOnly = true;
                        }

                        string name = ExpectIdentifier();
                        string local = name;
                        if (Match("as"))
                        {
                            local = ExpectIdentifier();
                        }

                        if (!typeOnly && !memberTypeOnly)
                        {
                            bindings.Add(new ImportBinding(local, name, Namespace: false));
                        }

                        if (!Match(","))
                        {
                            break;
                        }
                    }

                    Expect("}");
                }
                else if (Current.Kind == TokenKind.Identifier && !Is("from"))
                {
                    bindings.Add(new ImportBinding(Next().Text, "default", Namespace: false));
                }
                else
                {
                    throw Error("malformed import clause");
                }

                Match(",");
            }

            Expect("from");
            string specifier = ExpectString();
            Match(";");
            return new ImportStmt(bindings, specifier, typeOnly);
        }

        private VariableStmt ParseVariableDeclaration(bool consumeSemicolon)
        {
            string kind = Next().Text;
            var declarators = new List<VariableDeclarator>();
            while (true)
            {
                Pattern pattern = ParseBindingPattern(allowDefault: false);
                Expr? init = null;
                if (Match("="))
                {
                    init = ParseAssignmentExpression();
                }

                declarators.Add(new VariableDeclarator(pattern, init));
                if (!Match(","))
                {
                    break;
                }
            }

            if (consumeSemicolon)
            {
                Match(";");
            }

            return new VariableStmt(kind, declarators);
        }

        private FunctionDeclStmt ParseFunctionDeclaration(bool isAsync)
        {
            Expect("function");
            string name = ExpectIdentifier();
            List<Pattern> parameters = ParseParameterList();
            BlockStmt body = ParseBlock();
            return new FunctionDeclStmt(name, parameters, body, isAsync);
        }

        private ClassDeclStmt ParseClassDeclaration()
        {
            Expect("class");
            string name = ExpectIdentifier();
            return new ClassDeclStmt(name, ParseClassTail());
        }

        private List<ClassMethod> ParseClassTail()
        {
            if (Match("extends"))
            {
                _ = ParsePostfixExpression();
            }

            Expect("{");
            var methods = new List<ClassMethod>();
            while (!Is("}"))
            {
                if (Match(";"))
                {
                    continue;
                }

                if (IsIdentifier("static") && Peek(1).Text != "(" && Peek(1).Text != "=")
                {
                    Next();
                }

                if (IsIdentifier("async") && Peek(1).Text != "(")
                {
                    Next();
                }

                if ((IsIdentifier("get") || IsIdentifier("set"))
                    && Peek(1).Kind == TokenKind.Identifier
                    && Peek(1).Text != "(")
                {
                    Next();
                }

                string name = ExpectPropertyName();
                if (Is("("))
                {
                    List<Pattern> parameters = ParseParameterList();
                    BlockStmt body = ParseBlock();
                    methods.Add(new ClassMethod(name, parameters, body));
                }
                else
                {
                    if (Match("="))
                    {
                        _ = ParseAssignmentExpression();
                    }

                    Match(";");
                }
            }

            Expect("}");
            return methods;
        }

        private BlockStmt ParseBlock()
        {
            Expect("{");
            var statements = new List<Stmt>();
            while (!Is("}"))
            {
                if (Current.Kind == TokenKind.EndOfFile)
                {
                    throw Error("unterminated block");
                }

                if (Match(";"))
                {
                    continue;
                }

                statements.Add(ParseStatement());
            }

            Expect("}");
            return new BlockStmt(statements);
        }

        private List<Pattern> ParseParameterList()
        {
            Expect("(");
            var parameters = new List<Pattern>();
            while (!Is(")"))
            {
                parameters.Add(ParseBindingPattern(allowDefault: true));
                if (!Match(","))
                {
                    break;
                }
            }

            Expect(")");
            return parameters;
        }

        private Pattern ParseBindingPattern(bool allowDefault)
        {
            Pattern pattern;
            if (Match("..."))
            {
                return new RestPattern(ParseBindingPattern(allowDefault: false));
            }

            if (Match("{"))
            {
                var properties = new List<ObjectPatternProperty>();
                while (!Is("}"))
                {
                    if (Match("..."))
                    {
                        properties.Add(new ObjectPatternProperty(
                            Rest: true,
                            ComputedKey: null,
                            Value: ParseBindingPattern(allowDefault: false),
                            Default: null));
                        break;
                    }

                    if (Match("["))
                    {
                        Expr computed = ParseExpression();
                        Expect("]");
                        Expect(":");
                        Pattern value = ParseBindingPattern(allowDefault: false);
                        Expr? defaultValue = Match("=") ? ParseAssignmentExpression() : null;
                        properties.Add(new ObjectPatternProperty(false, computed, value, defaultValue));
                    }
                    else
                    {
                        string key = ExpectPropertyName();
                        if (Match(":"))
                        {
                            Pattern value = ParseBindingPattern(allowDefault: false);
                            Expr? defaultValue = Match("=") ? ParseAssignmentExpression() : null;
                            properties.Add(new ObjectPatternProperty(false, null, value, defaultValue));
                        }
                        else
                        {
                            Pattern value = new IdentifierPattern(key);
                            Expr? defaultValue = Match("=") ? ParseAssignmentExpression() : null;
                            properties.Add(new ObjectPatternProperty(false, null, value, defaultValue));
                        }
                    }

                    if (!Match(","))
                    {
                        break;
                    }
                }

                Expect("}");
                pattern = new ObjectPattern(properties);
            }
            else if (Match("["))
            {
                var elements = new List<Pattern?>();
                while (!Is("]"))
                {
                    if (Match(","))
                    {
                        elements.Add(null);
                        continue;
                    }

                    elements.Add(ParseBindingPattern(allowDefault: true));
                    if (!Match(","))
                    {
                        break;
                    }
                }

                Expect("]");
                pattern = new ArrayPattern(elements);
            }
            else
            {
                pattern = new IdentifierPattern(ExpectIdentifier());
            }

            if (allowDefault && Match("="))
            {
                return new AssignmentPattern(pattern, ParseAssignmentExpression());
            }

            return pattern;
        }

        private IfStmt ParseIf()
        {
            Expect("(");
            Expr test = ParseExpression();
            Expect(")");
            Stmt consequent = ParseStatement();
            Stmt? alternate = Match("else") ? ParseStatement() : null;
            return new IfStmt(test, consequent, alternate);
        }

        private Stmt ParseFor()
        {
            Expect("(");
            if (Is("const") || Is("let") || Is("var"))
            {
                string kind = Next().Text;
                Pattern first = ParseBindingPattern(allowDefault: false);
                if (Is("of") || Is("in"))
                {
                    Next();
                    Expr right = ParseAssignmentExpression();
                    Expect(")");
                    Stmt body = ParseStatement();
                    return new ForEachStmt(
                        new VariableStmt(kind, [new VariableDeclarator(first, null)]),
                        Pattern: null,
                        right,
                        body);
                }

                var declarators = new List<VariableDeclarator>();
                Expr? firstInit = null;
                if (Match("="))
                {
                    firstInit = ParseAssignmentExpression();
                }

                declarators.Add(new VariableDeclarator(first, firstInit));
                while (Match(","))
                {
                    Pattern pattern = ParseBindingPattern(allowDefault: false);
                    Expr? init = Match("=") ? ParseAssignmentExpression() : null;
                    declarators.Add(new VariableDeclarator(pattern, init));
                }

                Expect(";");
                Expr? test = Is(";") ? null : ParseExpression();
                Expect(";");
                Expr? update = Is(")") ? null : ParseExpression();
                Expect(")");
                Stmt loopBody = ParseStatement();
                return new ForStmt(new VariableStmt(kind, declarators), test, update, loopBody);
            }

            Expr? initExpression = Is(";") ? null : ParseExpression();
            Expect(";");
            Expr? testExpression = Is(";") ? null : ParseExpression();
            Expect(";");
            Expr? updateExpression = Is(")") ? null : ParseExpression();
            Expect(")");
            Stmt bodyStatement = ParseStatement();
            return new ForStmt(
                initExpression is null ? null : new ExpressionStmt(initExpression),
                testExpression,
                updateExpression,
                bodyStatement);
        }

        private WhileStmt ParseWhile()
        {
            Expect("(");
            Expr test = ParseExpression();
            Expect(")");
            return new WhileStmt(test, ParseStatement());
        }

        private DoWhileStmt ParseDoWhile()
        {
            Stmt body = ParseStatement();
            Expect("while");
            Expect("(");
            Expr test = ParseExpression();
            Expect(")");
            Match(";");
            return new DoWhileStmt(body, test);
        }

        private ReturnStmt ParseReturn()
        {
            Token keyword = _tokens[_position - 1];
            Expr? argument = null;
            if (Current.Kind != TokenKind.EndOfFile
                && Current.Text != ";"
                && Current.Text != "}"
                && Current.Line == keyword.Line)
            {
                argument = ParseExpression();
            }

            Match(";");
            return new ReturnStmt(argument);
        }

        private TryStmt ParseTry()
        {
            BlockStmt body = ParseBlock();
            CatchClause? clause = null;
            if (Match("catch"))
            {
                Pattern? parameter = null;
                if (Match("("))
                {
                    parameter = ParseBindingPattern(allowDefault: false);
                    Expect(")");
                }

                clause = new CatchClause(parameter, ParseBlock());
            }

            BlockStmt? finalizer = Match("finally") ? ParseBlock() : null;
            return new TryStmt(body, clause, finalizer);
        }

        private SwitchStmt ParseSwitch()
        {
            Expect("(");
            Expr discriminant = ParseExpression();
            Expect(")");
            Expect("{");
            var cases = new List<SwitchCase>();
            while (!Is("}"))
            {
                Expr? test = null;
                if (Match("case"))
                {
                    test = ParseExpression();
                    Expect(":");
                }
                else if (Match("default"))
                {
                    Expect(":");
                }
                else
                {
                    throw Error("expected case or default");
                }

                var statements = new List<Stmt>();
                while (!Is("case") && !Is("default") && !Is("}"))
                {
                    if (Match(";"))
                    {
                        continue;
                    }

                    statements.Add(ParseStatement());
                }

                cases.Add(new SwitchCase(test, statements));
            }

            Expect("}");
            return new SwitchStmt(discriminant, cases);
        }
    }
}
