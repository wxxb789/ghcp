using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

public sealed class WinRtAbiTests
{
    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ConstantsAgreeWithWinMetadata(CancellationToken ct)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string metadata = Path.Combine(windows, "System32", "WinMetadata");
        using var security = new PEReader(File.OpenRead(Path.Combine(metadata, "Windows.Security.winmd")));
        using var foundation = new PEReader(File.OpenRead(Path.Combine(metadata, "Windows.Foundation.winmd")));
        MetadataReader sec = security.GetMetadataReader();
        MetadataReader fnd = foundation.GetMetadataReader();
        ct.ThrowIfCancellationRequested();

        await Assert.That(InterfaceId(sec, Find(sec, "IWebAuthenticationCoreManagerStatics"))).IsEqualTo(WinRtIds.Statics);
        await Assert.That(InterfaceId(sec, Find(sec, "IWebAuthenticationCoreManagerStatics4"))).IsEqualTo(WinRtIds.Statics4);
        await Assert.That(InterfaceId(sec, Find(sec, "IWebTokenRequestFactory"))).IsEqualTo(WinRtIds.RequestFactory);
        await Assert.That(InterfaceId(fnd, Find(fnd, "IAsyncInfo"))).IsEqualTo(WinRtIds.AsyncInfo);
        await Assert.That(InterfaceId(sec, Find(sec, "IWebAccount2"))).IsEqualTo(WinRtIds.WebAccount2);

        await Slot(sec, "IWebAuthenticationCoreManagerStatics", "FindAccountProviderAsync", 2, WinRtIds.FindProvider);
        await Slot(sec, "IWebAuthenticationCoreManagerStatics", "GetTokenSilentlyAsync", 2, WinRtIds.SilentWithAccount);
        await Slot(sec, "IWebAuthenticationCoreManagerStatics4", "FindAllAccountsAsync", 2, WinRtIds.FindAccounts);
        await Slot(sec, "IWebTokenRequestFactory", "Create", 3, WinRtIds.CreateRequest);
        await Slot(sec, "IWebTokenRequest", "get_Properties", 0, WinRtIds.RequestProperties);
        await Slot(sec, "IWebAccount2", "get_Properties", 0, WinRtIds.AccountProperties);
        await Slot(sec, "IFindAllAccountsResult", "get_Accounts", 0, WinRtIds.Accounts);
        await Slot(sec, "IFindAllAccountsResult", "get_Status", 0, WinRtIds.AccountsStatus);
        await Slot(sec, "IFindAllAccountsResult", "get_ProviderError", 0, WinRtIds.AccountsError);
        await Slot(sec, "IWebTokenRequestResult", "get_ResponseData", 0, WinRtIds.TokenResponses);
        await Slot(sec, "IWebTokenRequestResult", "get_ResponseStatus", 0, WinRtIds.TokenStatus);
        await Slot(sec, "IWebTokenRequestResult", "get_ResponseError", 0, WinRtIds.TokenError);
        await Slot(sec, "IWebTokenResponse", "get_Token", 0, WinRtIds.TokenValue);
        await Slot(sec, "IWebTokenResponse", "get_Properties", 0, WinRtIds.TokenProperties);
        await Slot(sec, "IWebProviderError", "get_ErrorCode", 0, WinRtIds.ProviderErrorCode);
        await Slot(fnd, "IVectorView`1", "GetAt", 1, WinRtIds.VectorGetAt);
        await Slot(fnd, "IVectorView`1", "get_Size", 0, WinRtIds.VectorSize);
        await Slot(fnd, "IMap`2", "Lookup", 1, WinRtIds.MapLookup);
        await Slot(fnd, "IMapView`2", "Lookup", 1, WinRtIds.MapLookup);
        await Slot(fnd, "IMap`2", "Insert", 2, WinRtIds.MapInsert);
        await Slot(fnd, "IAsyncOperation`1", "put_Completed", 1, WinRtIds.PutCompleted);
        await Slot(fnd, "IAsyncOperation`1", "GetResults", 0, WinRtIds.GetResults);
        await Slot(fnd, "IAsyncInfo", "get_ErrorCode", 0, WinRtIds.AsyncError);
        await Slot(fnd, "IAsyncInfo", "Cancel", 0, WinRtIds.AsyncCancel);
        await Slot(fnd, "IAsyncInfo", "Close", 0, WinRtIds.AsyncClose);

        Guid handler = InterfaceId(fnd, Find(fnd, "AsyncOperationCompletedHandler`1"));
        Guid operation = InterfaceId(fnd, Find(fnd, "IAsyncOperation`1"));
        await Assert.That(Parameterized(handler, RuntimeClass(sec, "WebAccountProvider"))).IsEqualTo(WinRtIds.ProviderCompleted);
        await Assert.That(Parameterized(handler, RuntimeClass(sec, "FindAllAccountsResult"))).IsEqualTo(WinRtIds.AccountsCompleted);
        string token = RuntimeClass(sec, "WebTokenRequestResult");
        await Assert.That(Parameterized(handler, token)).IsEqualTo(WinRtIds.TokenCompleted);
        await Assert.That(Parameterized(operation, token)).IsEqualTo(WinRtIds.TokenOperation);

    }

    [Test, Timeout(10_000)]
    public async Task InteractiveAbiAgreesWithSdkHeader(CancellationToken ct)
    {
        const string name = "WebAuthenticationCoreManagerInterop.h";
        string excerpt = Path.Combine(AppContext.BaseDirectory, "Fixtures", "M365BrokerCredential", name);
        string sdk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Windows Kits", "10", "Include", "10.0.26100.0", "um", name);
        var expected = (WinRtIds.Interop, WinRtIds.RequestForWindow, WinRtIds.RequestWithAccountForWindow);
        await Assert.That(ReadInterop(await File.ReadAllTextAsync(excerpt, ct))).IsEqualTo(expected);
        if (Path.IsPathRooted(sdk) && File.Exists(sdk))
        {
            await Assert.That(ReadInterop(await File.ReadAllTextAsync(sdk, ct))).IsEqualTo(expected);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030", Justification = "temporary until 0002f: WinRT interop header parse moves to ast-grep")]
    private static (Guid Iid, int WithoutAccount, int WithAccount) ReadInterop(string header)
    {
        string iid = Regex.Match(header,
            """MIDL_INTERFACE\("([\da-fA-F-]+)"\)\s+IWebAuthenticationCoreManagerInterop\s*:\s*public IInspectable""").Groups[1].Value;
        string table = Regex.Match(header,
            @"typedef struct IWebAuthenticationCoreManagerInteropVtbl\s*\{([^}]*)\}").Groups[1].Value;
        string[] methods = Regex.Matches(table, @"DECLSPEC_XFGVIRT\(\w+,\s*(\w+)\)")
            .Select(match => match.Groups[1].Value).ToArray();
        return (Guid.Parse(iid), Array.IndexOf(methods, "RequestTokenForWindowAsync"),
            Array.IndexOf(methods, "RequestTokenWithWebAccountForWindowAsync"));
    }

    private static TypeDefinition Find(MetadataReader reader, string name) => reader.TypeDefinitions
        .Select(reader.GetTypeDefinition).Single(type => reader.StringComparer.Equals(type.Name, name));

    private static string AttributeName(MetadataReader reader, CustomAttributeHandle handle)
    {
        CustomAttribute attribute = reader.GetCustomAttribute(handle);
        MemberReference constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
        TypeReference type = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
        return reader.GetString(type.Name);
    }

    private static Guid InterfaceId(MetadataReader reader, TypeDefinition type)
    {
        CustomAttributeHandle handle = type.GetCustomAttributes().Single(handle => AttributeName(reader, handle) == "GuidAttribute");
        BlobReader blob = reader.GetBlobReader(reader.GetCustomAttribute(handle).Value);
        _ = blob.ReadUInt16();
        return new Guid(blob.ReadBytes(16));
    }

    private static string RuntimeClass(MetadataReader reader, string name)
    {
        TypeDefinition type = Find(reader, name);
        InterfaceImplementation implementationDefault = type.GetInterfaceImplementations().Select(reader.GetInterfaceImplementation)
            .Single(implementation => implementation.GetCustomAttributes().Any(handle => AttributeName(reader, handle) == "DefaultAttribute"));
        EntityHandle interfaceHandle = implementationDefault.Interface;
        TypeDefinition contract = interfaceHandle.Kind == HandleKind.TypeDefinition
            ? reader.GetTypeDefinition((TypeDefinitionHandle)interfaceHandle)
            : Find(reader, reader.GetString(reader.GetTypeReference((TypeReferenceHandle)interfaceHandle).Name));
        Guid iid = InterfaceId(reader, contract);
        return $"rc({reader.GetString(type.Namespace)}.{name};{iid:B})";
    }

    private static async Task Slot(MetadataReader reader, string type, string name, int parameterCount, int actual)
    {
        MethodDefinition[] methods = Find(reader, type).GetMethods().Select(reader.GetMethodDefinition).ToArray();
        int ordinal = Array.FindIndex(methods, method =>
        {
            BlobReader signature = reader.GetBlobReader(method.Signature);
            _ = signature.ReadSignatureHeader();
            return reader.StringComparer.Equals(method.Name, name) && signature.ReadCompressedInteger() == parameterCount;
        });
        await Assert.That(ordinal >= 0 && ordinal + 6 == actual).IsTrue();
    }

    private static Guid Parameterized(Guid openInterface, string argument)
    {
        byte[] ns = new Guid("11f47ad5-7b73-42c0-abae-878b1e16adee").ToByteArray(bigEndian: true);
        byte[] signature = Encoding.UTF8.GetBytes($"pinterface({openInterface:B};{argument})");
        // The WinRT type signature algorithm specifies UUID v5 (not a security hash).
#pragma warning disable CA5350
        byte[] hash = SHA1.HashData([.. ns, .. signature]);
#pragma warning restore CA5350
        hash[6] = (byte)((hash[6] & 0x0f) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    [Test, Timeout(10_000)]
    public async Task NativeHandlerSupportsAgileQueryInvokeAndDropsItsLastReference(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int status = 0;
        Guid completionIid = WinRtIds.TokenCompleted;
        nint instance = WinRtCompletionHandler.Create(completionIid, value => status = value);
        (int query, int release, int invoke, int last, bool same) = ExerciseHandler(instance);
        await Assert.That(query).IsEqualTo(0);
        await Assert.That(same).IsTrue();
        await Assert.That(release).IsEqualTo(1);
        await Assert.That(invoke).IsEqualTo(0);
        await Assert.That(status).IsEqualTo(3);
        await Assert.That(last).IsEqualTo(0);
    }

    private static unsafe (int Query, int Release, int Invoke, int Last, bool Same) ExerciseHandler(nint instance)
    {
        nint* vtable = *(nint**)instance;
        Guid agile = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
        nint same = 0;
        int query = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtable[0])(instance, &agile, &same);
        var release = (delegate* unmanaged[Stdcall]<nint, int>)vtable[2];
        int retained = query == 0 ? release(same) : -1;
        int invoke = ((delegate* unmanaged[Stdcall]<nint, nint, int, int>)vtable[3])(instance, 0, 3);
        return (query, retained, invoke, release(instance), same == instance);
    }
}
