namespace Ghcp.Harness

/// Minimal JSON tree used by the corpus capture redactor and the corpus guard. Parsing and writing go
/// through System.Text.Json; the tree only carries what the redaction rules and the structural check need.
module CorpusJson =

    open System
    open System.Buffers
    open System.Globalization
    open System.Text
    open System.Text.Json

    /// A leaf the parser read: the typed text every rule consumes, plus the exact source text the encoder writes
    /// back, so a redacted body keeps its bytes.
    type Leaf =
        { Text: ParsedText
          Raw: string }

    type Node =
        | Object of properties: (Leaf * Node) list
        | Array of items: Node list
        | String of value: Leaf
        | Number of raw: string
        | Bool of value: bool
        | Null

    let rec parseElement (element: JsonElement) : Node =
        match element.ValueKind with
        | JsonValueKind.Object ->
            // A `for` loop over the parser's own enumeration binds each property to the declared element, so the
            // leaf bridge wraps the property name the parser read instead of a name a lambda handed it.
            Object(
                [ for property in element.EnumerateObject() do
                      yield { Text = ParsedText.ofJsonLeaf property.Name; Raw = property.Name }, parseElement property.Value ]
            )
        | JsonValueKind.Array -> Array(element.EnumerateArray() |> Seq.map parseElement |> List.ofSeq)
        | JsonValueKind.String ->
            let value = element.GetString() |> Option.ofObj |> Option.defaultValue ""
            String { Text = ParsedText.ofJsonLeaf value; Raw = value }
        | JsonValueKind.Number -> Number(element.GetRawText())
        | JsonValueKind.True -> Bool true
        | JsonValueKind.False -> Bool false
        | _ -> Null

    let parse (bytes: byte[]) : Node =
        use document = JsonDocument.Parse(ReadOnlyMemory<byte> bytes)
        parseElement document.RootElement

    let writerOptions =
        JsonWriterOptions(Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)

    let rec write (writer: Utf8JsonWriter) (node: Node) =
        match node with
        | Object properties ->
            writer.WriteStartObject()
            for name, value in properties do
                writer.WritePropertyName name.Raw
                write writer value
            writer.WriteEndObject()
        | Array items ->
            writer.WriteStartArray()
            for item in items do
                write writer item
            writer.WriteEndArray()
        | String value -> writer.WriteStringValue value.Raw
        | Number raw -> writer.WriteRawValue(raw, skipInputValidation = false)
        | Bool value -> writer.WriteBooleanValue value
        | Null -> writer.WriteNullValue()

    let encode (node: Node) : byte[] =
        let buffer = ArrayBufferWriter<byte>()
        use writer = new Utf8JsonWriter(buffer, writerOptions)
        write writer node
        writer.Flush()
        buffer.WrittenSpan.ToArray()

    /// Pointer segments joined as `/a/0/b`; the root is the empty string.
    let pointer (segments: string list) : string =
        match segments with
        | [] -> ""
        | _ -> "/" + String.Join("/", segments)

    /// RFC 6901 escaping of one pointer segment: the tilde first, so the `~0` it introduces is not escaped again.
    let escapeSegment (segment: Leaf) : string =
        ParsedText.replacedNeedles (segment.Text, [ "~", "~0"; "/", "~1" ])

    /// Every string leaf reachable from the node, with its pointer segments.
    let rec strings (prefix: string list) (node: Node) : (string list * Leaf) list =
        match node with
        | Object properties ->
            properties |> List.collect (fun (name, value) -> strings (prefix @ [ escapeSegment name ]) value)
        | Array items -> items |> List.mapi (fun index item -> strings (prefix @ [ string index ]) item) |> List.concat
        | String value -> [ (prefix, value) ]
        | _ -> []

    /// True when every property name in the same order, every array length and every value kind match.
    let rec structurallyEqual (left: Node) (right: Node) : bool =
        match left, right with
        | Object leftProperties, Object rightProperties ->
            List.length leftProperties = List.length rightProperties
            && List.forall2 (fun (leftName, leftValue) (rightName, rightValue) ->
                String.Equals(leftName.Raw, rightName.Raw, StringComparison.Ordinal)
                && structurallyEqual leftValue rightValue)
                leftProperties
                rightProperties
        | Array leftItems, Array rightItems ->
            List.length leftItems = List.length rightItems
            && List.forall2 structurallyEqual leftItems rightItems
        | String _, String _
        | Number _, Number _
        | Bool _, Bool _
        | Null, Null -> true
        | _ -> false

    /// Decoded value of a string leaf, if the node at the pointer is a string.
    let rec tryStringAt (segments: string list) (node: Node) : Leaf option =
        match segments, node with
        | [], String value -> Some value
        | name :: rest, Object properties ->
            properties
            |> List.tryFind (fun (candidate, _) -> String.Equals(candidate.Raw, name, StringComparison.Ordinal))
            |> Option.bind (fun (_, value) -> tryStringAt rest value)
        | index :: rest, Array items ->
            match Int32.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture) with
            | true, position when position >= 0 && position < List.length items ->
                tryStringAt rest items.[position]
            | _ -> None
        | _ -> None

    let rec tryNumberSegments (segments: string list) (node: Node) : int option =
        match segments, node with
        | [], Number raw ->
            match Int64.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture) with
            | true, value -> Some(int value)
            | _ -> None
        | name :: rest, Object properties ->
            properties
            |> List.tryFind (fun (candidate, _) -> String.Equals(candidate.Raw, name, StringComparison.Ordinal))
            |> Option.bind (fun (_, value) -> tryNumberSegments rest value)
        | index :: rest, Array items ->
            match Int32.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture) with
            | true, position when position >= 0 && position < List.length items ->
                tryNumberSegments rest items.[position]
            | _ -> None
        | _ -> None

    let tryNumberAt (segments: string list) (node: Node) : int option = tryNumberSegments segments node

    /// UTF-8 byte length of a string.
    let byteLength (value: string) : int = Encoding.UTF8.GetByteCount value

    let filler (byteLength: int) : string =
        if byteLength <= 0 then
            ""
        else
            // The unit is ASCII, so a character count is a byte count.
            let unit = "ghcp-filler "
            let builder = StringBuilder(byteLength)

            while builder.Length < byteLength do
                builder.Append unit |> ignore

            builder.Length <- byteLength
            builder.ToString()

    let isFiller (value: string) : bool =
        // A leaf shorter than one unit is a truncated unit, so a prefix of the unit counts as filler too.
        value.Length > 0 && String.Equals(value, filler value.Length, StringComparison.Ordinal)

    let sha256 (bytes: byte[]) : string = Convert.ToHexStringLower(Security.Cryptography.SHA256.HashData bytes)

    let sha256OfString (value: string) : string = sha256 (Encoding.UTF8.GetBytes value)
