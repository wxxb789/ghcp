namespace Ghcp.CodecTests;

internal static partial class TypeScriptModuleAnalyzer
{
    private sealed partial class Parser
    {
        private Expr ParseExpression()
        {
            Expr first = ParseAssignmentExpression();
            if (!Is(","))
            {
                return first;
            }

            var expressions = new List<Expr> { first };
            while (Match(","))
            {
                expressions.Add(ParseAssignmentExpression());
            }

            return new SequenceExpr(expressions);
        }

        private Expr ParseAssignmentExpression()
        {
            if (Match("..."))
            {
                return new SpreadExpr(ParseAssignmentExpression());
            }

            if (IsIdentifier("async") && IsArrowAfterAsync())
            {
                Next();
                return ParseArrowFunction(isAsync: true);
            }

            if (Is("(") && IsArrowAhead(_position))
            {
                return ParseArrowFunction(isAsync: false);
            }

            Expr left = ParseConditionalExpression();
            if (Is("=>") && left is IdentifierExpr identifier)
            {
                Next();
                return ParseArrowBody([new IdentifierPattern(identifier.Name)], isAsync: false);
            }

            if (IsAssignmentOperator(Current.Text))
            {
                string op = Next().Text;
                Expr right = ParseAssignmentExpression();
                return new BinaryExpr(op, left, right);
            }

            return left;
        }

        private static bool IsAssignmentOperator(string text) =>
            text is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "**=" or "<<=" or ">>="
                or ">>>=" or "&=" or "|=" or "^=" or "&&=" or "||=" or "??=";

        private bool IsArrowAfterAsync()
        {
            Token next = Peek(1);
            if (next.Text == "(")
            {
                return IsArrowAhead(_position + 1);
            }

            return next.Kind == TokenKind.Identifier && Peek(2).Text == "=>";
        }

        private bool IsArrowAhead(int openParenIndex)
        {
            int depth = 0;
            for (int index = openParenIndex; index < _tokens.Count; index++)
            {
                string text = _tokens[index].Text;
                if (text == "(")
                {
                    depth++;
                }
                else if (text == ")")
                {
                    depth--;
                    if (depth == 0)
                    {
                        return index + 1 < _tokens.Count && _tokens[index + 1].Text == "=>";
                    }
                }
            }

            return false;
        }

        private FunctionExpr ParseArrowFunction(bool isAsync)
        {
            List<Pattern> parameters = ParseParameterList();
            Expect("=>");
            return ParseArrowBody(parameters, isAsync);
        }

        private FunctionExpr ParseArrowBody(List<Pattern> parameters, bool isAsync)
        {
            if (Is("{"))
            {
                return new FunctionExpr(null, parameters, ParseBlock(), ArrowBody: null, isAsync);
            }

            return new FunctionExpr(null, parameters, Body: null, ParseAssignmentExpression(), isAsync);
        }

        private Expr ParseConditionalExpression()
        {
            Expr test = ParseBinaryExpression(0);
            if (!Is("?"))
            {
                return test;
            }

            Next();
            Expr consequent = ParseAssignmentExpression();
            Expect(":");
            Expr alternate = ParseAssignmentExpression();
            return new ConditionalExpr(test, consequent, alternate);
        }

        private Expr ParseBinaryExpression(int minimumPrecedence)
        {
            Expr left = ParseUnaryExpression();
            while (TryBinaryPrecedence(Current.Text, out int precedence, out bool rightAssociative)
                && precedence >= minimumPrecedence)
            {
                string op = Next().Text;
                Expr right = ParseBinaryExpression(rightAssociative ? precedence : precedence + 1);
                left = new BinaryExpr(op, left, right);
            }

            return left;
        }

        private static bool TryBinaryPrecedence(string text, out int precedence, out bool rightAssociative)
        {
            rightAssociative = false;
            switch (text)
            {
                case "??":
                    precedence = 1;
                    return true;
                case "||":
                    precedence = 2;
                    return true;
                case "&&":
                    precedence = 3;
                    return true;
                case "|":
                    precedence = 4;
                    return true;
                case "^":
                    precedence = 5;
                    return true;
                case "&":
                    precedence = 6;
                    return true;
                case "==":
                case "!=":
                case "===":
                case "!==":
                    precedence = 7;
                    return true;
                case "<":
                case ">":
                case "<=":
                case ">=":
                case "in":
                case "instanceof":
                    precedence = 8;
                    return true;
                case "<<":
                case ">>":
                case ">>>":
                    precedence = 9;
                    return true;
                case "+":
                case "-":
                    precedence = 10;
                    return true;
                case "*":
                case "/":
                case "%":
                    precedence = 11;
                    return true;
                case "**":
                    precedence = 12;
                    rightAssociative = true;
                    return true;
                default:
                    precedence = 0;
                    return false;
            }
        }

        private Expr ParseUnaryExpression()
        {
            if (Current.Text is "!" or "~" or "+" or "-" or "typeof" or "void" or "delete" or "await")
            {
                string op = Next().Text;
                Expr argument = ParseUnaryExpression();
                return op == "await" ? new AwaitExpr(argument) : new UnaryExpr(op, argument);
            }

            if (Current.Text is "++" or "--")
            {
                string op = Next().Text;
                return new UnaryExpr(op, ParseUnaryExpression());
            }

            if (Is("new"))
            {
                Next();
                Expr callee = ParsePrimaryExpression();
                callee = ParseSuffix(callee, allowCalls: false);
                List<Expr> arguments = Is("(") ? ParseArguments() : [];
                return ParseSuffix(new CallExpr(callee, arguments, IsNew: true, Optional: false), allowCalls: true);
            }

            return ParsePostfixExpression();
        }

        private Expr ParsePostfixExpression()
        {
            Expr primary = ParsePrimaryExpression();
            return ParseSuffix(primary, allowCalls: true);
        }

        private Expr ParseSuffix(Expr expression, bool allowCalls)
        {
            while (true)
            {
                if (Is("?."))
                {
                    Next();
                    if (Is("(") && allowCalls)
                    {
                        expression = new CallExpr(expression, ParseArguments(), IsNew: false, Optional: true);
                    }
                    else if (Match("["))
                    {
                        Expr computed = ParseExpression();
                        Expect("]");
                        expression = new MemberExpr(expression, PropertyName: null, computed, Optional: true);
                    }
                    else
                    {
                        string name = ExpectPropertyName();
                        expression = new MemberExpr(expression, name, ComputedProperty: null, Optional: true);
                    }

                    continue;
                }

                if (Match("."))
                {
                    string name = ExpectPropertyName();
                    expression = new MemberExpr(expression, name, ComputedProperty: null, Optional: false);
                    continue;
                }

                if (Match("["))
                {
                    Expr computed = ParseExpression();
                    Expect("]");
                    expression = new MemberExpr(expression, PropertyName: null, computed, Optional: false);
                    continue;
                }

                if (allowCalls && Is("("))
                {
                    expression = new CallExpr(expression, ParseArguments(), IsNew: false, Optional: false);
                    continue;
                }

                if (Current.Text is "++" or "--" && Current.Line == Peek(-1).Line)
                {
                    string op = Next().Text;
                    expression = new UnaryExpr(op, expression);
                    continue;
                }

                return expression;
            }
        }

        private List<Expr> ParseArguments()
        {
            Expect("(");
            var arguments = new List<Expr>();
            while (!Is(")"))
            {
                arguments.Add(ParseAssignmentExpression());
                if (!Match(","))
                {
                    break;
                }
            }

            Expect(")");
            return arguments;
        }

        private Expr ParsePrimaryExpression()
        {
            if (Match("("))
            {
                Expr inner = ParseExpression();
                Expect(")");
                return inner;
            }

            if (Current.Kind is TokenKind.String or TokenKind.Number)
            {
                Token token = Next();
                return new LiteralExpr(token.Kind == TokenKind.String ? token.StringValue : null);
            }

            if (Current.Kind == TokenKind.Template)
            {
                Token token = Next();
                var expressions = new List<Expr>();
                foreach (string part in token.TemplateParts ?? [])
                {
                    expressions.Add(new Parser(part).ParseExpressionOnly());
                }

                return new TemplateExpr(expressions);
            }

            if (Current.Kind == TokenKind.Identifier)
            {
                string text = Current.Text;
                if (text is "true" or "false" or "null" or "undefined" or "this" or "super")
                {
                    Next();
                    return new LiteralExpr(null);
                }

                if (text == "function")
                {
                    return ParseFunctionExpression(isAsync: false);
                }

                if (text == "async" && Peek(1).Text == "function")
                {
                    Next();
                    return ParseFunctionExpression(isAsync: true);
                }

                if (text == "class")
                {
                    return ParseClassExpression();
                }

                Next();
                return new IdentifierExpr(text);
            }

            if (Is("{"))
            {
                return ParseObjectExpression();
            }

            if (Match("["))
            {
                var elements = new List<Expr>();
                while (!Is("]"))
                {
                    if (Match(","))
                    {
                        elements.Add(new LiteralExpr(null));
                        continue;
                    }

                    elements.Add(ParseAssignmentExpression());
                    if (!Match(","))
                    {
                        break;
                    }
                }

                Expect("]");
                return new ArrayExpr(elements);
            }

            if (Is("..."))
            {
                Next();
                return new SpreadExpr(ParseAssignmentExpression());
            }

            throw Error("unexpected token in expression");
        }

        private ObjectExpr ParseObjectExpression()
        {
            Expect("{");
            var properties = new List<ObjectProperty>();
            while (!Is("}"))
            {
                if (Match("..."))
                {
                    properties.Add(new ObjectProperty(Spread: true, ComputedKey: null, ParseAssignmentExpression()));
                }
                else if (Match("["))
                {
                    Expr computed = ParseExpression();
                    Expect("]");
                    Expect(":");
                    Expr value = ParseAssignmentExpression();
                    properties.Add(new ObjectProperty(Spread: false, computed, value));
                }
                else
                {
                    string key = ExpectPropertyName();
                    if (Match(":"))
                    {
                        Expr value = ParseAssignmentExpression();
                        properties.Add(new ObjectProperty(Spread: false, ComputedKey: null, value));
                    }
                    else if (Is("("))
                    {
                        List<Pattern> parameters = ParseParameterList();
                        BlockStmt body = ParseBlock();
                        properties.Add(new ObjectProperty(
                            Spread: false,
                            ComputedKey: null,
                            new FunctionExpr(null, parameters, body, ArrowBody: null, IsAsync: false)));
                    }
                    else
                    {
                        properties.Add(new ObjectProperty(
                            Spread: false,
                            ComputedKey: null,
                            new IdentifierExpr(key)));
                    }
                }

                if (!Match(","))
                {
                    break;
                }
            }

            Expect("}");
            return new ObjectExpr(properties);
        }

        private FunctionExpr ParseFunctionExpression(bool isAsync)
        {
            Expect("function");
            string? name = null;
            if (Current.Kind == TokenKind.Identifier && !Is("("))
            {
                name = Next().Text;
            }

            List<Pattern> parameters = ParseParameterList();
            BlockStmt body = ParseBlock();
            return new FunctionExpr(name, parameters, body, ArrowBody: null, isAsync);
        }

        private ClassExpr ParseClassExpression()
        {
            Expect("class");
            string? name = null;
            if (Current.Kind == TokenKind.Identifier && !Is("{") && !Is("extends"))
            {
                name = Next().Text;
            }

            return new ClassExpr(name, ParseClassTail());
        }
    }
}
