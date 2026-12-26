using System.Text.Json;

namespace WindAOT.Managed;

// Stream-based Utf8JsonWriter for JsonNode.WriteTo.
internal sealed class TreeWriter : JsonText, IDisposable
{
    private readonly Stream output;
    private readonly JsonWriterOptions options;
    private readonly int depthLimit;
    private bool written;
    private bool disposed;

    public TreeWriter(Stream stream, JsonWriterOptions options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite) throw new ArgumentException("Stream is not writable.");
        if (options.Encoder != null) throw new NotSupportedException("Custom JSON encoders are unavailable.");
        output = stream;
        this.options = options;
        depthLimit = options.MaxDepth == 0 ? 1000 : options.MaxDepth;
    }

    private void Indent(int level)
    {
        if (!options.Indented) return;
        Ascii(options.NewLine);
        int count = level * options.IndentSize;
        for (int i = 0; i < count; i++) Put(options.IndentCharacter);
    }
    private void Emit(JsonTree node, int level)
    {
        switch (node.Kind)
        {
            case JsonValueKind.String: Quoted(node.Text!); return;
            case JsonValueKind.True: Ascii("true"); return;
            case JsonValueKind.False: Ascii("false"); return;
            case JsonValueKind.Null: Ascii("null"); return;
            case JsonValueKind.Number: Ascii(node.Text!); return;
        }
        if (level >= depthLimit) throw new InvalidOperationException("JSON nesting is too deep.");
        bool map = node.Kind == JsonValueKind.Object;
        Put(map ? '{' : '[');
        for (int i = 0; i < node.Count; i++)
        {
            if (i != 0) Put(',');
            Indent(level + 1);
            var child = node.At(i);
            if (map)
            {
                Quoted(child.Name!);
                Put(':');
                if (options.Indented) Put(' ');
            }
            Emit(child, level + 1);
        }
        if (node.Count > 0) Indent(level);
        Put(map ? '}' : ']');
    }
    internal void WriteNode(JsonTree node)
    {
        if (disposed) throw new ObjectDisposedException(nameof(TreeWriter));
        if (written && !options.SkipValidation) throw new InvalidOperationException("Multiple JSON root values.");
        Emit(node, 0);
        written = true;
    }
    public void Flush()
    {
        if (disposed) throw new ObjectDisposedException(nameof(TreeWriter));
        if (buffer.Length != 0)
        {
            output.Write(buffer.GetBuffer(), 0, checked((int)buffer.Length));
            buffer.SetLength(0);
        }
        output.Flush();
    }
    public void Dispose()
    {
        if (disposed) return;
        Flush();
        disposed = true;
        buffer.Dispose();
    }
}
