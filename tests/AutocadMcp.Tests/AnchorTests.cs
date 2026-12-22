using System.Text.Json.Nodes;

namespace AutocadMcp.Tests;

public class AnchorTests
{
    static Task<JsonObject> Get(string ir, string handle) => StoreData.Call("cad.anchor_get", new JsonObject { ["ir"] = ir, ["handle"] = handle });

    static Task<JsonObject> List(string ir) => StoreData.Call("cad.anchor_list", new JsonObject { ["ir"] = ir });

    static void Rename(JsonObject ir, string handle, string app) =>
        ir["entities"]!.AsArray().Single(e => (string?)e!["handle"] == handle)!["xdata"]![1]!["app"] = app;

    [Fact]
    public async Task Each_handle_reads_as_python_read_it()
    {
        var ir = StoreData.PathOf("anchors_ir.json");
        foreach (var (handle, expected) in (JsonObject)StoreData.Read("anchors_python.json")["get"]!)
        {
            var found = await Get(ir, handle);
            Assert.Equal("autocad_mcp.cadctl.anchor_get.v1", (string?)found["schema"]);
            Assert.Equal((string?)expected!["status"], (string?)found["status"]);
            Assert.Equal(handle, (string?)found["handle"]);
            Assert.True(JsonNode.DeepEquals(expected["anchor"], found["anchor"]), $"{handle}: {found.ToJsonString()}");
            Assert.Equal(found["status"]!.ToString() != "ok", found["reason"] is not null);
        }
    }

    [Fact]
    public async Task The_list_holds_live_anchors_and_names_the_broken_ones()
    {
        var expected = StoreData.Read("anchors_python.json")["list"]!;
        var found = await List(StoreData.PathOf("anchors_ir.json"));
        Assert.Equal("ok", (string?)found["status"]);
        Assert.Equal(2, (int)found["count"]!);
        Assert.True(JsonNode.DeepEquals(expected["anchors"], found["anchors"]), found.ToJsonString());
        Assert.Equal((int)expected["malformed_count"]!, (int)found["malformed_count"]!);
        Assert.Equal(expected["malformed"]!.AsArray().Select(m => (string?)m!["handle"]), found["malformed"]!.AsArray().Select(m => (string?)m!["handle"]));
    }

    [Fact]
    public async Task The_new_application_name_is_read_and_wins_over_the_old_one()
    {
        using var work = new Workspace();
        var ir = work.Copy("anchors_ir.json");
        work.Edit("anchors_ir.json", d =>
        {
            Rename(d, "A1", "AUTOCAD_MCP_ANCHOR");
            var a2 = d["entities"]!.AsArray().Single(e => (string?)e!["handle"] == "A2")!["xdata"]!.AsArray();
            var cleared = d["entities"]!.AsArray().Single(e => (string?)e!["handle"] == "A3")!["xdata"]![1]!.DeepClone();
            cleared["app"] = "AUTOCAD_MCP_ANCHOR";
            a2.Add(cleared);
        });
        Assert.Equal("ok", (string?)(await Get(ir, "A1"))["status"]);
        Assert.Equal("not_found", (string?)(await Get(ir, "A2"))["status"]);
        Assert.Equal(1, (int)(await List(ir))["count"]!);
    }

    [Theory]
    [InlineData(null, "blocked")]
    [InlineData("{ not json", "error")]
    [InlineData("[1]", "error")]
    public async Task An_ir_that_cannot_be_read_is_never_ok(string? content, string status)
    {
        using var work = new Workspace();
        if (content is not null) work.Write("ir.json", content);
        Assert.Equal(status, (string?)(await Get(work.At("ir.json"), "A1"))["status"]);
        Assert.Equal(status, (string?)(await List(work.At("ir.json")))["status"]);
    }

    [Theory]
    [InlineData("cad.anchor_get", "missing required args: ir, handle")]
    [InlineData("cad.anchor_list", "missing required args: ir")]
    public async Task Missing_arguments_are_named(string tool, string message) => Assert.Equal(message, await StoreData.Refused(tool, []));
}
