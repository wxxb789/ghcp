using System.Text;

namespace Ghcp.CodecTests;

/// <summary>A temp config.json directory that also writes raw bytes (BOM, invalid UTF-8) and captures warnings.</summary>
public sealed class ConfigSandbox : IDisposable
{
    private readonly byte[]? _bytes;

    public ConfigSandbox(byte[]? bytes)
    {
        DirectoryPath = Path.Combine(Path.GetTempPath(), $"ghcp-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
        ConfigPath = Path.Combine(DirectoryPath, "config.json");
        _bytes = bytes;

        if (bytes is not null)
        {
            File.WriteAllBytes(ConfigPath, bytes);
        }
    }

    public string DirectoryPath { get; }

    public string ConfigPath { get; }

    public static ConfigSandbox Text(string? text, bool bom = false) =>
        new(text is null ? null : Encode(text, bom));

    public static ConfigSandbox Missing() => new(bytes: null);

    public static byte[] Encode(string text, bool bom = false)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        if (!bom)
        {
            return body;
        }

        byte[] withBom = new byte[body.Length + 3];
        withBom[0] = 0xEF;
        withBom[1] = 0xBB;
        withBom[2] = 0xBF;
        body.CopyTo(withBom, 3);
        return withBom;
    }

    public void Dispose()
    {
        if (Directory.Exists(DirectoryPath))
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
