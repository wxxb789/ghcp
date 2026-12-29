namespace Ghcp.Harness

/// The release commands' literal text operations, kept to LINQ sequence comparisons and `String.Equals`
/// so no banned `String` member or span adapter reaches the harness parser rule.
module ReleaseText =

    open System
    open System.Linq

    let contains (text: string) (needle: string) : bool =
        if needle.Length = 0 then true
        elif needle.Length > text.Length then false
        else
            let mutable index = 0
            let mutable found = false
            while not found && index + needle.Length <= text.Length do
                found <- Enumerable.SequenceEqual(Enumerable.Take(Enumerable.Skip(text, index), needle.Length), needle)
                index <- index + 1
            found

    let startsWith (text: string) (prefix: string) : bool =
        prefix.Length = 0
        || (prefix.Length <= text.Length && Enumerable.SequenceEqual(Enumerable.Take(text, prefix.Length), prefix))

    let endsWith (text: string) (suffix: string) : bool =
        suffix.Length = 0
        || (suffix.Length <= text.Length
            && Enumerable.SequenceEqual(Enumerable.Skip(text, text.Length - suffix.Length), suffix))

    /// `<rid>`/`<tag>` safety: ASCII letters, digits and `. _ -`, no `..`, non-empty. `EscapeDataString`
    /// leaves exactly the RFC 3986 unreserved set (`A-Z a-z 0-9 - . _ ~`) unchanged, and `~` is rejected
    /// explicitly.
    let isSafeToken (value: string) : bool =
        value.Length > 0
        && String.Equals(Uri.EscapeDataString value, value, StringComparison.Ordinal)
        && not (Enumerable.Contains(value, '~'))
        && not (contains value "..")
