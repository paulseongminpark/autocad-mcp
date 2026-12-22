using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class LibredwgTests
{
    static readonly CancellationToken Stop = TestContext.Current.CancellationToken;
    static readonly string Blank = Path.Combine(AppContext.BaseDirectory, "data", "blank.dwg");
    readonly string folder = Directory.CreateTempSubdirectory("autocad-mcp-libredwg-").FullName;

    [Theory]
    [InlineData("", 4, "input_required")]
    [InlineData(@"C:\none.dwg", 4, "input_not_found")]
    public async Task Without_a_drawing_it_says_which(string drawing, int code, string error)
    {
        var ran = await Libredwg.Run(null, drawing, () => folder, Stop);
        Assert.Equal((code, error), (ran.Code, (string)ran.Output!["error"]!));
    }

    [Fact]
    public async Task Without_the_program_it_is_unavailable()
    {
        var ran = await Libredwg.Run(null, Blank, () => folder, Stop);
        Assert.Equal((3, "unavailable", "dwgread"), (ran.Code, (string)ran.Output!["status"]!, (string)ran.Output["missing_tool"]!));
    }

    [Fact]
    public async Task A_drawing_comes_out_as_json_and_dxf()
    {
        Assert.SkipWhen(Libredwg.Program is null, "dwgread is not installed");
        var ran = await Libredwg.Run(Libredwg.Program, Blank, () => folder, Stop);
        Assert.Equal((0, "ok"), (ran.Code, (string)ran.Output!["status"]!));
        Assert.All(["json_output", "dxf_output"], (Action<string>)(made => Assert.True(new FileInfo((string)ran.Output[made]!).Length > 0)));
    }

    [Fact]
    public async Task A_file_that_is_no_drawing_is_an_error()
    {
        Assert.SkipWhen(Libredwg.Program is null, "dwgread is not installed");
        var ran = await Libredwg.Run(Libredwg.Program, Path.Combine(AppContext.BaseDirectory, "autocad-mcp.dll"), () => folder, Stop);
        Assert.Equal((5, "libredwg_json_failed"), (ran.Code, (string)ran.Output!["error"]!));
    }
}
