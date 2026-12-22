using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class ExtractTests
{
    static (JsonObject Told, JsonObject Summary) Of(string entities, Dictionary<string, string>? names = null)
    {
        using var to = new MemoryStream();
        var summary = Extract.Write(new GraphAnswer(Encoding.UTF8.GetBytes($$"""{"operation":"inspect.database.graph","result":{"entities":[{{entities}}]},"status":"ok"}""")), @"C:\도면.dwg", names ?? [], to);
        return (JsonNode.Parse(to.ToArray())!.AsObject(), summary);
    }

    static JsonObject Entity(string dxf, string rest) => Of(Row(dxf, rest)).Told["entities"]![0]!.AsObject();

    static string Row(string dxf, string rest, string handle = "2A", string space = "model") =>
        $$"""{"handle":"{{handle}}","dxf_name":"{{dxf}}","layer":"벽","space":"{{space}}","color_index":256,"linetype":"ByLayer"{{(rest.Length > 0 ? "," : "")}}{{rest}}}""";

    [Theory]
    [InlineData("AcDbLine", "LINE", "line", """ "start":[0,0,0],"end":[1.5,2,0] """, """{"kind":"line","start":{"x":0,"y":0,"z":0},"end":{"x":1.5,"y":2,"z":0}}""")]
    [InlineData("AcDbCircle", "CIRCLE", "circle", """ "center":[1,2,3],"radius":4 """, """{"kind":"circle","center":{"x":1,"y":2,"z":3},"radius":4}""")]
    [InlineData("AcDbArc", "ARC", "arc", """ "center":[1,2,3],"radius":4,"start_angle":0,"end_angle":1 """, """{"kind":"arc","center":{"x":1,"y":2,"z":3},"radius":4,"start_angle":0,"end_angle":1}""")]
    [InlineData("AcDbSolid", "SOLID", "unsupported", "", """{"kind":"unsupported"}""")]
    public void An_entity_keeps_the_old_shape(string dxf, string type, string kind, string given, string geometry)
    {
        var entity = Entity(dxf, given.Trim());
        Assert.Equal((type, kind, "Model", "벽"), ((string)entity["type"]!, (string)entity["geometry"]!["kind"]!, (string)entity["layout"]!, (string)entity["layer"]!));
        Assert.Equal(geometry, entity["geometry"]!.ToJsonString());
    }

    const string Insert = """ "position":[1,2,0],"scale":[1,1,1],"rotation":0.5,"block_name":"*U3","definition_to_owner_transform":[1,0,0,1,0,1,0,2,0,0,1,0,0,0,0,1],"attributes":[{"handle":"3","tag":"NO","value":"101","position":[5,6,0],"height":2}],"instance_semantics":{"dynamic_evaluated_btr_handle":HOW} """;

    [Theory]
    [InlineData("null", "*U3")]
    [InlineData("\"9F\"", "문")]
    public void A_block_reference_names_the_block_people_see(string evaluated, string name)
    {
        var geometry = Of(Row("AcDbBlockReference", Insert.Trim().Replace("HOW", evaluated)), new() { ["2A"] = "문" }).Told["entities"]![0]!["geometry"]!;
        Assert.Equal(("block_reference", "*U3", name), ((string)geometry["kind"]!, (string)geometry["block_name"]!, (string)geometry["effective_name"]!));
        Assert.Equal((0.5, 1, "101", 5), ((double)geometry["rotation"]!, (int)geometry["scale"]!["x"]!, (string)geometry["attributes"]![0]!["text"]!, (int)geometry["attributes"]![0]!["position"]!["x"]!));
        Assert.Equal(16, geometry["transform"]!.AsArray().Count);
    }

    [Fact]
    public void Extended_data_is_told_as_rows()
    {
        var rows = Entity("AcDbLine", """ "start":[0,0,0],"end":[1,0,0],"xdata":[{"app":"ACAD","rows":[{"code":1010,"value":[1.5,2,0]},{"code":1070,"value":3}]}] """.Trim())["xdata"]!;
        Assert.Equal("""[{"type_code":1001,"value":"ACAD"},{"type_code":1010,"value":"(1.5,2,0)"},{"type_code":1070,"value":"3"}]""", rows.ToJsonString());
    }

    [Fact]
    public void Only_the_model_is_counted()
    {
        var line = """ "start":[0,0,0],"end":[1,0,0] """.Trim();
        var (told, summary) = Of(string.Join(',', Row("AcDbLine", line, "1"), Row("AcDbLine", line, "2", "paper"), Row("AcDbSolid", "", "3"), Row("AcDbLine", line, "4")));
        Assert.Equal(["1", "3", "4"], told["entities"]!.AsArray().Select(e => (string)e!["handle"]!));
        Assert.Equal("""{"space":"Model","modelspace_count":3,"entities_by_type":{"LINE":2,"SOLID":1},"supported_geometry_count":2,"unsupported_geometry_count":1}""", summary.ToJsonString());
        Assert.Equal(summary.ToJsonString(), told["summary"]!.ToJsonString());
        Assert.Equal(("dwg_geometry_extract.v1", @"C:\도면.dwg"), (((string)told["schema"]!).Split('.', 2)[1], (string)told["source"]!["dwg_path"]!));
    }
}
