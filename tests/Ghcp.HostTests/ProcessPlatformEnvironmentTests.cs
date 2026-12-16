using System.Reflection;
using Ghcp.Platform;

namespace Ghcp.HostTests;

public sealed class ProcessPlatformEnvironmentTests
{
    [Test]
    public async Task InstanceUsesNamedConsoleRedirectProbes()
    {
        Type type = typeof(ProcessPlatformEnvironment);
        FieldInfo inputField = type.GetField("_isInputRedirected", BindingFlags.Instance | BindingFlags.NonPublic)!;
        FieldInfo errorField = type.GetField("_isErrorRedirected", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo expectedInput = type.GetMethod("ProbeInputRedirected", BindingFlags.Static | BindingFlags.NonPublic)!;
        MethodInfo expectedError = type.GetMethod("ProbeErrorRedirected", BindingFlags.Static | BindingFlags.NonPublic)!;

        var inputProbe = (Func<bool>)inputField.GetValue(ProcessPlatformEnvironment.Instance)!;
        var errorProbe = (Func<bool>)errorField.GetValue(ProcessPlatformEnvironment.Instance)!;

        await Assert.That(inputProbe.Method).IsEqualTo(expectedInput);
        await Assert.That(errorProbe.Method).IsEqualTo(expectedError);
        await Assert.That(inputProbe.Method.Name).IsEqualTo("ProbeInputRedirected");
        await Assert.That(errorProbe.Method.Name).IsEqualTo("ProbeErrorRedirected");
    }

    [Test]
    public async Task NamedProbesReadTheirOwnConsoleRedirectProperty()
    {
        Type type = typeof(ProcessPlatformEnvironment);
        MethodInfo inputProbe = type.GetMethod("ProbeInputRedirected", BindingFlags.Static | BindingFlags.NonPublic)!;
        MethodInfo errorProbe = type.GetMethod("ProbeErrorRedirected", BindingFlags.Static | BindingFlags.NonPublic)!;

        List<MethodBase> inputCalls = CalledMethods(inputProbe);
        await Assert.That(inputCalls.Count).IsEqualTo(1);
        await Assert.That(inputCalls[0].DeclaringType).IsEqualTo(typeof(Console));
        await Assert.That(inputCalls[0].Name).IsEqualTo(
            typeof(Console).GetProperty(nameof(Console.IsInputRedirected))!.GetMethod!.Name);

        List<MethodBase> errorCalls = CalledMethods(errorProbe);
        await Assert.That(errorCalls.Count).IsEqualTo(1);
        await Assert.That(errorCalls[0].DeclaringType).IsEqualTo(typeof(Console));
        await Assert.That(errorCalls[0].Name).IsEqualTo(
            typeof(Console).GetProperty(nameof(Console.IsErrorRedirected))!.GetMethod!.Name);
    }

    private static List<MethodBase> CalledMethods(MethodInfo method)
    {
        byte[]? il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return [];
        }

        var called = new List<MethodBase>();
        for (int index = 0; index < il.Length;)
        {
            byte opcode = il[index];
            if (opcode is 0x28 or 0x6F)
            {
                int token = BitConverter.ToInt32(il, index + 1);
                MethodBase? resolved = method.Module.ResolveMethod(token);
                if (resolved is not null)
                {
                    called.Add(resolved);
                }

                index += 5;
            }
            else if (opcode is 0x00 or 0x2A)
            {
                index++;
            }
            else
            {
                throw new InvalidOperationException($"unexpected IL opcode 0x{opcode:X2} in {method.Name}");
            }
        }

        return called;
    }
}
