namespace Ghcp.Platform.Windows;

internal static class MsalRuntimePins
{
    internal const string Version = "0.20.7";
    internal const string PackageSha256 = "f3a24b5fda3da5e17669370863e665bad0eb24e0c4d2e8a46a894c75406d4269";
    internal const string PackageId = "Microsoft.Identity.Client.NativeInterop";
    internal const string PackageIdLower = "microsoft.identity.client.nativeinterop";
    internal const string PrimaryFeed =
        "https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/0.20.7/microsoft.identity.client.nativeinterop.0.20.7.nupkg";
    internal const string FallbackFeed = "https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/0.20.7";

    internal static readonly Entry X64 = new(
        "win-x64", "runtimes/win-x64/native/msalruntime.dll", 3233568,
        "8e915c71452c0676b84178ca55b64c875e21dba1fdca425b42e8131fd1ca2ed3",
        "91e3900e3f02b8ef92d98823d3eff7bc5911cac50fbcc2e9777f60778fc272cb",
        "20fbeebae4fa6f94caafd3009ff38bb2030db879f351d0743ec793658b547437");

    internal static readonly Entry Arm64 = new(
        "win-arm64", "runtimes/win-arm64/native/msalruntime_arm64.dll", 3442984,
        "74a06ead92211a70b6622e54935f34e99f69e01209013b6a35cdf492709a05c5",
        "bc3b710d9af94153b6c24ad10d54652adccd9506d7460501ff12c637cbcf5402",
        "3d09aafed8b81992c45c40b5e1c577200db2048fe931c34654ee252a1566fbba");

    internal static Entry ForCurrentProcess =>
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
            System.Runtime.InteropServices.Architecture.Arm64
            ? Arm64
            : X64;

    internal sealed record Entry(
        string Rid, string ZipPath, int Length, string FileSha256, string Prefix4KSha256, string UnsignedImageSha256);
}
