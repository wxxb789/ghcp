namespace Ghcp.CodecTests;

public static class FixturePaths
{
    public static string Configuration(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "GhcpConfiguration", name);

    public static string ModelsList(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "ModelsList", name);
}
