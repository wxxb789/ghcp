namespace Ghcp.Kernel.UpstreamCredentials;

/// <summary>
/// The editor version outbound upstream headers carry. A fixed value is accepted directly; the host
/// passes a delegate instead so the startup probe can publish its result after the consumers
/// (token exchange, dispatcher, routed context) are constructed, and every request reads the latest
/// value.
/// </summary>
public readonly struct EditorVersionSource
{
    private readonly Func<string> _accessor;

    public EditorVersionSource(string version)
    {
        ArgumentException.ThrowIfNullOrEmpty(version);
        _accessor = () => version;
    }

    private EditorVersionSource(Func<string> accessor)
    {
        _accessor = accessor;
    }

    /// <summary>A source that is read on every request, so a later publish is visible at once.</summary>
    public static EditorVersionSource Lazy(Func<string> accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        return new EditorVersionSource(accessor);
    }

    public string Value => _accessor();

    public static implicit operator EditorVersionSource(string version) => new(version);
}
