using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class RouterDrawingTests
{
    readonly RouterBench bench = new();

    [Fact]
    public async Task A_read_leaves_the_original_and_names_its_result()
    {
        var drawing = bench.Drawing();
        var (code, told) = await bench.Run("-InputPath", drawing, "-Operation", "inspect.layers", "-Out", Path.Combine(bench.Folder, "o"));
        Assert.Equal((0, "ok", "original_readonly", "native_cad_job"), (code, (string)told["status"]!, (string)told["input_kind"]!, (string)told["mode"]!));
        Assert.Equal(drawing, (string)told["input"]!);
        Assert.Equal(Digest.OfFile(drawing), (string)told["working_sha256_before"]!);
        Assert.Equal((string)told["working_sha256_before"]!, (string)told["working_sha256_after"]!);
        Assert.False((bool)told["save_command_issued"]!);
        var result = File.ReadAllText(Path.Combine(bench.Folder, "o", "native_cad_job_result.json"));
        Assert.StartsWith("{\"schema\":\"autocad_mcp.autocad_native_job_result.v1\",\"engine\":\"native_objectarx\",\"operation\":\"inspect.layers\",", result);
        Assert.EndsWith("\"status\":\"ok\"}", result);
        Assert.Equal("inspect.layers", (string)told["result"]!["result"]!["did"]!);
        Assert.True(File.Exists((string)told["job"]!));
    }

    [Theory]
    [InlineData("write_copy")]
    [InlineData("live_edit")]
    public async Task A_copy_is_saved_beside_the_result(string mode)
    {
        var drawing = bench.Drawing();
        var job = bench.Write("j.json", """{"operation":"write.line","args":{"start":[0,0]}}""");
        var (_, told) = await bench.Run("-InputPath", drawing, "-JobPath", job, "-WriteMode", mode, "-HostMode", "coreconsole");
        Assert.Equal(("ok", "staged_copy", true), ((string)told["status"]!, (string)told["input_kind"]!, (bool)told["save_command_issued"]!));
        Assert.Equal("original+write.line", File.ReadAllText((string)told["input"]!));
        Assert.NotEqual((string)told["working_sha256_before"]!, (string)told["working_sha256_after"]!);
        Assert.Equal("original", File.ReadAllText(drawing));
        Assert.Equal(0, (int)bench.Orders[0].Steps[0].Args!["args"]!["start"]![0]!);
    }

    [Fact]
    public async Task What_let_go_and_what_was_missing_while_a_copy_was_written_is_named()
    {
        bench.Instead = order =>
        {
            var answer = bench.Work(order);
            answer.Body["associations_lost"] = new JsonArray("2E4");
            answer.Body["steps"]![0]!["warnings"] = new JsonArray("NOLT");
            return answer;
        };
        var (_, told) = await bench.Run("-InputPath", bench.Drawing(), "-Operation", "write.line", "-WriteMode", "write_copy");
        Assert.Equal(("""["2E4"]""", """["NOLT"]"""), (told["associations_lost"]!.ToJsonString(), told["warnings"]!.ToJsonString()));
    }

    [Theory]
    [InlineData("-Operation", "inspect.layers")]
    [InlineData("-Operation", "write.line", "-WriteMode", "write_copy")]
    [InlineData("-Operation", "write.line", "-WriteMode", "write_original")]
    [InlineData("-Script", "s.scr", "-WriteMode", "write_original")]
    [InlineData]
    public async Task Work_that_was_done_again_says_so(params string[] asked)
    {
        var drawing = bench.Drawing();
        bench.Plays = script => { File.WriteAllText(script.Drawing, "by the script"); return new(0, "", 1); };
        bench.Does = _ => new() { ["result"] = Drawn.Engine("kinds")["result"]!.DeepClone(), ["status"] = "ok" };
        bench.Instead = order => bench.Work(order).Warn(Answer.Restarted);
        var (_, told) = await bench.Run(["-InputPath", drawing, .. asked.Select(a => a == "s.scr" ? bench.Write(a, "QSAVE\n") : a)]);
        Assert.Equal($"[\"{Answer.Restarted}\"]", told["warnings"]?.ToJsonString());
        Assert.Equal(asked.Contains("write_original"), File.ReadAllText(drawing) != "original");
    }

    [Theory]
    [InlineData("-Operation", "inspect.layers")]
    [InlineData("-Operation", "write.line", "-WriteMode", "write_copy")]
    [InlineData("-Operation", "write.line", "-WriteMode", "write_original")]
    [InlineData]
    public async Task Work_that_failed_says_that_it_was_done_again(params string[] asked)
    {
        bench.Does = _ => RouterBench.Error("ENTITY_NOT_FOUND", "FFFF");
        bench.Instead = order => bench.Work(order).Warn(Answer.Restarted);
        var (code, told) = await bench.Run(["-InputPath", bench.Drawing(), .. asked]);
        Assert.Equal((true, $"[\"{Answer.Restarted}\"]"), (code != 0 || (string?)told["status"] != "ok", told["warnings"]?.ToJsonString()));
    }

    [Theory]
    [InlineData("-Operation", "write.line")]
    [InlineData("-Script", "s.scr")]
    public async Task A_look_at_the_new_original_that_was_done_again_says_so(string how, string what)
    {
        bench.Plays = script => { File.WriteAllText(script.Drawing, "by the script"); return new(0, "", 1); };
        bench.Instead = order => order.Steps.Count == 0 ? bench.Work(order).Warn(Answer.Restarted) : bench.Work(order);
        var (_, told) = await bench.Run("-InputPath", bench.Drawing(), how, what == "s.scr" ? bench.Write(what, "QSAVE\n") : what, "-WriteMode", "write_original");
        Assert.Equal($"[\"{Answer.Restarted}\"]", told["warnings"]?.ToJsonString());
    }

    [Fact]
    public async Task An_operation_that_only_reads_never_saves()
    {
        var (_, told) = await bench.Run("-InputPath", bench.Drawing(), "-Operation", "inspect.view", "-WriteMode", "write_original");
        Assert.Equal(("ok", "original_readonly", false), ((string)told["status"]!, (string)told["input_kind"]!, (bool)told["save_command_issued"]!));
        Assert.True(bench.Orders[0].AsDocument);
        Assert.Null(bench.Orders[0].SaveAs);
    }

    [Fact]
    public async Task The_original_is_replaced_and_backed_up()
    {
        var drawing = bench.Drawing();
        var (_, told) = await bench.Run("-InputPath", drawing, "-Operation", "write.line", "-WriteMode", "write_original");
        Assert.Equal(("ok", "original_input", true), ((string)told["status"]!, (string)told["input_kind"]!, (bool)told["save_command_issued"]!));
        Assert.Equal("original+write.line", File.ReadAllText(drawing));
        Assert.Equal("original", File.ReadAllText((string)told["backup"]!));
        Assert.Equal(Path.GetDirectoryName(drawing), Path.GetDirectoryName((string)told["backup"]!));
        Assert.Single(Directory.GetFiles(bench.Folder, "*.dwg"));
    }

    [Fact]
    public async Task A_replaced_original_keeps_its_permissions_and_streams()
    {
        var drawing = new FileInfo(bench.Drawing());
        File.WriteAllText(drawing.FullName + ":note", "kept");
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var rules = drawing.GetAccessControl();
        rules.AddAccessRule(new(everyone, FileSystemRights.ReadAttributes, AccessControlType.Allow));
        drawing.SetAccessControl(rules);
        await bench.Run("-InputPath", drawing.FullName, "-Operation", "write.line", "-WriteMode", "write_original");
        Assert.Equal("original+write.line", File.ReadAllText(drawing.FullName));
        Assert.Equal("kept", File.ReadAllText(drawing.FullName + ":note"));
        Assert.Contains(drawing.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(), r => r.IdentityReference == everyone);
    }

    [Theory]
    [InlineData("step")]
    [InlineData("unopenable")]
    [InlineData("changed")]
    [InlineData("dies")]
    public async Task A_failure_leaves_the_original_as_it_was(string how)
    {
        var drawing = bench.Drawing();
        var expected = how == "changed" ? "somebody else" : "original";
        bench.Instead = order =>
        {
            if (how == "dies") throw new EngineFailure("CONSOLE_DIED", "the console died", "one\ntwo\n");
            if (order.Steps.Count > 0) return null;
            if (how == "changed") File.WriteAllText(drawing, expected);
            return how == "unopenable" ? new(RouterBench.Error("eBadDwgHeader", "not a drawing"), "fake", 1) : null;
        };
        if (how == "step") bench.Does = _ => RouterBench.Error("INVALID_ARGUMENT", "no start");
        var (code, told) = await bench.Run("-InputPath", drawing, "-Operation", "write.line", "-WriteMode", "write_original");
        Assert.Equal((-3, "native_cad_job_failed", false), (code, (string)told["status"]!, (bool)told["save_command_issued"]!));
        Assert.Equal(how switch { "step" => "INVALID_ARGUMENT", "dies" => "CONSOLE_DIED", _ => "ORIGINAL_NOT_REPLACED" }, (string)told["error_code"]!);
        Assert.Equal(expected, File.ReadAllText(drawing));
        Assert.Single(Directory.GetFiles(bench.Folder, "*.dwg"));
        Assert.Empty(Directory.GetFiles(bench.Folder, "*.bak"));
    }

    [Fact]
    public async Task An_original_that_somebody_holds_is_refused_before_any_work()
    {
        var drawing = bench.Drawing();
        using var held = File.OpenRead(drawing);
        var (_, told) = await bench.Run("-InputPath", drawing, "-Operation", "write.line", "-WriteMode", "write_original");
        Assert.Equal("ORIGINAL_NOT_WRITABLE", (string)told["error_code"]!);
        Assert.Empty(bench.Orders);
    }

    [Theory]
    [InlineData("INPUT_REQUIRED", -1, "-Operation", "inspect.layers")]
    [InlineData("INPUT_REQUIRED", -1, "-Operation", "inspect.layers", "-InputPath", @"C:\none.dwg")]
    [InlineData("OPERATION_UNKNOWN", -18, "-Operation", "no.such.op")]
    [InlineData("JOB_NOT_FOUND", -1, "-JobPath", @"C:\none.json")]
    [InlineData("SCRIPT_REQUIRED", -10, "-WriteMode", "live_edit")]
    [InlineData("SCRIPT_REQUIRED", -10, "-HostMode", "full_autocad")]
    public async Task What_cannot_run_is_refused(string status, int code, params string[] args)
    {
        var (told, body) = await bench.Run(args);
        Assert.Equal((code, status), (told, (string)body["status"]!));
        Assert.Empty(bench.Orders);
    }

    [Theory]
    [InlineData("-Operation", "inspect.layers")]
    [InlineData("-Operation", "write.line", "-WriteMode", "write_copy")]
    [InlineData("-Operation", "write.line", "-WriteMode", "write_original")]
    public async Task A_drawing_that_another_program_keeps_to_itself_is_refused_with_the_reason(params string[] asked)
    {
        var drawing = bench.Drawing();
        using var kept = new FileStream(drawing, FileMode.Open, FileAccess.Read, FileShare.None);
        var (code, told) = await bench.Run(["-InputPath", drawing, .. asked]);
        Assert.Equal((-1, "INPUT_NOT_READABLE"), (code, (string)told["status"]!));
        Assert.Contains(drawing, (string)told["detail"]!);
        Assert.Empty(bench.Orders);
    }

    [Theory]
    [InlineData("{\"operation\":")]
    [InlineData("[]")]
    [InlineData("{\"operation\":\" \"}")]
    public async Task A_job_file_without_an_operation_is_refused(string job)
    {
        var (code, told) = await bench.Run("-InputPath", bench.Drawing(), "-JobPath", bench.Write("j.json", job));
        Assert.Equal((-19, "JOB_INVALID", false), (code, (string)told["status"]!, (bool)told["executed"]!));
    }

    [Fact]
    public async Task A_script_plays_unchanged_on_a_copy()
    {
        var drawing = bench.Drawing();
        var script = Path.Combine(bench.Folder, "s.scr");
        File.WriteAllBytes(script, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("LAYER\r\nM\r\n벽\r\n\r\n")]);
        bench.Plays = played =>
        {
            File.WriteAllText(played.Drawing, "saved");
            return new(0, "a\n\nb\nc\nd\ne\nf\ng\n", 1);
        };
        var (code, told) = await bench.Run("-InputPath", drawing, "-Script", script, "-ScriptTimeoutMs", "5000");
        Assert.Equal((0, "custom_script_ran", "b | c | d | e | f | g"), (code, (string)told["status"]!, (string)told["stdout_tail"]!));
        Assert.StartsWith("a", File.ReadAllText((string)told["stdout_file"]!));
        Assert.Equal(["(setvar \"SECURELOAD\" 0)", "LAYER", "M", "벽", ""], bench.Scripts[0].Lines);
        Assert.Equal((true, TimeSpan.FromSeconds(5)), (bench.Scripts[0].Writes, bench.Scripts[0].Limit));
        Assert.Equal("saved", File.ReadAllText((string)told["staged_input"]!));
        Assert.Equal("original", File.ReadAllText(drawing));
    }

    [Theory]
    [InlineData(null, -2, "custom_script_timed_out")]
    [InlineData(3, 3, "custom_script_failed")]
    public async Task A_script_that_did_not_end_well_is_not_a_success(int? exit, int code, string status)
    {
        bench.Plays = _ => new(exit, "", 1);
        var (told, body) = await bench.Run("-InputPath", bench.Drawing(), "-Script", bench.Write("s.scr", "QSAVE\n"));
        Assert.Equal((code, status), (told, (string)body["status"]!));
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(null, true, false)]
    public async Task A_script_on_the_original_counts_only_when_it_saved_and_ended_well(int? exit, bool saves, bool replaced)
    {
        var drawing = bench.Drawing();
        bench.Plays = played =>
        {
            if (saves) File.WriteAllText(played.Drawing, "saved");
            return new(exit, "", 1);
        };
        var (_, told) = await bench.Run("-InputPath", drawing, "-Script", bench.Write("s.scr", "QSAVE\n"), "-WriteMode", "write_original");
        Assert.Equal(replaced ? "saved" : "original", File.ReadAllText(drawing));
        Assert.Equal(replaced, (bool)told["save_command_issued"]!);
        Assert.Equal(replaced, told.ContainsKey("backup"));
        Assert.Equal(replaced ? 2 : 1, Directory.GetFiles(bench.Folder, "*.dwg").Length + Directory.GetFiles(bench.Folder, "*.bak").Length);
        Assert.Equal(drawing, bench.Scripts[0].Drawing);
        if (replaced) Assert.Equal("original", File.ReadAllText((string)told["backup"]!));
    }

    [Theory]
    [InlineData("saves")]
    [InlineData("fails")]
    [InlineData("damages")]
    public async Task What_somebody_saved_while_a_script_waited_is_never_lost(string how)
    {
        var drawing = bench.Drawing();
        bench.Opens = () => File.WriteAllText(drawing, "somebody else");
        bench.Plays = played =>
        {
            File.AppendAllText(played.Drawing, "+script");
            return new(how == "fails" ? 1 : 0, "", 1);
        };
        bench.Instead = _ => how == "damages" ? new(RouterBench.Error("eBadDwgHeader", "not a drawing"), "fake", 1) : null;
        var (_, told) = await bench.Run("-InputPath", drawing, "-Script", bench.Write("s.scr", "QSAVE\n"), "-WriteMode", "write_original");
        Assert.Equal(how == "saves" ? "somebody else+script" : "somebody else", File.ReadAllText(drawing));
        Assert.Equal(how == "saves" ? "somebody else" : "somebody else+script", File.ReadAllText((string)told[how == "saves" ? "backup" : "set_aside"]!));
    }

    [Fact]
    public async Task An_original_a_script_removed_is_put_back()
    {
        var drawing = bench.Drawing();
        bench.Plays = played =>
        {
            File.Delete(played.Drawing);
            return new(0, "", 1);
        };
        var (_, told) = await bench.Run("-InputPath", drawing, "-Script", bench.Write("s.scr", "QSAVE\n"), "-WriteMode", "write_original");
        Assert.Equal(("ORIGINAL_NOT_REPLACED", false), ((string)told["error_code"]!, (bool)told["save_command_issued"]!));
        Assert.Equal(["original"], Directory.GetFiles(bench.Folder, "도면*").Select(File.ReadAllText));
    }

    [Fact]
    public async Task A_script_does_not_run_on_an_original_that_cannot_be_backed_up()
    {
        var drawing = bench.Drawing();
        FileStream? held = null;
        bench.Opens = () => held = File.Open(drawing, FileMode.Open, FileAccess.Read, FileShare.None);
        bench.Plays = _ => throw new InvalidOperationException("the script ran");
        var (_, told) = await bench.Run("-InputPath", drawing, "-Script", bench.Write("s.scr", "QSAVE\n"), "-WriteMode", "write_original");
        held!.Dispose();
        Assert.Equal(("write_original_script_failed", "ORIGINAL_NOT_REPLACED"), ((string)told["status"]!, (string)told["error_code"]!));
        Assert.Equal(["original"], Directory.GetFiles(bench.Folder, "도면*").Select(File.ReadAllText));
    }

    [Fact]
    public async Task Two_jobs_never_change_one_original_together()
    {
        var drawing = bench.Drawing();
        Task<(int, JsonObject Told)>? other = null;
        bench.Opens = () => other = Task.Run(() => bench.Run("-InputPath", drawing, "-Operation", "write.line", "-WriteMode", "write_original"));
        bench.Plays = played =>
        {
            Task.Delay(300).Wait();
            File.AppendAllText(played.Drawing, "+script");
            return new(0, "", 1);
        };
        var (_, told) = await bench.Run("-InputPath", drawing, "-Script", bench.Write("s.scr", "QSAVE\n"), "-WriteMode", "write_original");
        Assert.True((bool)told["save_command_issued"]!);
        Assert.Equal("original+script", File.ReadAllText(drawing));
        Assert.Contains((string)(await other!).Told["error_code"]!, (string[])["ORIGINAL_NOT_REPLACED", "ORIGINAL_NOT_WRITABLE"]);
    }

    [Fact]
    public async Task A_missing_or_locked_drawing_is_told_in_words()
    {
        Assert.Equal((-1, "dwg_truth_autocad requires -InputPath <dwg>"), Said(await bench.Run()));
        Assert.Equal((-1, @"Input DWG not found: C:\none.dwg"), Said(await bench.Run("-InputPath", @"C:\none.dwg")));
        Assert.Equal((-1, "write_original requires -InputPath <existing.dwg>"), Said(await bench.Run("-WriteMode", "write_original")));
        var drawing = bench.Drawing();
        using var kept = new FileStream(drawing, FileMode.Open, FileAccess.Read, FileShare.None);
        var (code, why) = Said(await bench.Run("-InputPath", drawing, "-Script", bench.Write("s.scr", "QSAVE\n")));
        Assert.Equal(-1, code);
        Assert.StartsWith("Input DWG cannot be read: ", why);

        static (int, string) Said((int Code, JsonObject Told) ran) => (ran.Code, (string)ran.Told["text"]!);
    }

    [Fact]
    public async Task An_extract_that_fails_never_answers_with_an_earlier_one()
    {
        bench.Instead = _ => new(RouterBench.Error("eBadDwgHeader", "not a drawing"), "fake", 1);
        FileCopy.ByReading(Repository.Data("extract", "kinds.engine.json"), Path.Combine(Directory.CreateDirectory(Path.Combine(bench.Folder, "o")).FullName, "graph.json"));
        var (code, told) = await bench.Run("-InputPath", bench.Drawing(), "-Out", Path.Combine(bench.Folder, "o"));
        Assert.Equal((-3, "all_engines_failed"), (code, (string)told["status"]!));
    }

    [Fact]
    public async Task An_extract_that_fails_says_why()
    {
        bench.Instead = _ => new(RouterBench.Error("eBadDwgHeader", "not a drawing"), "fake", 1);
        var (code, told) = await bench.Run("-InputPath", bench.Drawing());
        Assert.Equal((-3, "all_engines_failed", "eBadDwgHeader"), (code, (string)told["status"]!, (string)told["error_code"]!));
    }
}
