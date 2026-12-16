using System;

namespace Ghcp.ScannerCases.Constraints;

public class Repository<T> where T : class
{
    public TValue Convert<TValue>(object value, TValue fallback)
        where TValue : struct
    {
        Type type = typeof(Repository<>);
        object other = default(T);
        _ = other;
        _ = type;

        return value is TValue typed ? typed : fallback;
    }

    public TItem Make<TItem>() where TItem : class, new()
    {
        return new TItem();
    }
}
