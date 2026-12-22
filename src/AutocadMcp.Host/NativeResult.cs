using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class NativeResult
{
    const int Longest = 4096;

    static byte[] Head => Encoding.UTF8.GetBytes($"{{\"schema\":\"{Names.Of("autocad_native_job_result.v1")}\",\"engine\":\"{Builder.Extractor}\",");

    public static void Settle(string file)
    {
        var made = file + ".settled";
        using (var from = File.OpenRead(file))
        {
            var start = new byte[Longest];
            from.Position = Operation(start.AsSpan(0, from.ReadAtLeast(start, Longest, false)));
            using var to = File.Create(made);
            to.Write(Head);
            from.CopyTo(to, 1 << 20);
        }
        File.Move(made, file, true);
    }

    public static void Write(string file, JsonObject step)
    {
        using var to = File.Create(file);
        to.Write(Head);
        to.Write(Encoding.UTF8.GetBytes(step.ToJsonString(Json.Tight)[1..]));
    }

    public static bool Finished(string file)
    {
        if (new FileInfo(file) is not { Exists: true, Length: > 0 }) return false;
        using var from = File.OpenRead(file);
        from.Seek(-1, SeekOrigin.End);
        return from.ReadByte() == '}';
    }

    static int Operation(ReadOnlySpan<byte> start)
    {
        var reader = new Utf8JsonReader(start, false, default);
        while (reader.Read())
            if (reader.TokenType is JsonTokenType.PropertyName && reader.CurrentDepth == 1 && reader.ValueTextEquals("operation"u8)) return (int)reader.TokenStartIndex;
        return 1;
    }
}
