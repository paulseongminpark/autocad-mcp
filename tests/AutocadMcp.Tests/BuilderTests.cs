using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

static class Drawn
{
    public static string File(string name) => Repository.Data("ir", name);

    public static JsonObject Engine(string name) => Json.ReadObject(File($"{name}.engine.json"));

    public static (JsonObject Ir, Built Built, string Text) Build(JsonObject answer)
    {
        using var to = new MemoryStream();
        var origin = new Origin("D:\\d\\도면.dwg", 7, string.Concat(Enumerable.Repeat("ab", 32)), "2026-12-22T00:00:00.000000+00:00", new JsonObject { ["operation"] = "inspect.database.graph" });
        var built = Builder.Build(new GraphAnswer(Encoding.UTF8.GetBytes(answer.ToJsonString(Json.Tight))), origin, to);
        var text = Encoding.UTF8.GetString(to.ToArray());
        return (Json.ParseObject(text), built, text);
    }

    public static JsonObject One(JsonObject answer, string type) => answer["result"]!["entities"]!.AsArray().Select(e => e!.AsObject()).First(e => (string?)e["dxf_name"] == type);

    public static JsonObject Entity(JsonObject ir, string handle) => ir["entities"]!.AsArray().Select(e => e!.AsObject()).Single(e => (string?)e["handle"] == handle);

    public static IEnumerable<JsonObject> All(JsonObject ir) =>
        ir["entities"]!.AsArray().Concat(ir["block_definitions"]!.AsArray().SelectMany(d => d!["def_entities"]?.AsArray() ?? [])).Select(e => e!.AsObject());
}

public class BuilderTests
{
    [Theory]
    [InlineData("kinds")]
    [InlineData("broken")]
    [InlineData("binary_xdata")]
    [InlineData("blank")]
    [InlineData("xrefs")]
    [InlineData("awkward")]
    [InlineData("rare")]
    public void The_record_holds_what_the_python_reader_made(string name)
    {
        var (ir, _, _) = Drawn.Build(Drawn.Engine(name));
        foreach (var entity in Drawn.All(ir))
        {
            entity.Remove("layout");
            var geometry = entity["geometry"]!.AsObject();
            geometry.Remove("effective_name");
            geometry.Remove("transform");
            foreach (var block in entity["xdata"]?.AsArray() ?? [])
                if (block!.AsObject().Remove("items", out var items)) block["rows"] = items;
        }
        var python = Json.ReadObject(Drawn.File($"{name}.python.json"));
        if (python["producer_profile"] is { } profile) python["producer_profile"] = ((string)profile!).Replace("autocad_mcp.", Names.Of(""));
        Assert.Equal(Sorted(python).ToJsonString(Json.Pretty), Sorted(ir).ToJsonString(Json.Pretty));
    }

    [Fact]
    public void An_entity_names_its_layout()
    {
        var (ir, _, _) = Drawn.Build(Drawn.Engine("broken"));
        var layouts = ir["layouts"]!.AsArray().ToDictionary(l => (string)l!["block_table_record_handle"]!, l => (string?)l!["name"]);
        Assert.Equal(["Model", "Model", "Model", "배치1", "배치1", "배치1"], ir["entities"]!.AsArray().Select(e => (string?)e!["layout"]));
        Assert.All(ir["entities"]!.AsArray(), e => Assert.Equal(layouts[(string)e!["owner_handle"]!], (string?)e["layout"]));
        Assert.All(ir["block_definitions"]!.AsArray().SelectMany(d => d!["def_entities"]!.AsArray()), e => Assert.Null(e!["layout"]));
    }

    [Fact]
    public void An_insert_carries_its_effective_name_and_transform()
    {
        var answer = Drawn.Engine("kinds");
        var handle = (string)Drawn.One(answer, "AcDbBlockReference")["handle"]!;
        var plain = Drawn.Entity(Drawn.Build(answer).Ir, handle)["geometry"]!;
        Assert.Equal((string?)plain["block_name"], (string?)plain["effective_name"]);
        Assert.True(JsonNode.DeepEquals(plain["definition_to_owner_transform"], plain["transform"]));

        Drawn.One(answer, "AcDbBlockReference")["instance_semantics"]!["dynamic_evaluated_btr_handle"] = "ABC";
        Assert.Null(Drawn.Entity(Drawn.Build(answer).Ir, handle)["geometry"]!["effective_name"]);
        Drawn.One(answer, "AcDbBlockReference")["effective_name"] = "문";
        Assert.Equal("문", (string?)Drawn.Entity(Drawn.Build(answer).Ir, handle)["geometry"]!["effective_name"]);
    }

    [Fact]
    public void Fields_the_engine_adds_are_kept_and_leave_the_stable_id_alone()
    {
        var answer = Drawn.Engine("kinds");
        var before = Drawn.Build(answer).Ir;
        var text = Drawn.One(answer, "AcDbText");
        text["rotation"] = 0;
        text["bbox"] = new JsonArray(1, 2, 0, 3.5, 4, 0);
        text["style_of_tomorrow"] = "x";
        var handle = (string)text["handle"]!;
        var (old, now) = (Drawn.Entity(before, handle), Drawn.Entity(Drawn.Build(answer).Ir, handle));
        Assert.Equal("0.0", now["geometry"]!["rotation"]!.ToJsonString());
        Assert.Equal("[1.0,2.0,0.0,3.5,4.0,0.0]", now["bbox"]!.ToJsonString());
        Assert.Equal("x", (string?)now["geometry"]!["style_of_tomorrow"]);
        Assert.Equal((string?)old["stable_id"], (string?)now["stable_id"]);
    }

    [Fact]
    public void The_type_of_a_vertex_is_kept_and_leaves_the_stable_id_alone()
    {
        var answer = Drawn.Engine("kinds");
        var polyline = Drawn.One(answer, "AcDb2dPolyline");
        var handle = (string)polyline["handle"]!;
        var old = Drawn.Entity(Drawn.Build(answer).Ir, handle);
        polyline["vertices"]![0]!["vertex_type"] = "spline_control";
        var now = Drawn.Entity(Drawn.Build(answer).Ir, handle);
        Assert.Equal("spline_control", (string?)now["geometry"]!["vertices"]![0]!["vertex_type"]);
        Assert.Equal((string?)old["stable_id"], (string?)now["stable_id"]);
    }

    [Fact]
    public void Equal_entities_are_numbered_by_handle()
    {
        var answer = Drawn.Engine("kinds");
        var line = Drawn.One(answer, "AcDbLine");
        foreach (var handle in (string[])["FFC", "FFA", "FFB"])
        {
            var twin = line.DeepClone().AsObject();
            twin["handle"] = handle;
            answer["result"]!["entities"]!.AsArray().Add((JsonNode)twin);
        }
        var ir = Drawn.Build(answer).Ir;
        var at = (int)Drawn.Entity(ir, "FFA")["stable_id_ordinal"]!;
        Assert.Equal([at + 1, at + 2], new[] { "FFB", "FFC" }.Select(h => (int)Drawn.Entity(ir, h)["stable_id_ordinal"]!));
        Assert.Single(new[] { "FFA", "FFB", "FFC" }.Select(h => (string?)Drawn.Entity(ir, h)["stable_id"]).Distinct());
    }

    [Fact]
    public void Entities_that_could_not_be_read_are_named()
    {
        var (ir, built, _) = Drawn.Build(Drawn.Engine("broken"));
        Assert.Equal(["85", "82", "7F"], built.Incomplete);
        Assert.Equal(["85", "82", "7F"], ir["diagnostics"]!["coverage"]!["incomplete_entities"]!.AsArray().Select(h => (string?)h));
    }

    [Fact]
    public void A_coordinate_that_is_not_a_number_is_left_out_and_named()
    {
        var answer = Drawn.Engine("kinds");
        var line = Drawn.One(answer, "AcDbLine");
        line["end"]![1] = null;
        var handle = (string)line["handle"]!;
        var (ir, built, _) = Drawn.Build(answer);
        Assert.Equal([handle], built.Incomplete);
        Assert.Contains(handle, Assert.Single(built.Warnings));
        var geometry = Drawn.Entity(ir, handle)["geometry"]!.AsObject();
        Assert.True(geometry.ContainsKey("start"));
        Assert.False(geometry.ContainsKey("end"));
    }

    [Fact]
    public void Decoded_table_with_cells_becomes_ACAD_TABLE()
    {
        var baseAnswer = Drawn.Engine("kinds");
        var before = Drawn.Build(baseAnswer).Ir;
        var beforeUndecoded = (int)before["diagnostics"]!["coverage"]!["proxy_or_undecoded_count"]!;

        var answer = Drawn.Engine("kinds");
        var table = Drawn.One(answer, "AcDbTable");
        var handle = (string)table["handle"]!;
        table["rows"] = 2;
        table["columns"] = 2;
        table["merged_ranges"] = new JsonArray();
        table["cells"] = new JsonArray(new JsonObject { ["row"] = 0, ["col"] = 0, ["text"] = "A" });

        var after = Drawn.Build(answer).Ir;
        var afterUndecoded = (int)after["diagnostics"]!["coverage"]!["proxy_or_undecoded_count"]!;
        var entity = Drawn.Entity(after, handle);
        Assert.Equal("ACAD_TABLE", (string?)entity["dxf_name"]);
        Assert.Equal("table", (string?)entity["geometry"]!["kind"]);
        Assert.Equal(2, (int)entity["geometry"]!["rows"]!);
        Assert.Equal(2, (int)entity["geometry"]!["columns"]!);
        Assert.Single(entity["geometry"]!["cells"]!.AsArray());
        Assert.Equal(beforeUndecoded - 1, afterUndecoded);
    }

    [Fact]
    public void What_a_multiline_is_made_of_is_kept_and_leaves_stable_id_alone()
    {
        var answer = Drawn.Engine("kinds");
        var given = JsonNode.Parse("""{"style":"벽","style_scale":2.5,"justification":1,"normal":[0,1,0],"start_caps":false,"end_caps":true,"redrawable":false}""")!.AsObject();
        var line = Drawn.One(answer, "AcDbMline");
        var handle = (string)line["handle"]!;
        var before = Drawn.Entity(Drawn.Build(answer).Ir, handle);
        foreach (var (name, value) in given) line[name] = value!.DeepClone();
        var after = Drawn.Entity(Drawn.Build(answer).Ir, handle);
        Assert.All(given, part => Assert.True(JsonNode.DeepEquals(part.Value, after["geometry"]![part.Key]), after.ToJsonString()));
        Assert.Equal((string?)before["stable_id"], (string?)after["stable_id"]);
    }

    [Fact]
    public void Text_and_dimension_style_is_kept_and_leaves_stable_id_alone()
    {
        var answer = Drawn.Engine("kinds");
        var before = Drawn.Build(answer).Ir;
        string[] types = ["AcDbText", "AcDbMText", "AcDbRotatedDimension", "AcDbAttributeDefinition"];
        var handles = new List<string>();
        foreach (var dxfName in types)
        {
            var entity = Drawn.One(answer, dxfName);
            entity["style"] = "Standard";
            handles.Add((string)entity["handle"]!);
        }

        var after = Drawn.Build(answer).Ir;
        foreach (var handle in handles)
        {
            var old = Drawn.Entity(before, handle);
            var now = Drawn.Entity(after, handle);
            Assert.Equal("Standard", (string?)now["geometry"]!["style"]);
            Assert.Equal((string?)old["stable_id"], (string?)now["stable_id"]);
        }
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(0, false)]
    public void Only_a_drawing_with_a_length_unit_claims_the_scene_profile(int units, bool claimed)
    {
        var answer = Drawn.Engine("kinds");
        answer["result"]!["database"]!["units"]!["insunits"] = units;
        var ir = Drawn.Build(answer).Ir;
        Assert.Equal(claimed, ir.ContainsKey("producer_profile"));
        Assert.True(ir.ContainsKey("numeric_contract"));
        Assert.Equal(68, ir["entities"]!.AsArray().Count);
    }

    static JsonNode Sorted(JsonNode node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => KeyValuePair.Create(m.Key, m.Value is null ? null : (JsonNode?)Sorted(m.Value)))),
        JsonArray a => new JsonArray([.. a.Select(v => v is null ? null : Sorted(v))]),
        JsonValue v when v.GetValueKind() is System.Text.Json.JsonValueKind.Number => Number(v.ToJsonString()),
        _ => node.DeepClone()
    };

    static JsonNode Number(string token) => token.AsSpan().ContainsAny(".eE") ? JsonValue.Create($"float {double.Parse(token) + 0.0:R}") : JsonValue.Create($"whole {token}");
}
