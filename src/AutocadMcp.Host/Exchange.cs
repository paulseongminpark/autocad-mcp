using System.Buffers;
using System.Text.Json;

namespace AutocadMcp.Host;

public sealed class Exchange
{
    readonly HashSet<string> open = [];
    readonly TaskCompletionSource answered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool ended;

    public Stream Requests(Stream from) => new Tapped(from, Asked, End);

    public Stream Answers(Stream to) => new Tapped(to, Answered, () => Task.CompletedTask);

    void Asked(JsonElement message)
    {
        if (!message.TryGetProperty("method", out var method)) return;
        lock (open)
            if (message.TryGetProperty("id", out var id)) { if (CanBeAnswered(id)) open.Add(Key(id)); }
            else if (method.ValueEquals("notifications/cancelled") && message.TryGetProperty("params", out var given) && given.TryGetProperty("requestId", out var dropped)) open.Remove(Key(dropped));
    }

    void Answered(JsonElement message)
    {
        if (message.TryGetProperty("method", out _) || !message.TryGetProperty("id", out var id)) return;
        lock (open) if (open.Remove(Key(id)) && ended && open.Count == 0) answered.TrySetResult();
    }

    static bool CanBeAnswered(JsonElement id) => id.ValueKind is JsonValueKind.String || id.ValueKind is JsonValueKind.Number && id.TryGetInt64(out _);

    static string Key(JsonElement id) => id.ValueKind is JsonValueKind.String ? $"\"{id.GetString()}" : id.GetRawText();

    Task End()
    {
        lock (open)
        {
            ended = true;
            if (open.Count == 0) answered.TrySetResult();
        }
        return answered.Task;
    }

    sealed class Tapped(Stream inner, Action<JsonElement> heard, Func<Task> end) : Stream
    {
        readonly ArrayBufferWriter<byte> line = new();

        public override bool CanRead => inner.CanRead;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken stop = default)
        {
            var read = await inner.ReadAsync(buffer, stop).AsTask().WaitAsync(stop);
            Hear(buffer.Span[..read]);
            if (read == 0) await end().WaitAsync(stop);
            return read;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken stop = default)
        {
            await inner.WriteAsync(buffer, stop);
            await inner.FlushAsync(stop);
            Hear(buffer.Span);
        }

        void Hear(ReadOnlySpan<byte> bytes)
        {
            for (int at; (at = bytes.IndexOf((byte)'\n')) >= 0; bytes = bytes[(at + 1)..])
            {
                line.Write(bytes[..at]);
                Tell(line.WrittenMemory);
                line.ResetWrittenCount();
            }
            line.Write(bytes);
        }

        void Tell(ReadOnlyMemory<byte> text)
        {
            try
            {
                using var message = JsonDocument.Parse(text);
                if (message.RootElement.ValueKind is JsonValueKind.Object) heard(message.RootElement);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken stop) => ReadAsync(buffer.AsMemory(offset, count), stop).AsTask();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken stop) => WriteAsync(buffer.AsMemory(offset, count), stop).AsTask();
        public override Task FlushAsync(CancellationToken stop) => inner.FlushAsync(stop);
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
