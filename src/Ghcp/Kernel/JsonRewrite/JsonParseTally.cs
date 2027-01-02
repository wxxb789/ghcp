namespace Ghcp.Kernel.JsonRewrite;

/// <summary>What <see cref="JsonParseObserver"/> counted in one observed flow.</summary>
internal sealed class JsonParseTally
{
    private int _fullDocuments;
    private int _subDocuments;
    private int _nodes;
    private int _irDecodes;

    public int FullDocuments => Volatile.Read(ref _fullDocuments);

    public int SubDocuments => Volatile.Read(ref _subDocuments);

    public int Nodes => Volatile.Read(ref _nodes);

    public int IrDecodes => Volatile.Read(ref _irDecodes);

    public void AddFullDocument() => Interlocked.Increment(ref _fullDocuments);

    public void AddSubDocument() => Interlocked.Increment(ref _subDocuments);

    public void AddNode() => Interlocked.Increment(ref _nodes);

    public void AddIrDecode() => Interlocked.Increment(ref _irDecodes);
}
