using System.Text.Json;

namespace AutocadMcp.Engine.Ops;

public sealed class Spool
{
    readonly FileStream file = new(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    public Spool() => Writer = new(file, new() { Encoder = Wire.Options.Encoder, SkipValidation = true });

    public Utf8JsonWriter Writer { get; }

    public void Replay(Utf8JsonWriter w)
    {
        using var source = file;
        Writer.Dispose();
        source.Position = 0;
        var bytes = new byte[1 << 20];
        for (var held = 0; ;)
        {
            var read = source.Read(bytes, held, bytes.Length - held);
            held += read;
            var cut = read == 0 ? held : bytes.AsSpan(0, held).LastIndexOf((byte)',');
            if (cut > 0)
            {
                w.WriteRawValue(bytes.AsSpan(0, cut), skipInputValidation: true);
                w.Flush();
                if (read == 0) return;
                held -= cut + 1;
                bytes.AsSpan(cut + 1, held).CopyTo(bytes);
            }
            else if (held == bytes.Length) Array.Resize(ref bytes, held * 2);
        }
    }
}
