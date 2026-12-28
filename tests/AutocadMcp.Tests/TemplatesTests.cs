using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class TemplatesTests
{
    const string Audit = "maintenance.drawing.audit", Rect = "define.arrayrect", Probe = "{MARK}:1:279:4:KO:", Clean = "전체 0건의 오류를 찾아서 0건이 수정됨";
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    const string AlongPath = "define.arraypath";
    static readonly JsonObject Along = new() { ["path"] = "277", ["item_count"] = 5 };
    static readonly JsonObject Box = new() { ["rows"] = 3, ["cols"] = 2, ["row_spacing"] = 5, ["col_spacing"] = 5 };

    readonly string root = Scratch.New("templates");
    readonly string drawing;

    public TemplatesTests()
    {
        CopyDefinitions(root);
        drawing = Path.Combine(root, "도면 하나.dwg");
        File.WriteAllText(drawing, "drawing");
    }


    internal static void CopyDefinitions(string root)
    {
        var target = Directory.CreateDirectory(Path.Combine(root, "config", "command_templates")).FullName;
        foreach (var file in Directory.GetFiles(Repository.At("config", "command_templates"), "*.json"))
            FileCopy.ByReading(file, Path.Combine(target, Path.GetFileName(file)));
    }

    static string Data(string name) => File.ReadAllText(Repository.Data("templates", name));

    static Template Definition(string id) => Template.Read(Json.ReadObject(Repository.At("config", "command_templates", id + ".json")));

    async Task<JsonObject> Envelope(JsonObject given, Console console) =>
        await Server.Envelope("cad.run_command_template", given, new Services(new Home(root, Path.Combine(root, "local")), console), Stop);

    async Task<JsonObject> Run(string id, Console console, JsonObject? slots = null) =>
        (await Envelope(new() { ["template_id"] = id, ["dwg"] = drawing, ["slots"] = slots?.DeepClone() ?? new JsonObject() }, console))["result"]!.AsObject();

    static string? Code(JsonObject report) => (string?)report["error"]?["code"];

    static JsonNode Check(JsonObject report, int at = 0) => report["result"]!["result"]!["postconditions"]![at]!;

    [Theory]
    [InlineData("A-벽_1", null)]
    [InlineData("A*", "VALIDATION_ERROR")]
    [InlineData("", "VALIDATION_ERROR")]
    [InlineData("A B", "VALIDATION_ERROR")]
    [InlineData("A\"", "INJECTION_REJECTED")]
    public void A_name_token_is_letters_digits_and_dashes(string given, string? refusal)
    {
        var slot = TemplateSlot.Read("layer", Json.ParseObject("""{"type":"name_token"}"""));
        if (refusal is null) Assert.Equal(given, slot.Token(given));
        else Assert.Equal(refusal, Assert.Throws<TemplateRefusal>(() => slot.Token(given)).Code);
    }

    [Fact]
    public async Task A_template_that_confirms_is_ok_and_runs_on_a_copy()
    {
        var console = new Console(Data("audit_y.console.txt"));
        var report = await Run(Audit, console, new() { ["fix_answer"] = "N" });
        Assert.Equal("ok", (string?)report["status"]);
        Assert.True((bool)report["executed"]!);
        Assert.True((bool)report["original_unchanged"]!);
        Assert.Null(report["reason"]);
        Assert.Equal("write_copy", (string?)report["write_mode"]);
        var copy = (string)report["staged_copy"]!;
        Assert.NotEqual(drawing, copy);
        Assert.Equal("drawing", File.ReadAllText(copy));
        Assert.Equal(copy, console.Played!.Drawing);
        Assert.True(console.Played.Writes);
        Assert.Equal(["_AUDIT", "_N"], console.Played.Lines.Skip(2).Take(2));
        Assert.Equal(["_.QSAVE", "_.QUIT"], console.Played.Lines.TakeLast(2));
        Assert.Equal(console.Played.Lines, File.ReadAllLines((string)report["result"]!["details"]!["scr_path"]!));
        Assert.Contains("AUDIT", File.ReadAllText((string)report["stdout"]!));
        Assert.Equal("0", (string?)Check(report)["values"]!["errors_found"]);
        Assert.Equal(21747, (long)Check(report, 1)["before"]!);
        Assert.True((bool)Check(report, 1)["unchanged"]!);
        Assert.Equal("N", (string?)report["result"]!["result"]!["args"]!["fix_answer"]);
    }

    [Theory]
    [InlineData("maintenance.drawing.purge", "purge.console.txt")]
    [InlineData(Rect, "arrayrect.console.txt")]
    [InlineData(AlongPath, "arraypath.console.txt")]
    public async Task Console_text_of_a_real_run_confirms(string id, string log)
    {
        var report = await Run(id, new(Data(log)), id == Rect ? Box : id == AlongPath ? Along : null);
        Assert.Equal("ok", (string?)report["status"]);
    }

    [Theory]
    [InlineData("define.arraypolar", "arraypolar_blank.console.txt", "UNKNOWN_COMMAND")]
    [InlineData(AlongPath, "arraypath_waiting.console.txt", "COMMAND_INCOMPLETE")]
    public async Task A_real_run_that_did_not_work_is_partial(string id, string log, string code)
    {
        var report = await Run(id, new(Data(log)), id == AlongPath ? Along : new() { ["item_count"] = 5 });
        Assert.Equal("partial", (string?)report["status"]);
        Assert.Equal(code, Code(report));
    }

    [Theory]
    [InlineData(Audit, Probe + "\n" + Clean + "\n{MARK}:2:28C:4:KO:", "POSTCONDITION_FAILED")]
    [InlineData(Audit, Clean + "\n" + Probe + "\n" + Probe, "POSTCONDITION_FAILED")]
    [InlineData(Audit, Probe + "\n2 단계 68800  개의 객체가 감사됨\n" + Probe, "POSTCONDITION_FAILED")]
    [InlineData(Rect, Probe + "\n" + Probe, "POSTCONDITION_FAILED")]
    [InlineData(Audit, Clean + "\n" + Probe + "\n{MARK}:1:279:5:KO:", "COMMAND_INCOMPLETE")]
    [InlineData(Audit, Clean + "\n" + Probe, "COMMAND_INCOMPLETE")]
    [InlineData(Audit, Clean, "COMMAND_INCOMPLETE")]
    [InlineData(Audit, Clean + "\n" + Probe + "\nUnknown command \"AUDIT\".  Press F1 for help.\n" + Probe, "UNKNOWN_COMMAND")]
    public async Task What_did_not_confirm_is_never_ok(string id, string log, string code)
    {
        var report = await Run(id, new(log), id == Rect ? Box : null);
        Assert.Equal("partial", (string?)report["status"]);
        Assert.Equal(code, Code(report));
        Assert.True((bool)report["executed"]!);
    }

    [Theory]
    [InlineData("EN", "Pass 1 4 objects audited\nPass 2 4 objects audited\n 2 Blocks audited\nTotal errors found 2 fixed 1\nErased 0 objects")]
    [InlineData("KO", "1 단계 4  개의 객체가 감사됨\n2 단계 4  개의 객체가 감사됨\n 2    개의 블록이 감사됨\n전체 2건의 오류를 찾아서 1건이 수정됨\n0개 객체가 지워짐")]
    public async Task What_an_audit_found_is_read_in_every_language(string locale, string said)
    {
        var report = await Run(Audit, new($"{{MARK}}:1:279:4:{locale}:\n{said}\n{{MARK}}:1:279:4:{locale}:"));
        Assert.Equal("ok", (string?)report["status"]);
        Assert.Equal("""{"errors_found":"2","errors_fixed":"1"}""", Check(report)["values"]!.ToJsonString());
    }

    [Theory]
    [InlineData("Unknown command \"AUDIT\".  Press F1 for help.")]
    [InlineData("알 수 없는 명령 \"AUDIT\".  도움말을 보려면 F1을 누르십시오.")]
    [InlineData("Unbekannter Befehl \"AUDIT\". Drücken Sie F1-Taste für Hilfe.")]
    [InlineData("未知命令“AUDIT”。按 F1 查看帮助。")]
    public async Task A_command_AutoCAD_does_not_know_is_told_in_every_language(string said)
    {
        var report = await Run(Audit, new($"{Probe}\n{said}\n{Clean}\n{Probe}"));
        Assert.Equal("UNKNOWN_COMMAND", Code(report));
        Assert.Contains("'AUDIT'", (string?)report["reason"]);
    }

    [Fact]
    public async Task A_message_that_a_template_knows_in_one_language_names_both_languages()
    {
        File.WriteAllText(Path.Combine(root, "config", "command_templates", "one.language.json"), """{"template_id":"one.language","headless_safe":true,"write_mode":{"default":"read","allowed":["read"]},"command_sequence":[],"postconditions":[{"kind":"regex_capture","pattern":"없음","required":true,"locale":"KO"}]}""");
        var report = await Run("one.language", new("{MARK}:1:279:4:EN:\nnothing\n{MARK}:1:279:4:EN:"));
        Assert.Equal("partial", (string?)report["status"]);
        Assert.Equal("KO", (string?)Check(report)["written_for_locale"]);
        Assert.Equal("EN", (string?)Check(report)["console_locale"]);
        Assert.Contains("written for a KO AutoCAD and this one is EN", (string?)report["reason"]);
    }

    [Fact]
    public void Commands_and_options_are_typed_by_their_English_names()
    {
        foreach (var file in Directory.GetFiles(Repository.At("config", "command_templates"), "*.json"))
        {
            var typed = Json.ReadObject(file)["command_sequence"]!.AsArray().Select(step => (string?)step!["literal"]).OfType<string>();
            Assert.All(TemplateConsole.Script([.. typed], "AMCP"), line => Assert.Matches("^(_.+|\\(.*|\\*|)$", line));
        }
    }

    [Fact]
    public async Task A_console_that_exits_badly_is_partial()
    {
        var report = await Run(Audit, new(Data("audit_y.console.txt"), exit: -1));
        Assert.Equal("partial", (string?)report["status"]);
        Assert.Equal("ROUTE_NONZERO_EXIT", Code(report));
    }

    [Fact]
    public async Task A_console_that_ends_while_the_command_still_asks_says_that()
    {
        var report = await Run(Audit, new(Probe + "\n{MARK}:1:279:5:KO:\n객체 선택: _QSAVE", exit: -1073740791));
        Assert.Equal("partial", (string?)report["status"]);
        Assert.Equal("COMMAND_INCOMPLETE", Code(report));
    }

    [Fact]
    public async Task A_console_that_does_not_finish_is_an_error()
    {
        var report = await Run(Audit, new(exit: null));
        Assert.Equal("error", (string?)report["status"]);
        Assert.Equal("ACCORECONSOLE_TIMEOUT", Code(report));
        Assert.True((bool)report["error"]!["retryable"]!);
    }

    [Fact]
    public async Task A_changed_original_is_an_error()
    {
        var report = await Run(Audit, new(Data("audit_y.console.txt"), then: () => File.WriteAllText(drawing, "changed")));
        Assert.Equal("error", (string?)report["status"]);
        Assert.Equal("ORIGINAL_MUTATED", Code(report));
        Assert.False((bool)report["original_unchanged"]!);
    }

    [Theory]
    [InlineData("AUTOCAD_NOT_FOUND", "unavailable", "HOST_UNAVAILABLE")]
    [InlineData("CONSOLE_DIED", "error", "CONSOLE_DIED")]
    public async Task A_console_that_cannot_run_is_said_so(string failure, string status, string code)
    {
        var report = await Run(Audit, new(fail: new EngineFailure(failure, "no console")));
        Assert.Equal(status, (string?)report["status"]);
        Assert.Equal(code, Code(report));
        Assert.False((bool)report["executed"]!);
        Assert.Null(report["staged_copy"]);
    }

    [Theory]
    [InlineData("no.such.template", "not_found", null)]
    [InlineData("define.surfblend", "blocked", "ATTENDED_ONLY_TEMPLATE")]
    public async Task A_template_that_may_not_run_starts_nothing(string id, string status, string? code)
    {
        var console = new Console();
        var report = await Run(id, console);
        Assert.Equal(status, (string?)report["status"]);
        Assert.Equal(code, Code(report));
        Assert.False((bool)report["executed"]!);
        Assert.Null(console.Played);
        Assert.False(Directory.Exists(Path.Combine(root, "runs")));
    }

    [Fact]
    public async Task An_unknown_template_is_answered_with_all_of_them_and_their_slots()
    {
        var known = (await Run("list", new Console()))["templates"]!.AsObject();
        Assert.Equal(Directory.GetFiles(Repository.At("config", "command_templates")).Length, known.Count);
        Assert.Equal("Y or N; \"Y\" when left out", (string?)known[Audit]!["fix_answer"]);
    }

    [Fact]
    public async Task A_missing_drawing_is_blocked()
    {
        var report = (await Envelope(new() { ["template_id"] = Audit, ["dwg"] = Path.Combine(root, "none.dwg") }, new()))["result"]!.AsObject();
        Assert.Equal("blocked", (string?)report["status"]);
        Assert.Equal("PRECONDITION_FAILED", Code(report));
    }

    [Theory]
    [InlineData("""{"fix_answer":"MAYBE"}""", "VALIDATION_ERROR")]
    [InlineData("""{"fix_answer":"Y; QUIT"}""", "INJECTION_REJECTED")]
    [InlineData("""{"fix_answer":"Y\nQUIT"}""", "INJECTION_REJECTED")]
    [InlineData("""{"fix_answer":"Y","save":"1"}""", "UNKNOWN_ARG")]
    public async Task A_bad_slot_is_blocked_before_anything_runs(string slots, string code)
    {
        var console = new Console();
        var report = await Run(Audit, console, Json.ParseObject(slots));
        Assert.Equal("blocked", (string?)report["status"]);
        Assert.Equal(code, Code(report));
        Assert.Equal(code, (string?)report["result"]!["error"]!["code"]);
        Assert.Null(console.Played);
    }

    [Fact]
    public async Task A_slot_without_default_must_be_given()
    {
        var report = await Run(Rect, new(), new() { ["rows"] = 3 });
        Assert.Equal("MISSING_ARG", Code(report));
        Assert.Equal("cols", (string?)report["error"]!["details"]!["slot"]);
    }

    [Theory]
    [InlineData("""{"dwg":"a.dwg"}""", "missing required args: template_id")]
    [InlineData("""{"template_id":"maintenance.drawing.audit"}""", "missing required args: dwg")]
    [InlineData("""{"template_id":"maintenance.drawing.audit","dwg":"a.dwg","slots":"Y"}""", "slots must be an object, got String")]
    public async Task A_wrong_call_is_refused(string given, string error)
    {
        var answer = await Envelope(Json.ParseObject(given), new());
        Assert.False((bool)answer["ok"]!);
        Assert.Equal(error, (string?)answer["error"]);
    }

    [Fact]
    public async Task The_drawing_may_be_given_as_dwg_path()
    {
        var answer = await Envelope(new() { ["template_id"] = Audit, ["dwg_path"] = drawing }, new(Data("audit_y.console.txt")));
        Assert.Equal("ok", (string?)answer["result"]!["status"]);
    }

    [Theory]
    [InlineData("""{"write_mode":{"default":"write_original","allowed":["write_original"]},"command_sequence":[]}""")]
    [InlineData("""{"write_mode":{"default":"read","allowed":["read"]},"command_sequence":[{"literal":"A\nQUIT"}]}""")]
    [InlineData("""{"write_mode":{"default":"read","allowed":["read"]},"command_sequence":[{"slot":"ghost"}]}""")]
    [InlineData("""{"write_mode":{"default":"read","allowed":["read"]},"command_sequence":[],"slots":{"a":{"type":"text"}}}""")]
    [InlineData("""{"write_mode":{"default":"read","allowed":["read"]},"command_sequence":[],"postconditions":[{"kind":"hope"}]}""")]
    [InlineData("not json")]
    public async Task A_bad_definition_stops_every_template(string definition)
    {
        var text = definition.StartsWith('{') ? """{"template_id":"evil",""" + definition[1..] : definition;
        File.WriteAllText(Path.Combine(root, "config", "command_templates", "evil.json"), text);
        var report = await Run(Audit, new());
        Assert.Equal("error", (string?)report["status"]);
        Assert.Equal("INVALID_TEMPLATE_REGISTRY", Code(report));
    }

    [Fact]
    public void Every_definition_loads_under_its_own_name()
    {
        var files = Directory.GetFiles(Repository.At("config", "command_templates"), "*.json");
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.Equal(Path.GetFileNameWithoutExtension(f), Definition(Path.GetFileNameWithoutExtension(f)).Id));
    }

    [Fact]
    public void Slots_are_answered_as_the_python_engine_answered_them()
    {
        foreach (var line in Data("python_slots.jsonl").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var row = Json.ParseObject(line);
            string? code = null;
            IReadOnlyList<string> tokens = [];
            try { tokens = Definition((string)row["template"]!).Render(row["slots"]!.AsObject(), () => "").Tokens; }
            catch (TemplateRefusal e) { code = e.Code; }
            if (row["tokens"] is JsonArray expected) Assert.True(code is null && expected.Select(t => (string)t!).SequenceEqual(tokens), $"{line} gave {code} {string.Join('|', tokens)}");
            else Assert.True(code == (string)row["code"]! || ((string)row["code"]! == "VALIDATION_ERROR" && code == "INJECTION_REJECTED"), $"{line} gave {code ?? string.Join('|', tokens)}");
        }
    }

    [Theory]
    [InlineData("rows", "true")]
    [InlineData("rows", "2.7")]
    [InlineData("rows", "\"1_000\"")]
    [InlineData("rows", "\"５\"")]
    [InlineData("rows", "\"5\\n\"")]
    [InlineData("rows", "\"5\\u0000\"")]
    [InlineData("row_spacing", "false")]
    public void Values_that_python_quietly_changed_are_refused(string slot, string value)
    {
        var slots = Box.DeepClone().AsObject();
        slots[slot] = Json.Parse(value);
        Assert.Throws<TemplateRefusal>(() => Definition(Rect).Render(slots, () => ""));
    }

    [Fact]
    public void Only_the_engine_names_the_file_RECOVER_opens()
    {
        var recover = Definition("maintenance.drawing.recover");
        Assert.Equal(["_RECOVER", "\"C:/runs/a b/c.dwg\""], recover.Render([], () => @"C:\runs\a b\c.dwg").Tokens);
        Assert.Equal("VALIDATION_ERROR", Assert.Throws<TemplateRefusal>(() => recover.Render(new() { ["recover_target_path"] = "C:/other.dwg" }, () => "")).Code);
        Assert.Equal("INJECTION_REJECTED", Assert.Throws<TemplateRefusal>(() => recover.Render([], () => "C:/a\"b.dwg")).Code);
    }

    sealed class Console(string? log = null, int? exit = 0, Action? then = null, Exception? fail = null) : IEngine
    {
        public Script? Played { get; private set; }

        public Task<Answer> Run(Order order, CancellationToken stop) => throw new InvalidOperationException("templates play scripts");

        public Task<Played> Play(Script script, CancellationToken stop)
        {
            Played = script;
            if (fail is not null) throw fail;
            then?.Invoke();
            var mark = Regex.Match(script.Lines[1], "AMCP[0-9a-f]{8}").Value;
            return Task.FromResult(new Played(exit, (log ?? "").Replace("{MARK}", mark), 1));
        }
    }
}

[Trait("needs", "autocad")]
public sealed class TemplatesLiveTests
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    readonly string root = Scratch.New("templates-live");

    Services Live()
    {
        TemplatesTests.CopyDefinitions(root);
        foreach (var year in Directory.GetDirectories(Repository.At("prebuilt")))
            Directory.CreateDirectory(Path.Combine(root, "prebuilt", Path.GetFileName(year)));
        var home = new Home(root, Path.Combine(root, "local"));
        try { _ = home.Autocad; }
        catch (EngineFailure e) { Assert.Skip(e.Message); }
        return new(home, new Consoles(home));
    }

    static async Task<JsonObject> Run(Services services, string id, string dwg, string slots = "{}") =>
        (await Server.Envelope("cad.run_command_template", new() { ["template_id"] = id, ["dwg"] = dwg, ["slots"] = Json.Parse(slots) }, services, Stop))["result"]!.AsObject();


    [Fact]
    public async Task An_array_made_by_one_template_is_taken_apart_by_another()
    {
        var services = Live();
        var made = await Run(services, "define.arrayrect", Repository.At("tests", "fixtures", "native_sample.dwg"), """{"rows":3,"cols":2,"row_spacing":5,"col_spacing":5}""");
        Assert.True((string?)made["status"] == "ok", made.ToJsonString());
        var taken = await Run(services, "edit.assocarray.explode", (string)made["staged_copy"]!);
        Assert.True((string?)taken["status"] == "ok", taken.ToJsonString());
        var count = taken["result"]!["result"]!["postconditions"]![0]!;
        Assert.Equal(5, (long)count["after"]! - (long)count["before"]!);
    }

    [Fact]
    public async Task An_empty_drawing_is_audited_but_cannot_be_arrayed()
    {
        var services = Live();
        var blank = Repository.At("tests", "fixtures", "blank_seed.dwg");
        var audited = await Run(services, "maintenance.drawing.audit", blank);
        Assert.True((string?)audited["status"] == "ok", audited.ToJsonString());
        var arrayed = await Run(services, "define.arraypolar", blank, """{"item_count":6}""");
        Assert.Equal("partial", (string?)arrayed["status"]);
        Assert.Equal("UNKNOWN_COMMAND", (string?)arrayed["error"]!["code"]);
    }
}
