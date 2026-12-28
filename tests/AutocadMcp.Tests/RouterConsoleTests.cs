using System.IO.Pipes;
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
    public async Task Blocks_too_deep_for_autocad_cost_only_the_operation_that_goes_into_them()
    {
        const int depth = 1600;
        var blocks = string.Concat(Enumerable.Range(0, depth).Select(i => $"0 BLOCK 8 0 2 N{i} 70 0 10 0 20 0 30 0 3 N{i} 0 POINT 8 0 10 1 20 1 {(i > 0 ? $"0 INSERT 8 0 2 N{i - 1} 10 0 20 0 30 0 " : "")}0 ENDBLK 8 0 "));
        var deep = Write("deep.dxf", $"0 SECTION 2 HEADER 9 $ACADVER 1 AC1009 9 $HANDLING 70 1 9 $HANDSEED 5 FFFFF 0 ENDSEC 0 SECTION 2 BLOCKS {blocks}0 ENDSEC 0 SECTION 2 ENTITIES 0 INSERT 5 EEEEE 8 0 2 N{depth - 1} 10 0 20 0 30 0 0 ENDSEC 0 EOF ".Replace(' ', '\n'));
        var list = Write("ops.json", """["inspect.layers",{"operation":"inspect.entity.geomextents","args":{"handle":"EEEEE"}},"inspect.layers"]""");
        var told = await new RouterBatch(services, new(["-InputPath", deep, "-OpListPath", list, "-Out", Path.Combine(folder, "o")])).Read(Stop);
        Assert.Equal([("ok", ""), ("no_result", "CONSOLE_DIED"), ("ok", "")], told["results"]!.AsArray().Select(r => ((string?)r!["status"], (string?)r["error_code"])));
    }

    [Fact]
    public async Task A_dxf_original_stays_a_dxf()
    {
        var dxf = Path.Combine(folder, "원본.dxf");
        await services.Engine.Run(new Order(Drawing(), [new("transform.database.dxf_out", new JsonObject { ["out"] = dxf })]), Stop);
        var told = await Run("-InputPath", dxf, "-JobPath", Line, "-WriteMode", "write_original");
        Assert.True((string)told["status"]! == "ok", told.ToJsonString());
        Assert.Equal("SECTION", File.ReadLines(dxf).Skip(1).First());
        var graph = await services.Engine.Run(new Order(dxf, [new("inspect.database.graph")]), Stop);
        Assert.Single(graph.Body["steps"]![0]!["result"]!["entities"]!.AsArray());
        Assert.Equal(2, Directory.GetFiles(folder, "원본*").Length);
    }

    [Fact]
    public async Task A_script_on_the_original_sees_its_name_and_folder_and_may_load_lisp()
    {
        var drawing = Drawing();
        var tool = Write("tool.lsp", "(defun tell (at / f) (setq f (open at \"w\")) (write-line \"x\" f) (close f))\n").Replace('\\', '/');
        var script = Write("s.scr", $"(load \"{tool}\")\n(tell (strcat (getvar \"DWGPREFIX\") (vl-filename-base (getvar \"DWGNAME\")) \".txt\"))\n(tell \"옆.txt\")\n_.LINE\n0,0\n10,10\n\n_.QSAVE\n");
        var told = await Run("-InputPath", drawing, "-Script", script, "-WriteMode", "write_original");
        Assert.True((string)told["status"]! == "write_original_script_ran", told.ToJsonString());
        Assert.Single((await Extracted(drawing))["entities"]!.AsArray());
        Assert.Equal([.. new[] { (string)told["backup"]!, drawing, Path.ChangeExtension(drawing, ".txt") }.Order()], Directory.GetFiles(folder, "도면 하나*").Order());
        Assert.Equal((true, false), (File.Exists(Path.Combine(folder, "옆.txt")), Directory.Exists(Path.Combine(folder, "ErrorReports"))));
    }

    [Fact]
    public async Task A_script_that_never_ends_leaves_the_original_alone()
    {
        var drawing = Drawing();
        var before = Digest.OfFile(drawing);
        var script = Write("wait.scr", "_.LINE\n0,0\n10,10\n\n_.QSAVE\n_.SAVEAS\n");
        for (var i = 0; i < 4; i++)
            Assert.Equal("write_original_script_timed_out", (string)(await Run("-InputPath", drawing, "-Script", script, "-WriteMode", "write_original", "-ScriptTimeoutMs", "2500"))["status"]!);
        Assert.Equal(before, Digest.OfFile(drawing));
        Assert.Equal([drawing], Directory.GetFiles(folder, "도면 하나*"));
    }

    [Fact]
    public async Task A_window_that_does_not_answer_is_given_up_in_time()
    {
        var name = "autocad_mcp_test_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable("AUTOCAD_MCP_PUMP_PIPE", name);
        using var silent = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var engine = new WindowEngine(services.Home, new FakeWindow { Version = services.Home.Autocad.At.Release.ToString() });
        var failure = await Assert.ThrowsAsync<EngineFailure>(() => engine.Read(new("inspect.layers"), TimeSpan.FromSeconds(1), Stop).WaitAsync(TimeSpan.FromSeconds(20), Stop));
        Assert.True(silent.IsConnected || failure.Code.Length > 0);
        Assert.Contains("1 s", failure.Message);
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
        window = WindowOn(drawing, commands => commands);
        var read = await Run("-HostMode", "full_autocad", "-Operation", "inspect.layers", "-InputPath", drawing);
        Assert.True((string)read["status"]! == "ok", read.ToJsonString() + log);
        Assert.Equal(("full_autocad_native_job", "inspect.layers", "native_objectarx"), ((string)read["mode"]!, (string)read["result"]!["operation"]!, (string)read["result"]!["engine"]!));
        Assert.Equal((services.Home.Autocad.Engine.Build, false), ((string)read["result"]!["build"]!, read.ContainsKey("restart_autocad")));

        var saved = Path.Combine(folder, "after.dwg");
        window = WindowOn(drawing, commands => commands + SaveAs(saved));
        var written = await Run("-HostMode", "full_autocad", "-JobPath", Line, "-WriteMode", "live_edit");
        Assert.True((string)written["status"]! == "ok", written.ToJsonString() + log);
        Assert.False((bool)written["save_command_issued"]!);
        for (var i = 0; i < 100 && !File.Exists(saved); i++) await Task.Delay(100, Stop);
        await ((Task?)playing ?? Task.CompletedTask);
        Assert.Single((await Extracted(saved))["entities"]!.AsArray());
    }

    [Fact]
    public async Task A_block_with_a_wide_dashed_outline_on_a_layer_of_its_own_is_drawn_after_it_came_into_the_window()
    {
        const string Outline = """
            (command "_.-LINETYPE" "_L" "DASHED2" "acad.lin" "")
            (command "_.-LAYER" "_M" "OUTLINE" "")
            (setvar "CELTYPE" "DASHED2")
            (setvar "PLINEGEN" 1)
            (command "_.PLINE" "0,0" "_W" 3 3 "124,0" "124,300" "0,300" "_C")

            """;
        const string Place = """
            (setvar "LTSCALE" 48)
            (command "_.-INSERT" "plan" "0,0" 1 1 0)
            (command "_.ZOOM" "_E")
            _.REGENALL

            """;
        Environment.SetEnvironmentVariable("AUTOCAD_MCP_PUMP_PIPE", "autocad_mcp_test_" + Guid.NewGuid().ToString("N"));
        var (plan, saved) = (Path.Combine(folder, "outline.dwg"), Path.Combine(folder, "brought.dwg"));
        var made = await services.Engine.Play(new Script(Drawing("from.dwg"), Lines(Outline + SaveAs(plan))) { Writes = true }, Stop);
        Assert.True(File.Exists(plan), made.Output);
        var insert = Write("insert.json", new JsonObject { ["operation"] = "transform.database.insert_block", ["args"] = new JsonObject { ["name"] = "plan", ["path"] = plan } }.ToJsonString());
        window = WindowOn(Drawing(), commands => commands + Place + SaveAs(saved));
        var told = await Run("-HostMode", "full_autocad", "-JobPath", insert, "-WriteMode", "live_edit");
        Assert.True((string)told["status"]! == "ok", told.ToJsonString() + log);
        Assert.Equal(0, (await playing!).ExitCode);
        Assert.Single((await Extracted(saved))["entities"]!.AsArray());
    }

    static string[] Lines(string commands) => commands.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    static string SaveAs(string path) => $"(command \"_.SAVEAS\" \"\" \"{path.Replace('\\', '/')}\")\n";

    FakeWindow WindowOn(string drawing, Func<string, string> also) => new()
    {
        Version = services.Home.Autocad.At.Release.ToString(),
        Drawing = drawing,
        Does = commands =>
        {
            playing = services.Engine.Play(new Script(drawing, Lines(also(commands))) { Writes = true }, Stop);
            log = playing.GetAwaiter().GetResult().Output;
        }
    };

    Task<Played>? playing;
    string log = "";
}
