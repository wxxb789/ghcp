using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Ghcp.HostTests;

public sealed class LiteralPolicyTests
{
    private const string Gpt5ModelIdRule = "gpt5-model-id";
    private const string MaxTokensRule = "max-tokens";
    private const string ConfigurationNamespace = "Ghcp.Features.GhcpConfiguration";
    private const string ResponsesWireNamespace = "Ghcp.Features.CopilotResponsesWire";
    private const string ResponsesProtocolNamespace = "Ghcp.Features.OpenAiResponsesProtocol";

    private static readonly Lazy<Dictionary<ushort, OpCode>> OpCodesByValue = new(BuildOpCodeTable);

    [Test, Timeout(10_000)]
    public async Task GhcpAssemblyHasNoForbiddenLiterals(CancellationToken ct)
    {
        string path = typeof(Ghcp.Hosting.GhcpApplication).Assembly.Location;
        await Assert.That(File.Exists(path)).IsTrue().Because(path);

        (List<LiteralViolation> violations, int methods, int literals) = ScanAssembly(path);

        await Assert.That(methods).IsGreaterThan(0);
        await Assert.That(literals).IsGreaterThan(0);
        await Assert.That(violations.Count).IsEqualTo(0).Because(Describe(violations));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PlantedAssemblyFiresBothRules(CancellationToken ct)
    {
        string path = Path.Combine(Path.GetTempPath(), "ghcp-literal-policy-" + Guid.NewGuid().ToString("N") + ".dll");
        try
        {
            EmitPlantedAssembly(path);
            (List<LiteralViolation> violations, _, _) = ScanAssembly(path);

            LiteralViolation[] expected =
            [
                new(Gpt5ModelIdRule, "Ghcp.Features.Planted", "gpt-5-planted"),
                new(MaxTokensRule, ResponsesWireNamespace, "max_tokens"),
            ];

            await Assert.That(violations.SequenceEqual(expected)).IsTrue().Because(Describe(violations));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static void EmitPlantedAssembly(string path)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName("LiteralPolicyPlant"), typeof(object).Assembly);
        ModuleBuilder module = builder.DefineDynamicModule("Main");
        EmitLiteralMethod(module, "Ghcp.Features.Planted", "GptLiteral", "gpt-5-planted");
        EmitLiteralMethod(module, ConfigurationNamespace, "AllowedLiteral", "gpt-5-configuration");
        EmitLiteralMethod(module, ResponsesWireNamespace, "MaxTokensLiteral", "max_tokens");
        builder.Save(path);
    }

    private static void EmitLiteralMethod(ModuleBuilder module, string ns, string name, string literal)
    {
        TypeBuilder type = module.DefineType(
            ns + "." + name,
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        MethodBuilder method = type.DefineMethod(
            "Value",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(void),
            Type.EmptyTypes);
        ILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Ldstr, literal);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ret);
        type.CreateType();
    }

    private static (List<LiteralViolation> Violations, int Methods, int Literals) ScanAssembly(string path)
    {
        using FileStream stream = File.OpenRead(path);
        using var peReader = new PEReader(stream);
        MetadataReader reader = peReader.GetMetadataReader();
        Dictionary<ushort, OpCode> opCodes = OpCodesByValue.Value;
        var violations = new List<LiteralViolation>();
        int methods = 0;
        int literals = 0;

        foreach (TypeDefinitionHandle typeHandle in reader.TypeDefinitions)
        {
            string ns = NamespaceOf(reader, typeHandle);
            TypeDefinition type = reader.GetTypeDefinition(typeHandle);
            foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
            {
                MethodDefinition method = reader.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                {
                    continue;
                }

                methods++;
                BlobReader il = peReader.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                while (il.RemainingBytes > 0)
                {
                    int first = il.ReadByte();
                    ushort value = first == 0xFE ? (ushort)(0xFE00 | il.ReadByte()) : (ushort)first;
                    if (!opCodes.TryGetValue(value, out OpCode opCode))
                    {
                        throw new InvalidOperationException($"unknown IL opcode 0x{value:X4} in {path}");
                    }

                    switch (opCode.OperandType)
                    {
                        case OperandType.InlineNone:
                            break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineI:
                        case OperandType.ShortInlineVar:
                            il.Offset += 1;
                            break;
                        case OperandType.InlineVar:
                            il.Offset += 2;
                            break;
                        case OperandType.InlineBrTarget:
                        case OperandType.InlineField:
                        case OperandType.InlineI:
                        case OperandType.InlineMethod:
                        case OperandType.InlineSig:
                        case OperandType.InlineTok:
                        case OperandType.InlineType:
                        case OperandType.ShortInlineR:
                            il.Offset += 4;
                            break;
                        case OperandType.InlineString:
                            {
                                int token = il.ReadInt32();
                                if (value == (ushort)OpCodes.Ldstr.Value)
                                {
                                    string literal = reader.GetUserString(MetadataTokens.UserStringHandle(token & 0x00FFFFFF));
                                    literals++;
                                    AddViolations(violations, ns, literal);
                                }

                                break;
                            }
                        case OperandType.InlineI8:
                        case OperandType.InlineR:
                            il.Offset += 8;
                            break;
                        case OperandType.InlineSwitch:
                            {
                                int count = il.ReadInt32();
                                if (count < 0 || (long)count * 4 > il.RemainingBytes)
                                {
                                    throw new InvalidOperationException($"invalid IL switch operand count {count} in {path}");
                                }

                                il.Offset += count * 4;
                                break;
                            }
                        default:
                            throw new InvalidOperationException($"unsupported IL operand type {opCode.OperandType} in {path}");
                    }
                }
            }
        }

        violations.Sort(static (left, right) =>
        {
            int rule = string.CompareOrdinal(left.Rule, right.Rule);
            if (rule != 0)
            {
                return rule;
            }

            int ns = string.CompareOrdinal(left.Namespace, right.Namespace);
            return ns != 0 ? ns : string.CompareOrdinal(left.Literal, right.Literal);
        });
        return (violations, methods, literals);
    }

    private static string NamespaceOf(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinitionHandle current = handle;
        while (true)
        {
            TypeDefinition type = reader.GetTypeDefinition(current);
            TypeDefinitionHandle declaring = type.GetDeclaringType();
            if (declaring.IsNil)
            {
                return reader.GetString(type.Namespace);
            }

            current = declaring;
        }
    }

    private static void AddViolations(List<LiteralViolation> violations, string ns, string literal)
    {
        if (!string.Equals(ns, ConfigurationNamespace, StringComparison.Ordinal)
            && (literal.StartsWith("gpt-5", StringComparison.Ordinal)
                || literal.StartsWith("gpt5", StringComparison.Ordinal)
                || literal.EndsWith("-codex", StringComparison.Ordinal)))
        {
            violations.Add(new LiteralViolation(Gpt5ModelIdRule, ns, literal));
        }

        if ((string.Equals(ns, ResponsesWireNamespace, StringComparison.Ordinal)
             || string.Equals(ns, ResponsesProtocolNamespace, StringComparison.Ordinal))
            && string.Equals(literal, "max_tokens", StringComparison.Ordinal))
        {
            violations.Add(new LiteralViolation(MaxTokensRule, ns, literal));
        }
    }

    private static Dictionary<ushort, OpCode> BuildOpCodeTable()
    {
        var table = new Dictionary<ushort, OpCode>();
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType == typeof(OpCode) && field.GetValue(null) is OpCode opCode)
            {
                table[unchecked((ushort)opCode.Value)] = opCode;
            }
        }

        return table;
    }

    private static string Describe(IEnumerable<LiteralViolation> violations) =>
        string.Join("; ", violations.Select(violation => $"{violation.Rule} {violation.Namespace} \"{violation.Literal}\""));

    private sealed record LiteralViolation(string Rule, string Namespace, string Literal);
}
