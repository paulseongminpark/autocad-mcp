using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public class PatchConditionTests
{
    const string Empty = """{"entities":[],"block_definitions":[],"symbol_tables":{"layers":[]}}""";

    const string Drawing = """
        {"entities":[{"handle":"7F","dxf_name":"LINE"},{"handle":"80","dxf_name":"line"},{"handle":"81","dxf_name":"CIRCLE"}],
         "block_definitions":[{"handle":"B1","name":"DOOR","def_entities":[{"handle":"B2"}]}],
         "layouts":[{"handle":"C1"}],
         "symbol_tables":{"layers":[{"name":"외벽","handle":"10"},{"name":"Wall"}],"linetypes":[{"name":"DASHED"}],"text_styles":[{"name":"Romans"}],"dim_styles":[{"name":"ISO"}],
                          "ucs":[{"name":"Plan"}],"views":[{"name":"Front"}],"viewports":[{"name":"*Active"}],"block_table_records":[{"name":"DOOR"}]}}
        """;

    static JsonObject Judge(string condition, string now = Drawing, string? before = null)
    {
        var problems = new List<string>();
        var read = PatchCondition.Read(Json.Parse(condition), 0, false, "postconditions", problems.Add);
        Assert.Empty(problems);
        return read!.Judge(before is null ? null : Facts(before), Facts(now));

        IReadOnlyDictionary<Probe, Fact> Facts(string ir)
        {
            using var document = JsonDocument.Parse(ir);
            return PatchFacts.Read(document.RootElement, [read]).Facts;
        }
    }

    [Theory]
    [InlineData("entity_count", "eq", "3", "pass")]
    [InlineData("entity_count", "eq", "4", "fail")]
    [InlineData("entity_count", "ne", "4", "pass")]
    [InlineData("entity_count", "gt", "3", "fail")]
    [InlineData("entity_count", "ge", "3", "pass")]
    [InlineData("entity_count", "lt", "3.5", "pass")]
    [InlineData("entity_count", "le", "2", "fail")]
    [InlineData("entity_count", "exists", "null", "pass")]
    [InlineData("entity_count_by_type.LINE", "eq", "2", "pass")]
    [InlineData("entity_count_by_type.arc", "not_exists", "null", "pass")]
    [InlineData("block_count", "eq", "1", "pass")]
    [InlineData("handle_exists", "exists", "\"007f\"", "pass")]
    [InlineData("handle_exists", "exists", "\"B2\"", "pass")]
    [InlineData("handle_exists", "exists", "\"C1\"", "pass")]
    [InlineData("handle_exists", "exists", "\"10\"", "pass")]
    [InlineData("handle_exists", "not_exists", "\"FFFF\"", "pass")]
    [InlineData("layer_exists", "exists", "\"wall\"", "pass")]
    [InlineData("layer_exists", "exists", "\" 외벽 \"", "pass")]
    [InlineData("layer_exists", "exists", "\"none\"", "fail")]
    [InlineData("linetype_exists", "exists", "\"dashed\"", "pass")]
    [InlineData("textstyle_exists", "exists", "\"romans\"", "pass")]
    [InlineData("dimstyle_exists", "exists", "\"iso\"", "pass")]
    [InlineData("ucs_exists", "exists", "\"plan\"", "pass")]
    [InlineData("view_exists", "exists", "\"front\"", "pass")]
    [InlineData("vport_exists", "exists", "\"*active\"", "pass")]
    [InlineData("block_exists", "exists", "\"door\"", "pass")]
    public void A_condition_is_measured_on_the_drawing(string subject, string op, string value, string status) =>
        Assert.Equal(status, (string?)Judge($$"""{"subject":"{{subject}}","op":"{{op}}","value":{{value}}}""")["status"]);

    [Theory]
    [InlineData("delta_eq", 3, "pass")]
    [InlineData("delta_eq", 2, "fail")]
    [InlineData("delta_ge", 2, "pass")]
    [InlineData("delta_ge", 4, "fail")]
    public void A_change_is_measured_between_two_drawings(string op, int value, string status)
    {
        var record = Judge($$"""{"subject":"entity_count","op":"{{op}}","value":{{value}}}""", before: Empty);
        Assert.Equal((status, 3L, 0L, 3L), ((string?)record["status"], (long)record["actual"]!, (long)record["before"]!, (long)record["after"]!));
    }

    [Theory]
    [InlineData("""{"subject":"block_count","op":"eq","value":0}""", "the drawing IR has no block_definitions section")]
    [InlineData("""{"subject":"view_exists","op":"exists","value":"A"}""", "the drawing IR has no views section")]
    [InlineData("""{"subject":"entity_count","op":"delta_eq","value":0}""", "no IR to compare with (inspect skipped or failed)")]
    public void What_the_drawing_does_not_say_is_not_evaluated(string condition, string reason)
    {
        var record = Judge(condition, """{"entities":[]}""");
        Assert.Equal(("not_evaluated", reason), ((string?)record["status"], (string?)record["reason"]));
    }

    [Theory]
    [InlineData("""{"subject":"entity_count","op":"delta_eq","value":1}""", true, "entity_count delta_eq compares after with before, and a precondition only has before")]
    [InlineData("""{"subject":"entity_count","op":"eq","value":"3"}""", false, "entity_count eq needs a number, got \"3\"")]
    [InlineData("""{"subject":"layer_exists","op":"eq","value":"0"}""", false, "layer_exists takes exists or not_exists, got eq")]
    [InlineData("""{"subject":"layer_exists","op":"exists"}""", false, "layer_exists needs the name or handle to look for in value, got null")]
    [InlineData("""{"subject":"mood","op":"eq","value":1}""", false, "unknown subject 'mood' (known: entity_count, entity_count_by_type.<TYPE>, block_count, handle_exists, block_exists, dimstyle_exists, layer_exists, linetype_exists, textstyle_exists, ucs_exists, view_exists, vport_exists)")]
    public void A_condition_nobody_can_measure_is_refused(string condition, bool before, string reason)
    {
        var problems = new List<string>();
        Assert.Null(PatchCondition.Read(Json.Parse(condition), 2, before, "conditions", problems.Add));
        Assert.Equal([$"conditions[2] cannot be evaluated: {reason}"], problems);
    }
}
