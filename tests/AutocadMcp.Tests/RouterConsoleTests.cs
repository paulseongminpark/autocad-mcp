using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class RouterConsoleTests
{
    static readonly CancellationToken Stop = TestContext.Current.CancellationToken;
    readonly string folder = Scratch.New("router");
    readonly Services services;
    IWindow? window;

    public RouterConsoleTests()
    {
        var home = new Home(Home.Find().Root, folder);
        try { _ = home.Autocad.Engine.Version; }
        catch (EngineFailure e) { Assert.Skip(e.Message); }
        services = new(home, new Consoles(home));
    }

    string Drawing(string name = "도면 하나.dwg")
    {
        var path = Path.Combine(folder, name);
        FileCopy.ByReading(Path.Combine(AppContext.BaseDirectory, "data", "blank.dwg"), path);
        return path;
    }

    string Write(string name, string text)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    string Line => Write("line.json", """{"operation":"write.entity.line","args":{"start":[0,0,0],"end":[3,4,0],"layer":"0"}}""");

    async Task<JsonObject> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var code = await Router.Run(["-Action", "run", "-Intent", "dwg", "-Out", Path.Combine(folder, Guid.NewGuid().ToString("N")), .. args], services, () => window, output, errors, Stop);
        Assert.True(code == 0, errors.ToString());
        return Json.ParseObject(output.ToString())["execution"]!["engine_output"]!.AsObject();
    }

    async Task<JsonObject> Extracted(string drawing) => Json.ReadObject((string)(await Run("-InputPath", drawing))["extract_json"]!);

    [Fact]
    public async Task A_line_written_to_the_original_is_in_the_next_extract()
    {
        var drawing = Drawing();
        var told = await Run("-InputPath", drawing, "-JobPath", Line, "-WriteMode", "write_original");
        Assert.True((string)told["status"]! == "ok", told.ToJsonString());
        Assert.Equal(Digest.OfFile(drawing), (string)told["working_sha256_after"]!);
        Assert.True(File.Exists((string)told["crx_module"]!) && File.Exists((string)told["dbx_module"]!));
        var line = (await Extracted(drawing))["entities"]!.AsArray().Single()!;
        Assert.Equal(("LINE", 4), ((string)line["type"]!, (int)line["geometry"]!["end"]!["y"]!));
        Assert.Empty((await Extracted((string)told["backup"]!))["entities"]!.AsArray());
    }

    [Fact]
    public async Task A_script_saves_only_its_copy()
    {
        var drawing = Drawing();
        var before = Digest.OfFile(drawing);
        var told = await Run("-InputPath", drawing, "-Script", Write("s.scr", "_.LINE\n0,0\n10,10\n\n_.QSAVE\n"));
        Assert.Equal("custom_script_ran", (string)told["status"]!);
        Assert.Equal(before, Digest.OfFile(drawing));
        Assert.Single((await Extracted((string)told["staged_input"]!))["entities"]!.AsArray());
    }

    [Fact]
    public async Task The_window_commands_load_the_engine_and_read_and_change_the_open_drawing()
    {
        Environment.SetEnvironmentVariable("AUTOCAD_MCP_PUMP_PIPE", "autocad_mcp_test_" + Guid.NewGuid().ToString("N"));
        var drawing = Drawing();
        var log = "";
        window = new FakeWindow { Version = services.Home.Autocad.At.Release.ToString(), Drawing = drawing, Does = Play(commands => commands) };
        var read = await Run("-HostMode", "full_autocad", "-Operation", "inspect.layers", "-InputPath", drawing);
        Assert.True((string)read["status"]! == "ok", read.ToJsonString() + log);
        Assert.Equal(("full_autocad_native_job", "inspect.layers", "native_objectarx"), ((string)read["mode"]!, (string)read["result"]!["operation"]!, (string)read["result"]!["engine"]!));
        Assert.Equal((services.Home.Autocad.Engine.Build, false), ((string)read["result"]!["build"]!, read.ContainsKey("restart_autocad")));

        var saved = Path.Combine(folder, "after.dwg");
        window = new FakeWindow { Version = services.Home.Autocad.At.Release.ToString(), Drawing = drawing, Does = Play(commands => $"{commands}(command \"_.SAVEAS\" \"\" \"{saved.Replace('\\', '/')}\")\n") };
        var written = await Run("-HostMode", "full_autocad", "-JobPath", Line, "-WriteMode", "live_edit");
        Assert.True((string)written["status"]! == "ok", written.ToJsonString() + log);
        Assert.False((bool)written["save_command_issued"]!);
        for (var i = 0; i < 100 && !File.Exists(saved); i++) await Task.Delay(100, Stop);
        await ((Task?)playing ?? Task.CompletedTask);
        Assert.Single((await Extracted(saved))["entities"]!.AsArray());

        Action<string> Play(Func<string, string> also) => commands =>
        {
            playing = services.Engine.Play(new Script(drawing, also(commands).TrimEnd('\n').Split('\n')) { Writes = true }, Stop);
            log = playing.GetAwaiter().GetResult().Output;
        };
    }

    Task<Played>? playing;
}
