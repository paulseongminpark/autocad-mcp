using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;
using static AutocadMcp.Tests.PatchTexts;

namespace AutocadMcp.Tests;

public class PatchTests
{
    static JsonObject Plan(JsonNode? patch) => new PatchPlan(Patch.Read(patch)).Report();

    static string[] Errors(JsonNode? patch) => [.. Plan(patch)["schema_validation"]!["errors"]!.AsArray().Select(e => (string)e!)];

    static JsonObject Without(string field)
    {
        var patch = Make(Line);
        patch.Remove(field);
        return patch;
    }

    static JsonObject With(string field, string value)
    {
        var patch = Make(Line);
        patch[field] = Json.Parse(value);
        return patch;
    }

    [Theory]
    [InlineData("dry_ok")]
    [InlineData("dry_delete_move")]
    [InlineData("dry_empty")]
    [InlineData("dry_not_object")]
    [InlineData("dry_original")]
    [InlineData("dry_every_op")]
    public void A_plan_agrees_with_the_recorded_one(string name)
    {
        var recorded = Recorded(name);
        var (old, made) = (recorded["answer"]!, Plan(recorded["patch"]));
        foreach (var field in (string[])["schema", "patch_id", "status", "guards", "guards_ok"])
            Assert.True(JsonNode.DeepEquals(old[field], made[field]), $"{field}: {made[field]}");
        Assert.Equal((bool)old["schema_validation"]!["valid"]!, (bool)made["schema_validation"]!["valid"]!);
        Assert.Equal(old["planned_ops"]!.AsArray().Count, made["planned_ops"]!.AsArray().Count);
        foreach (var (was, now) in old["planned_ops"]!.AsArray().Zip(made["planned_ops"]!.AsArray()))
            foreach (var field in (string[])["index", "step_id", "operation", "args"])
                Assert.True(JsonNode.DeepEquals(was![field], now![field]), $"{was["operation"]} {field}: {now[field]}");
    }

    [Theory]
    [InlineData("schema", "missing required field: schema")]
    [InlineData("patch_id", "missing required field: patch_id")]
    [InlineData("target_dwg", "missing required field: target_dwg")]
    [InlineData("operations", "missing required field: operations")]
    [InlineData("policy", "missing required field: policy")]
    public void A_missing_field_is_named(string field, string error) => Assert.Contains(error, Errors(Without(field)));

    [Theory]
    [InlineData("schema", "\"other.v1\"", "schema must be 'autocad_mcp.cad_patch.v1' (got \"other.v1\")")]
    [InlineData("patch_id", "7", "patch_id must be a string")]
    [InlineData("patch_id", "\"  \"", "patch_id must be a non-empty string")]
    [InlineData("target_dwg", "[]", "target_dwg must be an object")]
    [InlineData("target_dwg", "{}", "target_dwg.staged_path is required (non-empty string)")]
    [InlineData("target_dwg", """{"staged_path":"A.dwg","original_path":"./a.DWG"}""", "target_dwg.staged_path must differ from original_path")]
    [InlineData("operations", "{}", "operations must be an array")]
    [InlineData("operations", "[]", "operations[] must contain at least one operation")]
    [InlineData("operations", "[3]", "operations[0] must be an object")]
    [InlineData("operations", "[{}]", "operations[0].operation is required (non-empty string)")]
    [InlineData("operations", """[{"operation":"create_line","args":[]}]""", "operations[0].args must be an object")]
    [InlineData("operations", """[{"operation":"create_line","args":{"colour":1}}]""", "operations[0].args.colour is not an argument of create_line (it takes start, end, layer)")]
    [InlineData("operations", """[{"operation":"create_layer","args":{"name":"A","layer":"B"}}]""", "operations[0].args.layer and another argument both set name to different values")]
    [InlineData("policy", "7", "policy must be an object")]
    [InlineData("policy", "{}", "policy.staged_copy must be true (original-DWG safety)")]
    [InlineData("policy", """{"staged_copy":true,"write_mode":"fly"}""", "policy.write_mode invalid: \"fly\"")]
    [InlineData("preconditions", "{}", "preconditions must be an array")]
    [InlineData("postconditions", "[1]", "postconditions[0] must be an object")]
    [InlineData("postconditions", """[{"op":"eq"}]""", "postconditions[0].subject is required")]
    [InlineData("postconditions", """[{"subject":"entity_count","op":"about"}]""", "postconditions[0].op invalid: \"about\"")]
    public void A_wrong_field_is_named(string field, string value, string error) => Assert.Contains(error, Errors(With(field, value)));

    [Fact]
    public void The_new_schema_name_is_read_too() => Assert.Empty(Errors(With("schema", "\"autocad_mcp.cad_patch.v1\"")));

    [Fact]
    public void An_unknown_operation_is_a_warning()
    {
        var checkedPatch = Plan(Make("""{"operation":"create_hatch"}"""))["schema_validation"]!;
        Assert.True((bool)checkedPatch["valid"]!);
        Assert.Equal("operations[0].operation 'create_hatch' is not a known operation", (string?)checkedPatch["warnings"]![0]);
    }

    [Theory]
    [InlineData("create_line", "low")]
    [InlineData("create_layer", "medium")]
    [InlineData("set_layer", "medium")]
    [InlineData("move_entity", "medium")]
    [InlineData("delete_entity", "high")]
    [InlineData("create_hatch", "high")]
    public void Risk_follows_what_the_operation_does(string operation, string risk) =>
        Assert.Equal(risk, (string?)Plan(Make($$"""{"operation":"{{operation}}"}"""))["risk"]!["risk"]);

    [Fact]
    public void Changing_an_entity_without_postconditions_is_high_and_refused()
    {
        var plan = Plan(Make("""{"operation":"set_layer","args":{"handle":"7F","layer":"0"}}""", after: "[]"));
        Assert.Equal("high", (string?)plan["risk"]!["risk"]);
        Assert.Equal("rejected", (string?)plan["status"]);
        Assert.Contains("guards failed: require_validation", plan["notes"]!.ToJsonString());
    }

    [Theory]
    [InlineData("""{"operation":"set_layer","args":{"handle":"7F","layer":"A"}}""", "modify.entity.common", """{"handle":"7F","set_layer":"A"}""")]
    [InlineData("""{"operation":"move_entity","args":{"handle":"7F","delta":{"x":1,"y":0,"z":0}}}""", "modify.entity.transform", """{"handle":"7F","translate":{"x":1,"y":0,"z":0}}""")]
    [InlineData("""{"operation":"delete_entity","args":{"handle":"7F"}}""", "modify.entity.erase", null)]
    [InlineData("""{"operation":"create_blockref","args":{"block_name":"DOOR","position":[0,0,0]}}""", "write.entity.blockref", """{"name":"DOOR","position":[0,0,0]}""")]
    [InlineData("""{"operation":"create_block","args":{"name":"DOOR","seed_line":0,"origin":[5,5,0]}}""", "write.block.simple_create", null)]
    [InlineData("""{"operation":"create_layer","args":{"layer":"A","linetype":null}}""", "write.layer.create", """{"name":"A"}""")]
    [InlineData("""{"operation":"create_dimstyle","args":{"name":"D","dimtxt":3}}""", "write.dimstyle.create", null)]
    [InlineData("""{"operation":"create_mline","args":{"points":[[0,0,0],[5,0,0]],"scale":2,"style":"W","justification":1}}""", "write.entity.mline", null)]
    [InlineData("""{"operation":"create_mlinestyle","args":{"name":"W","elements":[{"offset":1}]}}""", "write.mlinestyle.create", null)]
    [InlineData("""{"operation":"copy_from_drawing","args":{"path":"C:\\a.dwg","objects":[{"handles":["7F"]}],"sha256":"AB"}}""", "transform.database.copy_from", null)]
    [InlineData("""{"operation":"set_entity_xdata","args":{"app":"A","value":"v"}}""", "write.xdata.set", null)]
    [InlineData("""{"operation":"set_entity_xdata","args":{"handle":"7F","app":"A","value":"v"}}""", "write.entity.set_xdata", null)]
    public void Arguments_take_the_names_the_engine_uses(string operation, string engine, string? sent)
    {
        var planned = Plan(Make(operation))["planned_ops"]![0]!;
        Assert.Equal(engine, (string?)planned["registry_op"]);
        Assert.Equal(sent, planned["engine_args"]?.ToJsonString());
    }

    [Theory]
    [InlineData("""{"$handle":"nope"}""", "operations[1].args.handle asks for the handle of step 'nope', and no operation has that step_id")]
    [InlineData("""{"$handle":"late"}""", "operations[1].args.handle asks for the handle of step 'late', which does not run before it")]
    [InlineData("""{"$handle":"self"}""", "operations[1].args.handle asks for the handle of step 'self', which does not run before it")]
    [InlineData("""{"$handle":5}""", "operations[1].args.handle must be {\"$handle\": \"<step_id of an earlier operation>\"}")]
    [InlineData("""{"$handle":"line","x":1}""", "operations[1].args.handle must be {\"$handle\": \"<step_id of an earlier operation>\"}")]
    public void A_handle_reference_that_cannot_hold_is_refused(string handle, string error) =>
        Assert.Contains(error, Errors(Make(Line + """,{"step_id":"self","operation":"set_layer","args":{"layer":"0","handle":""" + handle + """}},{"step_id":"late","operation":"create_point"}""")));

    [Fact]
    public void A_handle_reference_to_a_step_that_makes_no_entity_is_refused() =>
        Assert.Contains("operations[1].args.handle asks for the handle of step 'a', and create_layer makes no entity",
            Errors(Make("""{"step_id":"a","operation":"create_layer","args":{"name":"A"}},{"operation":"delete_entity","args":{"handle":{"$handle":"a"}}}""")));

    [Fact]
    public void A_handle_reference_to_a_shared_step_id_is_refused() =>
        Assert.Contains("operations[2].args.handle asks for the handle of step 'line', and operations 0, 1 share that step_id",
            Errors(Make(Line + "," + Line + """,{"operation":"delete_entity","args":{"handle":{"$handle":"line"}}}""")));

    [Fact]
    public void Relinking_a_hatch_nobody_rebuilds_is_refused()
    {
        var error = Assert.Single(Errors(Make("""{"operation":"relink_hatch_assoc","args":{"block_name":"DOOR","hatch_handle":"A5","loops_source_handles":[["A3"]]}}""")));
        Assert.StartsWith("operations[0]: ASSOC_RELINK_UNRESOLVED: no earlier operation rebuilds A3, A5", error);
    }

    [Fact]
    public async Task A_dry_run_with_a_folder_leaves_the_patch_and_the_plan_there()
    {
        var bench = new PatchBench();
        var patch = Make(Line);
        var plan = await bench.Call("cad.patch_dry_run", ("patch", patch), ("dwg", "x.dwg"), ("out", bench.Out));
        Assert.True(JsonNode.DeepEquals(patch, Json.ReadObject((string)plan["patch_ref"]!)));
        Assert.Equal("planned", (string?)Json.ReadObject((string)plan["plan_ref"]!)["status"]);
        Assert.Equal((bench.Out, "x.dwg"), ((string?)plan["out_dir"], (string?)plan["dwg"]));
        Assert.Empty(bench.Engine.Orders);
    }

    [Theory]
    [InlineData("""{"enabeld":true}""", "batch has no option enabeld")]
    [InlineData("""{"enabled":"yes"}""", "batch.enabled must be true or false")]
    [InlineData("""{"pre_inspect":"some"}""", "batch.pre_inspect must be skip or full")]
    [InlineData("""{"batch_timeout_ms":-1}""", "batch.batch_timeout_ms must be a whole number of 0 or more")]
    [InlineData("""{"max_ops_per_batch":"many"}""", "batch.max_ops_per_batch must be a whole number of 0 or more")]
    [InlineData("""{"max_ops_per_batch":1.5}""", "batch.max_ops_per_batch must be a whole number of 0 or more")]
    public async Task A_wrong_batch_option_is_refused_by_name(string batch, string error) =>
        Assert.StartsWith(error, (await Assert.ThrowsAsync<BadCall>(() => new PatchBench().Apply(Make(Line), batch))).Message);
}
