using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class NativeResult
{
    static byte[] Head => Encoding.UTF8.GetBytes($"{{\"schema\":\"{Names.Of("autocad_native_job_result.v1")}\",\"engine\":\"{Builder.Extractor}\",");

    public static void Write(string file, JsonObject step)
    {
        using var to = File.Create(file);
        to.Write(Head);
        to.Write(Encoding.UTF8.GetBytes(step.ToJsonString(Json.Tight)[1..]));
    }

    public static bool MayReplace(string file)
    {
        if (!File.Exists(file)) return true;
        using var from = File.OpenRead(file);
        return from.ReadByte() is -1 or '{';
    }

    public static bool Finished(string file)
    {
        if (new FileInfo(file) is not { Exists: true, Length: > 0 }) return false;
        using var from = File.OpenRead(file);
        from.Seek(-1, SeekOrigin.End);
        return from.ReadByte() == '}';
    }
}
