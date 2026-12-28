using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public abstract class ConsoleBench
{
    protected static readonly CancellationToken Stop = TestContext.Current.CancellationToken;
    static readonly JsonObject Line = new() { ["start"] = new JsonArray(0, 0), ["end"] = new JsonArray(5, 5) };
    protected readonly string folder = Scratch.New("consoles");

    protected static Home Repository
    {
        get
        {
            var home = Home.Find();
            try { _ = home.Autocad.Engine.Version; }
            catch (EngineFailure e) { Assert.Skip(e.Message); }
            return home;
        }
    }

    protected Home Here(string? root = null) => new(root ?? Repository.Root, folder);

    protected string Drawing(string name = "도면 하나.dwg")
    {
        var path = Path.Combine(folder, name);
        FileCopy.ByReading(Path.Combine(AppContext.BaseDirectory, "data", "blank.dwg"), path);
        return path;
    }

    protected const int AboutAMinute = 60_000;

    protected static Order Draw(string drawing, int times = 1, string? to = null) => new(drawing, [.. Enumerable.Repeat(new Step("write.entity.line", Line), times)], to);

    protected static string Fixture(string name) => Path.Combine(Repository.Root, "tests", "fixtures", name);

    protected static string Walls
    {
        get
        {
            var drawing = Path.Combine(Repository.Autocad.At.Folder, "Sample", "Sample Drawings", "Furniture Plan.dwg");
            Assert.SkipUnless(File.Exists(drawing), $"this AutoCAD has no {drawing}");
            return drawing;
        }
    }

    protected static async Task<IEnumerable<JsonNode>> Parts(Consoles consoles, string drawing) =>
        Parts((await consoles.Run(new Order(drawing, [new("inspect.database.graph")]) { Limit = TimeSpan.FromMinutes(1) }, Stop)).Body["steps"]![0]!["result"]!);

    protected static IEnumerable<JsonNode> Parts(JsonNode graph) =>
        graph["block_definitions"]!.AsArray().SelectMany(block => block!["def_entities"]!.AsArray()).Concat(graph["entities"]!.AsArray()).Select(part => part!);
}

[Trait("needs", "autocad")]
public sealed class ConsolesTests : ConsoleBench
{
    [Fact]
    public async Task A_second_order_uses_the_console_of_the_first()
    {
        var consoles = new Consoles(Here());
        var drawing = Drawing();
        var first = await consoles.Run(Draw(drawing), Stop);
        var second = await consoles.Run(Draw(drawing), Stop);
        Assert.True(first.Ok && second.Ok);
        Assert.Equal(first.Console, second.Console);
        Assert.True(second.Milliseconds < 1000, $"{second.Milliseconds} ms");
    }

    [Fact]
    public async Task Fonts_beside_a_drawing_count_for_that_drawing_only()
    {
        var home = Here();
        var consoles = new Consoles(home, seats: 1);
        var made = Path.Combine(folder, "made.dwg");
        var answer = await consoles.Run(new(Drawing(),
        [
            new("write.textstyle.create", new JsonObject { ["name"] = "STANDARD", ["font_file"] = "beside.shx" }),
            new("write.entity.text", new JsonObject { ["position"] = new JsonArray(0, 0), ["text"] = "HELLO WORLD", ["height"] = 10 })
        ], made), Stop);
        Assert.True(answer.Ok, answer.Body.ToJsonString());
        var text = (string)answer.Body["steps"]![1]!["result"]!["handle"]!;

        var widths = new List<double>();
        foreach (var font in new[] { null, "gothice.shx", "monotxt.shx", null, "gothice.shx" }) widths.Add(await Width(font));
        Assert.Equal((widths[0], widths[1]), (widths[3], widths[4]));
        Assert.Equal(3, widths.Distinct().Count());

        async Task<double> Width(string? font)
        {
            var at = Path.Combine(folder, font ?? "none");
            var drawing = Path.Combine(at, "a.dwg");
            if (Directory.CreateDirectory(at) is var made_ && !File.Exists(drawing))
            {
                FileCopy.ByReading(made, drawing);
                if (font is not null) FileCopy.ByReading(Path.Combine(home.Autocad.At.Folder, "Fonts", font), Path.Combine(at, "beside.shx"));
            }
            var read = await consoles.Run(new(drawing, [new("inspect.entity.geomextents", new JsonObject { ["handle"] = text })]), Stop);
            Assert.True(read.Ok, read.Body.ToJsonString());
            return (double)read.Body["steps"]![0]!["result"]!["max"]![0]!;
        }
    }

    [Fact]
    public async Task A_saved_drawing_is_new_and_the_original_stays()
    {
        var drawing = Drawing();
        var before = File.ReadAllBytes(drawing);
        var made = Path.Combine(folder, "새 도면.dwg");
        var consoles = new Consoles(Here());
        Assert.True((await consoles.Run(Draw(drawing, to: made), Stop)).Ok);
        var again = await consoles.Run(Draw(drawing, to: made), Stop);
        Assert.Equal("OUTPUT_EXISTS", (string?)again.Body["error_code"]);
        Assert.Equal(2, (int)(await consoles.Run(Draw(made), Stop)).Body["steps"]![0]!["result"]!["modelspace_entities_after"]!);
        Assert.Equal(before, File.ReadAllBytes(drawing));
    }

    [Fact]
    public async Task Orders_share_no_more_consoles_than_allowed()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 2);
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => consoles.Run(Draw(drawing, 200), Stop)));
        Assert.All(answers, a => Assert.True(a.Ok));
        Assert.InRange(answers.Select(a => a.Console).Distinct().Count(), 1, 2);
    }

    [Fact]
    public async Task An_order_that_needs_a_document_gets_a_console_of_its_own()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 1);
        await consoles.Run(Draw(drawing), Stop);
        foreach (var known in (bool[])[true, false])
        {
            var open = await consoles.Run(new Order(drawing, [new("automate.com.lock_document")]) { AsDocument = known }, Stop);
            Assert.True(open.Ok, open.Body.ToJsonString());
            Assert.Contains("document", open.Console);
        }
    }

    [Fact]
    public async Task An_order_goes_only_to_the_console_that_opened_its_drawing()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 1);
        var order = new Order(drawing, [new("automate.com.lock_document")]) { AsDocument = true, Limit = TimeSpan.FromSeconds(30) };
        var first = await consoles.Run(order, Stop);
        using var tenth = new NamedPipeServerStream(first.Console + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var asked = tenth.WaitForConnectionAsync(Stop);
        Assert.Equal(first.Console, (await consoles.Run(order, Stop)).Console);
        Assert.False(asked.IsCompleted);
    }

    [Fact]
    public async Task An_order_whose_client_has_gone_saves_nothing()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 1);
        var ready = await consoles.Run(Draw(drawing), Stop);
        var (draft, made) = (Path.Combine(folder, "~draft.dwg"), Path.Combine(folder, "made.dwg"));
        using (var client = new NamedPipeClientStream(".", ready.Console, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await client.ConnectAsync(Stop);
            await client.WriteAsync(Encoding.UTF8.GetBytes(new JsonObject { ["drawing"] = drawing, ["steps"] = new JsonArray(), ["save_as"] = made, ["draft"] = draft }.ToJsonString() + "\n"), Stop);
        }
        Assert.Equal(ready.Console, (await consoles.Run(Draw(drawing), Stop)).Console);
        Assert.Equal([drawing], Directory.GetFiles(folder, "*.dwg"));
    }

    [Theory]
    [InlineData(false, 600)]
    [InlineData(true, 1)]
    public async Task A_console_that_nobody_waits_for_or_that_is_late_ends_itself(bool stays, int seconds)
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 1);
        var ready = await consoles.Run(Draw(drawing), Stop);
        using var process = Process.GetProcessById(ready.Process);
        using var client = new NamedPipeClientStream(".", ready.Console, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(Stop);
        var steps = new JsonArray([.. Draw(drawing, AboutAMinute).Steps.Select(s => new JsonObject { ["operation"] = s.Operation, ["args"] = s.Args!.DeepClone() })]);
        await client.WriteAsync(Encoding.UTF8.GetBytes(new JsonObject { ["drawing"] = drawing, ["steps"] = steps, ["seconds"] = seconds }.ToJsonString() + "\n"), Stop);
        if (!stays) client.Dispose();
        await process.WaitForExitAsync(Stop).WaitAsync(TimeSpan.FromSeconds(30), Stop);
        Assert.True((await consoles.Run(Draw(drawing), Stop)).Ok);
    }

    [Fact]
    public async Task An_order_that_finds_every_console_busy_does_not_blame_autocad()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 1);
        await consoles.Run(Draw(drawing), Stop);
        var (order, begun) = (Draw(drawing, AboutAMinute / 10), Path.Combine(folder, "begun.json"));
        var running = consoles.Run(order with { Steps = [order.Steps[0] with { Answer = begun }, .. order.Steps.Skip(1)] }, Stop);
        while (!File.Exists(begun)) await Task.Delay(10, Stop);
        var failure = await Assert.ThrowsAsync<EngineFailure>(() => consoles.Run(Draw(drawing) with { Limit = TimeSpan.FromSeconds(1) }, Stop));
        Assert.Equal(("TIMEOUT", "no AutoCAD console was free within 1 s"), (failure.Code, failure.Message));
        Assert.True((await running).Ok);
    }

    [Theory]
    [InlineData(245)]
    [InlineData(257)]
    [InlineData(258)]
    [InlineData(300)]
    [InlineData(300, true)]
    public async Task A_drawing_is_saved_whatever_the_length_of_its_path(int length, bool asDocument = false)
    {
        var made = Path.Combine(folder, new string('a', length - folder.Length - 7), "b.dwg");
        Directory.CreateDirectory(Path.GetDirectoryName(made)!);
        var saved = await new Consoles(Here()).Run(Draw(Drawing(), to: made) with { AsDocument = asDocument }, Stop);
        Assert.True(saved.Ok, saved.Body.ToJsonString());
        Assert.Equal(length, made.Length);
        Assert.Equal([made], Directory.GetFiles(Path.GetDirectoryName(made)!));
    }

    [Fact]
    public async Task A_path_autocad_cannot_open_is_never_answered_from_an_empty_drawing()
    {
        var consoles = new Consoles(Here());
        var drawing = Drawing(new string('a', 220) + ".dwg");
        Assert.True((await consoles.Run(Draw(drawing), Stop)).Ok);
        foreach (var act in (Func<Task>[])[() => consoles.Run(new Order(drawing, [new("select.ssget.preview")]) { AsDocument = true }, Stop), () => consoles.Play(new Script(drawing, ["QUIT"]), Stop)])
            Assert.Equal("DRAWING_NOT_OPENED", (await Assert.ThrowsAsync<EngineFailure>(act)).Code);
    }

    [Fact]
    public async Task A_missing_drawing_starts_nothing()
    {
        var failure = await Assert.ThrowsAsync<EngineFailure>(() => new Consoles(Here()).Run(Draw(Path.Combine(folder, "없음.dwg")), Stop));
        Assert.Equal("DRAWING_NOT_FOUND", failure.Code);
        Assert.False(Directory.Exists(Path.Combine(folder, "consoles")));
    }
}

[Trait("needs", "autocad")]
public sealed class ConsoleEndsTests : ConsoleBench
{
    [Fact]
    public async Task A_console_that_dies_is_replaced_once()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here());
        var first = await consoles.Run(Draw(drawing), Stop);
        var running = consoles.Run(Draw(drawing, 20_000), Stop);
        await Task.Delay(300, Stop);
        using (var process = Process.GetProcessById(first.Process)) process.Kill();
        var answer = await running;
        Assert.True(answer.Ok);
        Assert.NotEqual(first.Process, answer.Process);
        Assert.Equal($"[\"{Answer.Restarted}\"]", answer.Body[Answer.Warnings]?.ToJsonString());
    }

    [Fact]
    public async Task Drawings_with_walls_that_attach_each_other_are_the_same_in_a_console_that_has_never_seen_walls()
    {
        foreach (var (from, to) in ((string, string)[])[(Fixture("membership_xref.dwg"), "ring.dwg"), (Fixture("membership_ring.dwg"), "membership_part.dwg"), (Fixture("membership_xref.dwg"), "membership_xref.dwg"), (Walls, "membership_walls.dwg")])
            FileCopy.ByReading(from, Path.Combine(folder, to));
        var consoles = new Consoles(Here(), seats: 1);
        async Task<string[]> Boxes(string name)
        {
            var body = (await consoles.Run(new Order(Path.Combine(folder, name), [new("inspect.database.graph")]) { Limit = TimeSpan.FromMinutes(1) }, Stop)).Body;
            Assert.Null(body[Answer.Warnings]);
            return [.. body["steps"]![0]!["result"]!["block_definitions"]!.AsArray().SelectMany(b => b!["def_entities"]!.AsArray())
                .Where(e => (string)e!["dxf_name"]! == "AecDbWall").Select(e => e!["bbox"]!.ToJsonString()).Order()];
        }
        var found = await Boxes("ring.dwg");
        Assert.NotEmpty(found);
        Assert.Equal(await Boxes("membership_walls.dwg"), found);
        Assert.Equal(await Boxes("ring.dwg"), found);
    }

    [Theory]
    [InlineData("Floor Plan.dwg")]
    [InlineData("Furniture Plan.dwg")]
    public async Task The_railings_of_an_architectural_drawing_come_in_whole(string name)
    {
        var consoles = new Consoles(Here(), seats: 4);
        var plan = Path.Combine(Path.GetDirectoryName(Walls)!, name);
        var order = new Order(Drawing(), [new("transform.database.insert_block", new JsonObject { ["name"] = "plan", ["path"] = plan })]);
        var railings = await Railings(plan);
        Assert.NotEmpty(railings);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
        {
            var saved = Path.Combine(folder, $"{i}.dwg");
            var answer = await consoles.Run(order with { SaveAs = saved }, Stop);
            Assert.Equal((true, null), (answer.Ok, answer.Body[Answer.Warnings]?.ToJsonString()));
            var brought = await Railings(saved);
            Assert.Equal(railings.Length, brought.Length);
            Assert.All(railings, railing => Assert.Contains(brought, other => AreAlike(railing, other)));
            Assert.All(brought, railing => Assert.Contains(railings, other => AreAlike(railing, other)));
        }));

        static bool AreAlike(double[] one, double[] other) => one.Zip(other).All(at => Math.Abs(at.First - at.Second) < 1e-6);

        async Task<double[][]> Railings(string drawing) =>
            [.. (await Parts(consoles, drawing)).Where(part => (string)part["dxf_name"]! == "AecDbRailing").Select(part => part["bbox"]!.AsArray().Select(at => (double)at!).ToArray())];
    }

    [Theory]
    [InlineData("Floor Plan.dwg")]
    [InlineData("Furniture Plan.dwg")]
    public async Task An_architectural_drawing_in_inches_keeps_its_places_in_an_open_drawing_in_millimetres(string name)
    {
        var consoles = new Consoles(Here());
        var plan = Path.Combine(Path.GetDirectoryName(Walls)!, name);
        var saved = Path.Combine(folder, "both.dwg");
        var answer = await consoles.Run(new Order(Fixture("native_sample.dwg"), [new("doc.current"), new("transform.database.insert_block", new JsonObject { ["name"] = "plan", ["path"] = plan })], saved), Stop);
        Assert.Equal((true, null), (answer.Ok, answer.Body[Answer.Warnings]?.ToJsonString()));
        var brought = (await Placed(saved)).ToLookup(part => part.Kind, part => part.Place);
        Assert.All(await Placed(plan), part => Assert.Contains(brought[part.Kind], place => part.Place.Zip(place).All(at => Math.Abs(at.First - at.Second) < 1e-6)));

        async Task<(string Kind, double[] Place)[]> Placed(string drawing) =>
            [.. from part in await Parts(consoles, drawing)
                let kind = (string)part["dxf_name"]!
                let place = part[kind == "AcDbBlockReference" ? "definition_to_owner_transform" : "bbox"]
                where place is not null && (string?)part["space"] is not "paper"
                select (kind, place.AsArray().Select(at => (double)at!).ToArray())];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_drawing_in_millimetres_with_architectural_units_keeps_its_size_in_one_in_inches_in_a_new_console(bool asDocument)
    {
        var consoles = new Consoles(Here());
        var (source, open, saved) = (Path.Combine(Repository.Root, "tests", "AutocadMcp.Tests", "data", "insert", "architectural_units.dwg"), Path.Combine(folder, "inches.dwg"), Path.Combine(folder, "both.dwg"));
        FileCopy.ByReading(Fixture("blank_seed.dwg"), open);
        var answer = await consoles.Run(new Order(open, [new("transform.database.insert_block", new JsonObject { ["name"] = "plan", ["path"] = source })], saved) { AsDocument = asDocument }, Stop);
        Assert.Equal((true, null), (answer.Ok, answer.Body[Answer.Warnings]?.ToJsonString()));
        Assert.Equal("[0,0,0,1000,250,0]", Assert.Single(await Parts(consoles, saved), part => (string)part["dxf_name"]! == "AcDbLine")["bbox"]!.ToJsonString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_curtain_walls_of_an_architectural_drawing_are_drawn_as_in_it_where_it_comes_in(bool asDocument)
    {
        var consoles = new Consoles(Here());
        var plan = Path.Combine(Path.GetDirectoryName(Walls)!, "Stairs Roof Plan.dwg");
        var saved = Path.Combine(folder, "both.dwg");
        var answer = await consoles.Run(new Order(Drawing(), [new("transform.database.insert_block", new JsonObject { ["name"] = "plan", ["path"] = plan })], saved) { AsDocument = asDocument }, Stop);
        Assert.Equal((true, null), (answer.Ok, answer.Body[Answer.Warnings]?.ToJsonString()));
        var units = await Units(plan);
        Assert.NotEmpty(units);
        Assert.Equal(units, await Units(saved));

        async Task<string[]> Units(string drawing) =>
            [.. (await Parts(consoles, drawing)).Where(part => (string)part["dxf_name"]! == "AecDbCurtainWallUnit" && part["bbox"] is not null)
                .Select(part => string.Join(' ', part["bbox"]!.AsArray().Select(at => $"{Math.Round((double)at!, 4) + 0.0:0.####}"))).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task Every_kind_of_architectural_object_tells_its_properties()
    {
        var consoles = new Consoles(Here());
        var plan = Path.Combine(Path.GetDirectoryName(Walls)!, "Floor Plan.dwg");
        var kinds = (await Parts(consoles, plan)).Where(part => ((string)part["dxf_name"]!).StartsWith("Aec")).DistinctBy(part => (string)part["dxf_name"]!).Select(part => (string)part["handle"]!).ToArray();
        Assert.Equal(15, kinds.Length);
        var answer = await consoles.Run(new Order(plan, [.. kinds.Select(handle => new Step("inspect.entity.properties", new JsonObject { ["handle"] = handle }))]), Stop);
        Assert.Equal((true, null), (answer.Ok, answer.Body[Answer.Warnings]?.ToJsonString()));
        Assert.All(answer.Body["steps"]!.AsArray(), step => Assert.Contains(step!["result"]!["properties"]!.AsArray(), property => (string)property!["name"]! == "StyleId" && property["value_string"] is not null));
    }

    [Fact]
    public async Task The_seat_of_a_console_that_still_reads_its_script_is_not_taken()
    {
        var script = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "consoles", "1")).FullName, "start.scr");
        using var ending = new FileStream(script, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        var answer = await new Consoles(Here(), seats: 2).Run(Draw(Drawing()), Stop);
        Assert.Equal((true, "2"), (answer.Ok, answer.Console?.Split('.')[^1]));
    }

    [Fact]
    public async Task An_order_past_its_limit_closes_its_console()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here());
        await consoles.Run(Draw(drawing), Stop);
        var failure = await Assert.ThrowsAsync<EngineFailure>(() => consoles.Run(Draw(drawing, AboutAMinute) with { Limit = TimeSpan.FromSeconds(1) }, Stop));
        Assert.Equal("TIMEOUT", failure.Code);
        Assert.True((await consoles.Run(Draw(drawing), Stop)).Ok);
    }

    [Fact]
    public async Task A_step_that_never_ends_leaves_no_answer_file()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here());
        await consoles.Run(Draw(drawing), Stop);
        string[] files = [.. "123".Select(n => Path.Combine(folder, $"답 {n}.json"))];
        var endless = JsonNode.Parse("""{"center":[0,0,0],"major_axis":[10,0,0],"radius_ratio":0.5,"start_angle":0,"end_angle":1e15}""");
        var line = Draw(drawing).Steps[0];
        Step[] steps = [line, new("write.entity.ellipse", endless), line];
        var order = new Order(drawing, [.. steps.Zip(files, (step, file) => step with { Answer = file })]) { Limit = TimeSpan.FromSeconds(2) };
        Assert.Equal("TIMEOUT", (await Assert.ThrowsAsync<EngineFailure>(() => consoles.Run(order, Stop))).Code);
        Assert.Equal([true, false, false], files.Select(File.Exists));
        Assert.True(NativeResult.Finished(files[0]));
    }

    [Fact]
    public async Task A_document_that_ran_out_of_time_gives_its_seat_back()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 1);
        var late = new Order(drawing, [new("automate.com.lock_document")]) { AsDocument = true, Limit = TimeSpan.FromMilliseconds(500) };
        Assert.Equal("TIMEOUT", (await Assert.ThrowsAsync<EngineFailure>(() => consoles.Run(late, Stop))).Code);
        Assert.True((await consoles.Run(Draw(drawing) with { Limit = TimeSpan.FromMinutes(1) }, Stop)).Ok);
    }

    [Theory]
    [InlineData("blank_seed.dwg")]
    [InlineData("membership_xref.dwg")]
    public async Task An_idle_console_ends_and_gives_its_seat_back(string read)
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here(), seats: 1, rest: TimeSpan.FromSeconds(1));
        var first = await consoles.Run(new Order(Fixture(read), [new("inspect.database.graph")]), Stop);
        using (var process = Process.GetProcessById(first.Process))
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(limit.Token);
            Assert.Equal(0, process.ExitCode);
        }
        var second = await consoles.Run(Draw(drawing), Stop);
        Assert.True(second.Ok);
        Assert.Equal(first.Console, second.Console);
    }

    [Fact]
    public async Task A_console_of_another_engine_gives_way()
    {
        var drawing = Drawing();
        var year = Here().Autocad.Engine.Year;
        var other = Directory.CreateDirectory(Path.Combine(folder, "other", "prebuilt", year)).FullName;
        foreach (var file in Directory.GetFiles(Path.Combine(Repository.Root, "prebuilt", year))) FileCopy.ByReading(file, Path.Combine(other, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(other, "another.txt"), "");
        Assert.True((await new Consoles(Here(), seats: 1).Run(Draw(drawing), Stop)).Ok);
        Assert.True((await new Consoles(Here(Path.Combine(folder, "other")), seats: 1).Run(Draw(drawing), Stop)).Ok);
    }
}

[Trait("needs", "autocad")]
public sealed class ScriptTests : ConsoleBench
{
    [Fact]
    public async Task A_script_runs_on_the_drawing_and_its_output_comes_back()
    {
        var drawing = Drawing();
        var before = File.ReadAllBytes(drawing);
        var played = await new Consoles(Here()).Play(new Script(drawing, ["(princ (strcat \"\\n도면=\" (getvar \"DWGNAME\")))", "_.LINE", "0,0", "5,5", "", "QUIT", "Y"]), Stop);
        Assert.Equal(0, played.ExitCode);
        Assert.Contains("도면=도면 하나.dwg", played.Output);
        Assert.Equal(before, File.ReadAllBytes(drawing));
    }

    [Fact]
    public async Task A_script_that_writes_saves_its_drawing()
    {
        var drawing = Drawing();
        var consoles = new Consoles(Here());
        var played = await consoles.Play(new Script(drawing, ["_.LINE", "0,0", "5,5", "", "_.QSAVE", "QUIT"]) { Writes = true }, Stop);
        Assert.Equal(0, played.ExitCode);
        Assert.Equal(2, (int)(await consoles.Run(Draw(drawing), Stop)).Body["steps"]![0]!["result"]!["modelspace_entities_after"]!);
    }

    [Fact]
    public async Task A_script_waits_until_the_drawing_nobody_else_can_change_has_been_looked_at()
    {
        var drawing = Drawing();
        var opened = "";
        var played = await new Consoles(Here()).Play(new Script(drawing, ["_.LINE", "0,0", "5,5", "", "_.QSAVE", "QUIT"]) { Writes = true, Opened = Look }, Stop);
        Assert.Equal((0, Digest.OfFile(Path.Combine(AppContext.BaseDirectory, "data", "blank.dwg"))), (played.ExitCode, opened));
        Assert.NotEqual(opened, Digest.OfFile(drawing));

        void Look()
        {
            Thread.Sleep(500);
            opened = Digest.OfFile(drawing);
            Assert.Throws<IOException>(() => File.WriteAllText(drawing, "somebody else"));
        }
    }

    [Fact]
    public async Task A_script_whose_drawing_was_refused_never_starts()
    {
        var drawing = Drawing();
        var before = File.ReadAllBytes(drawing);
        var refused = new EngineFailure("ORIGINAL_NOT_REPLACED", "no backup");
        var consoles = new Consoles(Here(), seats: 1);
        Assert.Same(refused, await Assert.ThrowsAsync<EngineFailure>(() => consoles.Play(new Script(drawing, ["_.LINE", "0,0", "5,5", "", "_.QSAVE", "QUIT"]) { Writes = true, Opened = () => throw refused }, Stop)));
        Assert.Equal(before, File.ReadAllBytes(drawing));
        Assert.True((await consoles.Run(Draw(drawing), Stop)).Ok);
    }

    [Fact]
    public async Task Every_command_without_its_settings_says_why_and_AutoCAD_goes_on()
    {
        const string WaitsForAClient = "CADAGENT_PUMP";
        var home = Here();
        var folder = home.Autocad.Engine.Unpack(home.Local).Replace('\\', '/');
        var engine = $"{folder}/{EngineFiles.Name}";
        var commands = Commands(engine).Where(name => name != WaitsForAClient).ToArray();
        var played = await new Consoles(home).Play(new Script(Drawing(), [$"(setvar \"TRUSTEDPATHS\" \"{folder}\")", $"(command \"_.NETLOAD\" \"{engine}\")", .. commands, "(princ (strcat \"\\nalive \" (itoa 7)))", "QUIT", "Y"]), Stop);
        Assert.True(played.ExitCode == 0, played.Output);
        Assert.Contains("alive 7", played.Output);
        foreach (var command in (string[])["AUTOCAD_MCP_JOB", "AUTOCAD_MCP_SERVE", "CADAGENT_STATUS"]) Assert.Contains($"\n{command}: ", played.Output);

        static string[] Commands(string engine)
        {
            using var file = new PEReader(File.OpenRead(engine));
            var data = file.GetMetadataReader();
            return [.. data.CustomAttributes.Select(data.GetCustomAttribute).Where(a => a.Constructor.Kind == HandleKind.MemberReference)
                .Where(a => data.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent is { Kind: HandleKind.TypeReference } type && data.GetString(data.GetTypeReference((TypeReferenceHandle)type).Name) == "CommandMethodAttribute")
                .Select(a =>
                {
                    var value = data.GetBlobReader(a.Value);
                    value.ReadUInt16();
                    return value.ReadSerializedString()!;
                })];
        }
    }

    [Fact]
    public async Task What_a_console_starts_is_never_on_the_screen_and_ends_with_it()
    {
        const string Window = "winver";
        var before = Process.GetProcessesByName(Window).Select(p => p.Id).ToHashSet();
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var playing = new Consoles(Here()).Play(new Script(Drawing(),
            ["(vl-load-com)", $"(vlax-invoke (vlax-create-object \"WScript.Shell\") 'Run \"{Window}.exe\")", "(while T (setq a 1))"]), enough.Token);
        Process? started = null;
        var seen = false;
        while (!playing.IsCompleted)
        {
            if (started is null && (started = Process.GetProcessesByName(Window).FirstOrDefault(p => !before.Contains(p.Id))) is not null) enough.CancelAfter(TimeSpan.FromSeconds(3));
            started?.Refresh();
            seen |= started is { HasExited: false } && started.MainWindowHandle != 0;
            await Task.Delay(20, Stop);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => playing);
        Assert.NotNull(started);
        Assert.False(seen);
        Assert.True(started.WaitForExit(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task A_script_past_its_limit_is_ended()
    {
        var played = await new Consoles(Here()).Play(new Script(Drawing(), ["(while T (setq a 1))"]) { Limit = TimeSpan.FromSeconds(8) }, Stop);
        Assert.True(played.TimedOut);
    }
}
