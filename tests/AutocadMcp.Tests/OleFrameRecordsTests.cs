using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class OleFrameRecordsTests
{
    internal static string Text(int says, string data) =>
        $"0|OLE2FRAME|5|FFF1|100|AcDbEntity|92|2|310|8055|8|0|100|AcDbOle2Frame|70|3|3|OLE|90|{says}|{string.Concat(data.Chunk(254).Select(part => $"310|{new string(part)}|"))}1|OLE|".Replace("|", "\r\n");

    internal static string Data(int bytes) => "8055" + new string('0', 2 * bytes - 4);

    [Theory]
    [InlineData(128, 128, false)]
    [InlineData(110, 110, false)]
    [InlineData(109, 109, true)]
    [InlineData(0, 128, true)]
    [InlineData(128, 2, true)]
    public void A_frame_needs_the_head_of_its_data(int says, int bytes, bool refused) => Assert.Equal(refused, Told(Encoding.ASCII.GetBytes(Text(says, Data(bytes)) + "0\r\nENDSEC\r\n")));

    [Fact]
    public void A_text_that_says_ole2frame_is_no_frame() => Assert.False(Told("0\r\nTEXT\r\n1\r\nOLE2FRAME\r\n0\r\nENDSEC\r\n"u8.ToArray()));

    [Theory]
    [InlineData(128, false)]
    [InlineData(0, true)]
    public void A_binary_file_is_read_too(int bytes, bool refused)
    {
        using var file = new MemoryStream();
        using var to = new BinaryWriter(file);
        to.Write("AutoCAD Binary DXF\r\n\x1a\0"u8);
        Say(0, "OLE2FRAME"u8);
        Say(5, "FFF1"u8);
        Say(100, "AcDbOle2Frame"u8);
        to.Write((short)70); to.Write((short)3);
        to.Write((short)10); to.Write(1.5);
        if (bytes > 0)
        {
            to.Write((short)90); to.Write(bytes);
            to.Write((short)310); to.Write((byte)bytes); to.Write(Convert.FromHexString(Data(bytes)));
        }
        Say(1, "OLE"u8);
        Say(0, "ENDSEC"u8);
        Assert.Equal(refused, Told(file.ToArray()));

        void Say(short code, ReadOnlySpan<byte> value) { to.Write(code); to.Write(value); to.Write((byte)0); }
    }

    static bool Told(byte[] content)
    {
        var file = Path.Combine(Scratch.New("ole"), "a.dxf");
        File.WriteAllBytes(file, content);
        var said = OleFrameRecords.Unreadable(file);
        Assert.True(said is null || said.Contains("FFF1"), said);
        return said is not null;
    }
}

[Trait("needs", "autocad")]
public sealed class OleFrameRecordsAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    [Fact]
    public async Task A_dxf_whose_frame_lost_its_data_is_refused_and_the_console_lives()
    {
        var file = Path.ChangeExtension(live.New("그림"), ".dxf");
        var made = await live.Did(Repository.At("tests", "fixtures", "ole_and_shapes.dwg"), null, new Step("transform.database.dxf_out", new JsonObject { ["out"] = file }));
        Assert.Contains("29F", made["steps"]![0]![Answer.Warnings]!.ToJsonString());
        Assert.Equal("DRAWING_NOT_OPENED", (string?)(await live.Run(file, null, LiveEngine.Make("inspect.database.graph")))["error_code"]);
        Assert.Equal("DRAWING_NOT_OPENED", (await Assert.ThrowsAsync<EngineFailure>(() => live.Run(new Order(file, [LiveEngine.Make("inspect.database.graph")]) { AsDocument = true }))).Code);
        var inside = await live.Run(live.Blank, null, new Step("inspect.database.dxf_in", new JsonObject { ["path"] = file }));
        Assert.Equal("DRAWING_NOT_OPENED", (string?)inside["steps"]![0]!["error_code"]);
    }

    [Fact]
    public async Task A_frame_with_the_head_of_its_data_is_read()
    {
        var file = Path.ChangeExtension(live.New("그림"), ".dxf");
        await live.Did(live.Blank, null, new Step("transform.database.dxf_out", new JsonObject { ["out"] = file }));
        File.WriteAllText(file, File.ReadAllText(file).Replace("\r\nENTITIES\r\n", $"\r\nENTITIES\r\n{OleFrameRecordsTests.Text(128, OleFrameRecordsTests.Data(128)).Replace("92\r\n2\r\n310\r\n8055\r\n", "")}"));
        Assert.Contains(await live.Entities(file), entity => (string?)entity["dxf_name"] == "AcDbOle2Frame");
    }
}
