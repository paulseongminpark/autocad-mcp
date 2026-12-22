using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

static class StoreData
{
    public static readonly Services Services = new(Home.Find(), new NoEngine());

    public static string PathOf(string name)
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var found = Path.Combine(at.FullName, "tests", "AutocadMcp.Tests", "data", "store", name);
            if (File.Exists(found) || Directory.Exists(found)) return found;
        }
        throw new FileNotFoundException($"no test data {name}");
    }

    public static JsonObject Read(string name) => (JsonObject)JsonNode.Parse(File.ReadAllText(PathOf(name)))!;

    public static async Task<JsonObject> Call(string tool, JsonObject args, Services? services = null)
    {
        var envelope = await Server.Envelope(tool, args, services ?? Services, TestContext.Current.CancellationToken);
        Assert.True((bool)envelope["ok"]!, envelope.ToJsonString());
        return (JsonObject)envelope["result"]!;
    }

    public static async Task<string> Refused(string tool, JsonObject args)
    {
        var envelope = await Server.Envelope(tool, args, Services, TestContext.Current.CancellationToken);
        Assert.False((bool)envelope["ok"]!);
        return (string)envelope["error"]!;
    }

    sealed class NoEngine : IEngine
    {
        public Task<Answer> Run(Order order, CancellationToken stop) => throw new InvalidOperationException("no engine in this test");
    }
}

sealed class Workspace : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("autocad-mcp-store-").FullName;

    public string At(string name) => Path.Combine(Root, name);

    public string Copy(string data, string? name = null)
    {
        File.Copy(StoreData.PathOf(data), At(name ?? data), true);
        return At(name ?? data);
    }

    public string Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
        return At(name);
    }

    public void Edit(string name, Action<JsonObject> change)
    {
        var document = (JsonObject)JsonNode.Parse(File.ReadAllText(At(name)))!;
        change(document);
        File.WriteAllText(At(name), document.ToJsonString());
    }

    public string[] Files() => [.. Directory.EnumerateFiles(Root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    public void Dispose()
    {
        if (!Directory.EnumerateFiles(Root, "*.dwg", SearchOption.AllDirectories).Any()) Directory.Delete(Root, true);
    }
}
