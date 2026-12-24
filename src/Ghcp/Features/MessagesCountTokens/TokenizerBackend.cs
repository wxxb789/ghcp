using System.IO.Compression;
using System.Reflection;
using Microsoft.ML.Tokenizers;

namespace Ghcp.Features.MessagesCountTokens;

/// <summary>
/// One lazily loaded tiktoken encoder. Construction touches no rank data; the first
/// <see cref="Count(string)"/> loads it, so "loads nothing until the first count" is a property of the
/// instance rather than of the process. The rank files are the ones Microsoft.ML.Tokenizers.Data ships,
/// opened without their registered special tokens: a tokenizer that registered them would return one id
/// for text holding a `&lt;|endoftext|&gt;`-style marker, where gpt-tokenizer's oracle tokenizes it as
/// ordinary text (contract section C).
/// </summary>
public sealed class TokenizerBackend
{
    private readonly TokenizerEncoding _encoding;
    private readonly Lock _sync = new();
    private TiktokenTokenizer? _tokenizer;
    private int _loadCount;

    public TokenizerBackend(TokenizerEncoding encoding)
    {
        _encoding = encoding;
        Name = encoding == TokenizerEncoding.Cl100kBase ? "cl100k_base" : "o200k_base";
    }

    /// <summary>The catalog name of this encoder (`o200k_base` or `cl100k_base`).</summary>
    public string Name { get; }

    /// <summary>How many times the rank data was loaded; 0 until the first <see cref="Count(string)"/>.</summary>
    public int LoadCount => Volatile.Read(ref _loadCount);

    /// <summary>The loaded encoder, or null while nothing has been counted yet.</summary>
    public TiktokenTokenizer? Backend => Volatile.Read(ref _tokenizer);

    /// <summary>ghc-proxy `encoder.encode(text).length`.</summary>
    public int Count(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return 0;
        }

        return Load().EncodeToIds(text).Count;
    }

    private TiktokenTokenizer Load()
    {
        TiktokenTokenizer? loaded = Volatile.Read(ref _tokenizer);
        if (loaded is not null)
        {
            return loaded;
        }

        lock (_sync)
        {
            loaded = _tokenizer;
            if (loaded is null)
            {
                loaded = Create();
                Volatile.Write(ref _tokenizer, loaded);
                Interlocked.Increment(ref _loadCount);
            }

            return loaded;
        }
    }

    private TiktokenTokenizer Create()
    {
        string assemblyName = _encoding == TokenizerEncoding.Cl100kBase
            ? "Microsoft.ML.Tokenizers.Data.Cl100kBase"
            : "Microsoft.ML.Tokenizers.Data.O200kBase";
        string resourceName = Name + ".tiktoken.deflate";
        Stream? ranks = TryOpenRanks(assemblyName, resourceName);
        if (ranks is null)
        {
            // The data package's types are internal, so a trimmed NativeAOT image drops the assembly until
            // the package's own factory resolves it. That factory registers the encoding's special tokens,
            // which is why it is used once for rooting and the encoder below is built from the rank data.
            _ = TiktokenTokenizer.CreateForEncoding(Name);
            ranks = TryOpenRanks(assemblyName, resourceName)
                ?? throw new InvalidOperationException($"the {Name} rank data is not available.");
        }

        using (ranks)
        {
            using var deflate = new DeflateStream(ranks, CompressionMode.Decompress);
            return TiktokenTokenizer.Create(
                deflate,
                new TiktokenPreTokenizer(_encoding),
                normalizer: null,
                specialTokens: null,
                cacheSize: 8192);
        }
    }

    private static Stream? TryOpenRanks(string assemblyName, string resourceName)
    {
        try
        {
            Assembly? assembly = Assembly.Load(assemblyName);
            return assembly.GetManifestResourceStream(resourceName);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (FileLoadException)
        {
            return null;
        }
    }

}
