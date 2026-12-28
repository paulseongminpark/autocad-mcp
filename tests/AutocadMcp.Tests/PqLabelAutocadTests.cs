using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class PqLabelAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    const string Plain = "10C", OnLockedLayer = "10E", Legacy = "10F", Both = "110", Outside = "113", Arity = "114", Floor = "117", Door = "11D",
        InInner = "101", InMix = "105", OldInBlock = "10B", OldReference = "124", OuterA = "11F", OuterB = "120", MixB = "122", Direct = "126", Stale = "127", LockedReference = "128";

    static string Labels => Repository.At("tests", "fixtures", "pq_labels.dxf");

    static Step Pq(string operation, string args = "{}", params string[] handles)
    {
        var given = JsonNode.Parse(args)!.AsObject();
        if (handles.Length > 0) given["handles"] = new JsonArray([.. handles.Select(h => (JsonNode)h)]);
        return new($"pq_label.{operation}", given);
    }

    async Task<(JsonNode[] Results, string Saved)> Changed(params Step[] steps)
    {
        var saved = live.New("라벨");
        return ([.. (await live.Did(Labels, saved, steps))["steps"]!.AsArray().Select(s => s!["result"]!)], saved);
    }

    async Task<JsonNode> Read(string drawing, Step step) => (await live.Did(drawing, null, step))["steps"]![0]!["result"]!;

    async Task<string[]> Seen(string drawing, params string[] handles) =>
        [.. (await Read(drawing, Pq("inspect", handles: handles)))["objects"]!.AsArray().Select(o => $"{o!["handle"]} {o["class_id"]}/{o["class_kind"]}/{o["instance_id"]} {o["state"]} {o["effective_class"]}/{o["effective_kind"]}{((bool)o["derived"]! ? " derived" : "")}")];

    async Task<string[]> Issues(string drawing) =>
        [.. (await Read(drawing, Pq("validate")))["issues"]!.AsArray().GroupBy(i => ((string)i!["path"]!).Split(':', 2)[1]).Select(g => $"{g.Key[(g.Key.IndexOf('/') + 1)..]} {string.Join(" ", g.Select(i => (string)i!["code"]!).Order())}").Order(StringComparer.Ordinal)];

    async Task<Dictionary<string, string>> UserText(string drawing, string handle)
    {
        var read = await Read(drawing, LiveEngine.Make("inspect.entity.get_xdata", $$"""{"handle":"{{handle}}"}"""));
        return read["xdata"]!.AsArray().ToDictionary(b => ((string)b!["app"]!).ToUpperInvariant(), b => string.Concat(b!["rows"]!.AsArray().Select(r => (string)r!["value"]!.ToString() is var v && v is "{" or "}" ? v : $"{v}|")));
    }

    [Fact]
    public async Task Every_fault_of_a_stored_label_is_named() => Assert.Equal(
        [
            "10A XDATA_MISSING_CLASS_KIND", "10B XDATA_LEGACY_PRESENT XDATA_SCHEMA_VERSION", "10F XDATA_LEGACY_PRESENT", "110 XDATA_LEGACY_PRESENT XDATA_RHINO_LEGACY_CONFLICT", "111 XDATA_MISSING_SCHEMA",
            "112 MISSING_INSTANCE", "112 XDATA_CONFLICTING_KEY XDATA_DUPLICATE_KEY", "113 XDATA_VALUE_OUTSIDE_GROUP", "114 XDATA_EMPTY_KEY XDATA_INVALID_GROUP_ARITY XDATA_NON_STRING_VALUE", "115 UNKNOWN_CLASS_KIND",
            "115 XDATA_MISSING_CLASS_KIND XDATA_MISSING_SCHEMA XDATA_NESTED_GROUP XDATA_UNEXPECTED_CLOSE",
            "116 XDATA_DERIVED_ON_NON_BLOCK XDATA_EMPTY_CLASS XDATA_EMPTY_INSTANCE XDATA_MISSING_SCHEMA XDATA_ORPHAN_CLASS_KIND XDATA_ORPHAN_CLASS_SOURCE", "117 XDATA_STUFF_HAS_INSTANCE", "118 UNKNOWN_CLASS_KIND",
            "118 XDATA_DERIVED_ON_NON_BLOCK XDATA_INVALID_CLASS_ID XDATA_INVALID_CLASS_KIND XDATA_INVALID_CLASS_SOURCE XDATA_INVALID_INSTANCE_ID XDATA_SCHEMA_VERSION", "119 XDATA_INSTANCE_WITHOUT_CLASS",
            "11A XDATA_LEGACY_PRESENT XDATA_ODD_LEGACY_VALUES", "11B XDATA_ODD_LEGACY_VALUES", "11C MULTI_CLASS_INSTANCE", "11E MISSING_INSTANCE", "121/107 MISSING_INSTANCE", "122/107 MISSING_INSTANCE", "123 UNKNOWN_CLASS_KIND"
        ], await Issues(Labels));

    [Fact]
    public async Task A_class_is_counted_at_every_place_of_a_mixed_block_and_once_for_a_block_of_one_class()
    {
        var read = await Read(Labels, Pq("inventory"));
        Assert.Equal(
            [
                "A B UNKNOWN 1 1 0 1", "B STUFF 1 0 0 1", "BEAM THING 1 1 1 0", "col UNKNOWN 1 1 1 0", "DOOR THING 5 3 0 5", "FLOOR STUFF 1 1 0 1", "LEGACY STUFF 1 0 0 1", "NEST UNKNOWN 1 0 0 1", "OUT THING 1 1 0 1",
                "ROOM THING 1 1 1 0", "WALL STUFF 3 0 0 3", "WIN THING 2 1 0 2", "Y THING 1 0 0 1"
            ], read["rows"]!.AsArray().Select(r => string.Join(" ", ((string[])["class_id", "class_kind", "objects", "instances", "block_instances", "standalone_entities"]).Select(k => r![k]))));
        Assert.Equal((2, 0), ((int)read["mixed_or_incomplete_blocks"]!, (int)read["unresolved_paths"]!));
    }

    [Fact]
    public async Task A_class_given_to_one_placement_reaches_the_other_and_the_references_tell_it()
    {
        var (results, saved) = await Changed(Pq("class.set", """{"class_id":"DOOR","class_kind":"THING","allow_shared_definitions":true}""", OuterA, Stale));
        Assert.Equal((3, 2), ((int)results[0]["changed"]!, (int)results[0]["shared_definitions"]!));
        var seen = await Seen(saved, InInner, OuterA, OuterB, LockedReference, Stale, Direct, MixB);
        Assert.Equal(
            [$"{InInner} DOOR/THING/ Uniform DOOR/THING", .. ((string[])[OuterA, OuterB, LockedReference]).Select(h => $"{h} DOOR/THING/ Uniform DOOR/THING derived"), $"{Stale} DOOR/THING/keep Uniform DOOR/THING derived", $"{Direct} ROOM/THING/r1 Uniform ROOM/THING", $"{MixB} // Mixed /"], seen);
        var cleared = live.New("뗌");
        await live.Did(saved, cleared, Pq("class.clear", """{"allow_shared_definitions":true}""", OuterB, Direct));
        Assert.Equal([$"{OuterA} // Unlabeled /", $"{LockedReference} // Unlabeled /", $"{Stale} //keep Unlabeled /", $"{Direct} //r1 Unlabeled /"], await Seen(cleared, OuterA, LockedReference, Stale, Direct));
    }

    [Fact]
    public async Task A_drawing_opened_as_a_document_is_labelled_the_same()
    {
        Step[] steps = [Pq("class.set", """{"class_id":"DOOR","class_kind":"THING","allow_shared_definitions":true}""", OuterA), Pq("migrate"), Pq("inventory"), Pq("validate")];
        var (_, drawing) = await Changed(Pq("sync"));
        var opened = (await live.Did(new Order(drawing, steps, live.New("문서")) { AsDocument = true }))["steps"]!.AsArray().Select(s => s!["result"]!.ToJsonString());
        var read = (await live.Did(new Order(drawing, steps, live.New("옆"))))["steps"]!.AsArray().Select(s => s!["result"]!.ToJsonString());
        Assert.Equal(read, opened);
    }

    [Theory]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"THING"}""", OuterA, "SHARED_DEFINITION")]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"THING"}""", InMix, "SHARED_DEFINITION")]
    [InlineData("class.clear", "{}", OuterA, "SHARED_DEFINITION")]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"THING"}""", Legacy, "LABEL_EXISTS")]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"THING","allow_shared_definitions":true}""", MixB, "LABEL_EXISTS")]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"STUFF","overwrite":true}""", Door, "STUFF_HAS_NO_INSTANCE")]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"STUFF","overwrite":true,"allow_shared_definitions":true}""", MixB, "STUFF_HAS_NO_INSTANCE")]
    [InlineData("class.set", """{"class_id":"벽 하나","class_kind":"STUFF"}""", Plain, "INVALID_ARGUMENT")]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"wall"}""", Plain, "INVALID_ARGUMENT")]
    [InlineData("class.set", """{"class_id":"WALL","class_kind":"THING"}""", "FFFF", "ENTITY_NOT_FOUND")]
    [InlineData("class.set_kind", """{"class_id":"floor","class_kind":"STUFF"}""", null, "STUFF_HAS_NO_INSTANCE")]
    [InlineData("instance.set", """{"instance_id":""}""", Plain, "INVALID_ARGUMENT")]
    [InlineData("instance.set", """{"instance_id":"a"}""", Floor, "STUFF_HAS_NO_INSTANCE")]
    [InlineData("instance.new", "{}", Legacy, "STUFF_HAS_NO_INSTANCE")]
    [InlineData("instance.new", """{"handles":[]}""", null, "MISSING_ARG")]
    public async Task A_change_that_breaks_a_rule_of_the_labels_is_refused(string operation, string args, string? handle, string code)
    {
        var body = await live.Run(Labels, live.New("거절"), Pq(operation, args, handle is null ? [] : [handle]));
        Assert.Equal((code, null), ((string?)body["steps"]![0]!["error_code"], body["saved"]));
    }

    [Fact]
    public async Task Old_labels_move_to_the_user_text_of_Rhino_beside_what_was_there()
    {
        var (results, saved) = await Changed(Pq("migrate"));
        Assert.Equal(4, (int)results[0]["changed"]!);
        Assert.Equal(new() { ["RHINO"] = "{SCHEMA|1.1|}{CLASS_ID|LEGACY|}{CLASS_KIND|STUFF|}{NOTE|old note|}{CUSTOM|preserve-me|}" }, await UserText(saved, Legacy));
        Assert.Equal(new() { ["RHINO"] = "{SCHEMA|1.1|}{CLASS_ID|B|}{CLASS_KIND|STUFF|}{ZED|z|}{ALPHA|a|}" }, await UserText(saved, Both));
        Assert.Equal(new() { ["RHINO"] = "{SCHEMA|1.0|}{CLASS_ID|BEAM|}{CLASS_KIND|thing|}" }, await UserText(saved, OldInBlock));
        Assert.DoesNotContain(await Issues(saved), i => i.Contains("LEGACY_PRESENT"));
    }

    [Fact]
    public async Task A_label_leaves_the_other_data_of_Rhino_alone()
    {
        var (_, saved) = await Changed(Pq("class.set", """{"class_id":"WALL","class_kind":"THING","overwrite":true}""", Outside, Arity));
        Assert.Equal("{SCHEMA|1.1|}{CLASS_ID|WALL|}{CLASS_KIND|THING|}{INSTANCE_ID|i7|}loose|", (await UserText(saved, Outside))["RHINO"]);
        Assert.Equal("{SCHEMA|1.1|}{CLASS_ID|WALL|}{CLASS_KIND|THING|}{K|5|V|}{|V|}", (await UserText(saved, Arity))["RHINO"]);
    }

    [Fact]
    public async Task A_locked_layer_does_not_stop_a_change_of_labels()
    {
        var (results, saved) = await Changed(Pq("class.set", """{"class_id":"WALL","class_kind":"STUFF"}""", OnLockedLayer, Plain), Pq("class.set_kind", """{"class_id":"WALL","class_kind":"THING"}"""), Pq("migrate"), Pq("sync"));
        Assert.Equal((2, 4), ((int)results[0]["changed"]!, (int)results[1]["changed"]!));
        Assert.Equal([$"{OnLockedLayer} WALL/THING/ Uniform WALL/THING", $"{Plain} WALL/THING/ Uniform WALL/THING"], await Seen(saved, OnLockedLayer, Plain));
        Assert.Equal((0, 0), ((int)results[3]["updated"]!, (int)results[3]["cleared"]!));
    }

    [Fact]
    public async Task A_new_kind_is_written_in_the_block_and_its_reference_takes_it_over()
    {
        var (results, saved) = await Changed(Pq("migrate"), Pq("class.set_kind", """{"class_id":"beam","class_kind":"STUFF"}"""));
        Assert.Equal(1, (int)results[1]["changed"]!);
        Assert.Equal([$"{OldInBlock} BEAM/STUFF/ Uniform BEAM/STUFF", $"{OldReference} BEAM/STUFF/ Uniform BEAM/STUFF derived"], await Seen(saved, OldInBlock, OldReference));
    }

    [Fact]
    public async Task An_instance_id_means_another_instance_inside_another_block()
    {
        var (_, saved) = await Changed(Pq("class.set", """{"class_id":"WALL","class_kind":"THING"}""", Plain), Pq("instance.set", """{"instance_id":"d1"}""", Plain));
        Assert.DoesNotContain($"{Plain} MULTI_CLASS_INSTANCE", await Issues(saved));
        var (_, shared) = await Changed(Pq("class.set", """{"class_id":"WALL","class_kind":"THING"}""", Plain), Pq("instance.set", """{"instance_id":"i7"}""", Plain));
        Assert.Contains($"{Plain} MULTI_CLASS_INSTANCE", await Issues(shared));
    }

    [Fact]
    public async Task Every_width_of_a_dynamic_block_takes_the_class_of_its_definition()
    {
        var sample = live.Sample("ko-KR", "Dynamic Blocks", "Architectural - Metric.dwg");
        var listed = await Read(sample, LiveEngine.Make("inspect.dynblock.references", """{"dynamic_only":true}"""));
        var door = (string)listed["references"]!.AsArray().First(r => r!["properties"]!.AsArray().Any(p => (string)p!["name"]! == "Width" && !(bool)p["read_only"]!))!["handle"]!;
        var (two, saved) = (live.New("문 둘"), live.New("동적"));
        var copy = (string)(await live.Did(sample, two, LiveEngine.Make("modify.entity.copy_transformed", $$"""{"handle":"{{door}}"}""")))["steps"]![0]!["result"]!["handle"]!;
        await live.Did(two, saved, LiveEngine.Make("write.dynblock.property", $$"""{"handle":"{{copy}}","property_name":"Width","value":750}"""), Pq("class.set", """{"class_id":"DOOR","class_kind":"THING","allow_shared_definitions":true}""", door));
        Assert.Equal([$"{door} DOOR/THING/ Uniform DOOR/THING derived", $"{copy} DOOR/THING/ Uniform DOOR/THING derived"], await Seen(saved, door, copy));
        Assert.Equal(["DOOR"], (await Read(saved, Pq("inventory")))["rows"]!.AsArray().Select(r => (string)r!["class_id"]!));
    }

    [Fact]
    public async Task One_new_instance_is_shared_by_all_that_were_named()
    {
        var (results, saved) = await Changed(Pq("instance.new", handles: [Plain, OuterA, Plain]), Pq("instance.clear", handles: [Direct, InInner]));
        var id = (string)results[0]["instance_id"]!;
        Assert.True(Guid.TryParse(id, out _));
        Assert.Equal((2, 0, 1, 1), ((int)results[0]["changed"]!, (int)results[0]["unchanged"]!, (int)results[1]["changed"]!, (int)results[1]["unchanged"]!));
        Assert.Equal([$"{Plain} //{id} Unlabeled /", $"{OuterA} //{id} Unlabeled /", $"{OuterB} // Unlabeled /", $"{Direct} ROOM/THING/ Uniform ROOM/THING"], await Seen(saved, Plain, OuterA, OuterB, Direct));
    }
}
