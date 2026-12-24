using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class ExtractTests
{
    static (JsonObject Told, Extracted Made) Of(string entities, string incomplete = "")
    {
        using var to = new MemoryStream();
        var graph = $$$"""{"operation":"inspect.database.graph","result":{"database":{"units":{"insunits":4},"header_vars":{"TILEMODE":false}},"entities":[{{{entities}}}],"coverage":{"incomplete_entities":[{{{incomplete}}}]}},"status":"ok"}""";
        var made = Extract.Write(new GraphAnswer(Encoding.UTF8.GetBytes(graph)), @"C:\도면.dwg", to);
        return (JsonNode.Parse(to.ToArray())!.AsObject(), made);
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

    [Theory]
    [InlineData("AcDbLine", "Line")]
    [InlineData("AcDbText", "DBText")]
    [InlineData("AcDb3dPolyline", "Polyline3d")]
    [InlineData("AcDb3PointAngularDimension", "Point3AngularDimension")]
    [InlineData("AnotherProgramsWall", "ImpEntity")]
    public void The_runtime_type_is_the_name_of_the_net_class(string dxf, string name) =>
        Assert.Equal("Autodesk.AutoCAD.DatabaseServices." + name, (string)Entity(dxf, dxf == "AcDb3dPolyline" ? """ "vertices":[] """.Trim() : "")["runtime_type"]!);

    [Fact]
    public void An_entity_tells_its_box_and_whether_it_is_shown()
    {
        var shown = Entity("AcDbSolid", """ "bbox":[1,2,3,4.5,5,6] """.Trim());
        Assert.Equal("""{"min":{"x":1,"y":2,"z":3},"max":{"x":4.5,"y":5,"z":6}}""", shown["bbox"]!.ToJsonString());
        Assert.True((bool)shown["visible"]!);
        var hidden = Entity("AcDbSolid", "\"visible\":false");
        Assert.False((bool)hidden["visible"]!);
        Assert.Null(hidden["bbox"]);
    }

    [Fact]
    public void The_drawing_tells_its_units_and_which_tab_is_open()
    {
        var source = Of("").Told["source"]!;
        Assert.Equal(("Millimeters", false, @"C:\도면.dwg"), ((string)source["units"]!, (bool)source["tilemode"]!, (string)source["database_filename"]!));
    }

    [Fact]
    public void Only_entities_of_the_list_can_make_it_incomplete()
    {
        var (told, made) = Of(string.Join(',', Row("AcDbSolid", "", "1"), Row("AcDbSolid", "", "2"), Row("AcDbSolid", "", "3", "paper")), "\"2\",\"3\",\"9\"");
        Assert.Equal(["2"], made.Incomplete);
        Assert.Equal("AutoCAD could not read 2 completely", (string)told["errors"]!.AsArray().Single()!);
    }

    const string Insert = """ "position":[1,2,0],"scale":[1,1,1],"rotation":0.5,"block_name":"*U3","effective_name":"문","definition_to_owner_transform":[1,0,0,1,0,1,0,2,0,0,1,0,0,0,0,1],"attributes":[{"handle":"3","tag":"NO","value":"101","position":[5,6,0],"height":2}],"instance_semantics":{"dynamic_evaluated_btr_handle":"9F"} """;

    [Fact]
    public void A_block_reference_names_the_block_people_see()
    {
        var geometry = Of(Row("AcDbBlockReference", Insert.Trim())).Told["entities"]![0]!["geometry"]!;
        Assert.Equal(("block_reference", "*U3", "문"), ((string)geometry["kind"]!, (string)geometry["block_name"]!, (string)geometry["effective_name"]!));
        Assert.Equal((0.5, 1, "101", 5), ((double)geometry["rotation"]!, (int)geometry["scale"]!["x"]!, (string)geometry["attributes"]![0]!["text"]!, (int)geometry["attributes"]![0]!["position"]!["x"]!));
        Assert.Equal(16, geometry["transform"]!.AsArray().Count);
    }

    [Fact]
    public void A_drawing_with_every_kind_of_entity_gives_the_recorded_list()
    {
        using var to = new MemoryStream();
        Extract.Write(new GraphAnswer(File.ReadAllBytes(Repository.Data("extract", "kinds.engine.json"))), @"D:\d\도면.dwg", to);
        var (told, recorded) = (JsonNode.Parse(to.ToArray())!.AsObject(), Json.ReadObject(Repository.Data("extract", "kinds.json")));
        told["extractor_version"] = recorded["extractor_version"]!.DeepClone();
        foreach (var (now, before) in told["entities"]!.AsArray().Zip(recorded["entities"]!.AsArray())) Assert.Equal(before!.ToJsonString(), now!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(recorded, told));
    }

    [Theory]
    [InlineData("AcDbLine", "LINE")]
    [InlineData("AcDbCircle", "CIRCLE")]
    [InlineData("AcDbPolyline", "LWPOLYLINE")]
    [InlineData("AcDbBlockReference", "INSERT")]
    [InlineData("AcDbText", "TEXT")]
    [InlineData("AcDbHatch", "HATCH")]
    public void An_entity_AutoCAD_could_not_read_leaves_the_rest_of_the_list(string dxf, string type)
    {
        var (told, made) = Of(string.Join(',', Row(dxf, "", "1"), Row("AcDbLine", """ "start":[0,0,0],"end":[1,0,0] """.Trim(), "2")), "\"1\"");
        Assert.Equal((type, "unsupported"), ((string)told["entities"]![0]!["type"]!, (string)told["entities"]![0]!["geometry"]!["kind"]!));
        Assert.Equal("line", (string)told["entities"]![1]!["geometry"]!["kind"]!);
        Assert.Equal(["1"], made.Incomplete);
        Assert.Equal((1, 1), ((int)made.Summary["supported_geometry_count"]!, (int)made.Summary["unsupported_geometry_count"]!));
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
        var (told, (summary, _)) = Of(string.Join(',', Row("AcDbLine", line, "1"), Row("AcDbLine", line, "2", "paper"), Row("AcDbSolid", "", "3"), Row("AcDbLine", line, "4")));
        Assert.Equal(["1", "3", "4"], told["entities"]!.AsArray().Select(e => (string)e!["handle"]!));
        Assert.Equal("""{"space":"Model","modelspace_count":3,"entities_by_type":{"LINE":2,"SOLID":1},"supported_geometry_count":2,"unsupported_geometry_count":1}""", summary.ToJsonString());
        Assert.Equal(summary.ToJsonString(), told["summary"]!.ToJsonString());
        Assert.Equal(("dwg_geometry_extract.v1", @"C:\도면.dwg"), (((string)told["schema"]!).Split('.', 2)[1], (string)told["source"]!["dwg_path"]!));
    }
}
