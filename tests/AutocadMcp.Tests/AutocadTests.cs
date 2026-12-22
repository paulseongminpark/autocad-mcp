using System.Diagnostics;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class AutocadTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("autocad-mcp-autocad-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    static Installation Installed(string release) => new($@"C:\{release}", Version.Parse(release));

    Engines Engines(params string[] years)
    {
        foreach (var year in years) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, year)).FullName, EngineFiles.Name), year);
        return new(root);
    }

    [Theory]
    [InlineData("25.0", "2025")]
    [InlineData("25.1", "2025")]
    [InlineData("26.0", "2027")]
    [InlineData("26.1", "2027")]
    [InlineData("24.3", null)]
    [InlineData("27.0", null)]
    public void An_engine_serves_every_release_of_its_major_version(string release, string? engine) =>
        Assert.Equal(engine, Engines("2025", "2027").For(Version.Parse(release))?.Year);

    [Theory]
    [InlineData("2025 2027", "25.0 26.0", "26.0", "2027")]
    [InlineData("2025 2027", "25.0 25.1", "25.1", "2025")]
    [InlineData("2025", "25.0 26.0", "25.0", "2025")]
    [InlineData("2027", "27.0 26.0 24.3", "26.0", "2027")]
    public void The_newest_AutoCAD_that_has_an_engine_wins(string engines, string installed, string release, string engine)
    {
        var found = Autocad.Find(Engines(engines.Split(' ')), [installed.Split(' ').Select(Installed)]);
        Assert.Equal((Version.Parse(release), engine), (found.At.Release, found.Engine.Year));
    }

    [Fact]
    public void A_later_place_is_asked_only_when_the_earlier_ones_have_nothing_that_fits()
    {
        var engines = Engines("2025", "2027");
        Assert.Equal("25.0", Autocad.Find(engines, [[Installed("25.0")], [Installed("26.0")]]).At.Release.ToString());
        Assert.Equal("26.0", Autocad.Find(engines, [[Installed("24.3")], [Installed("26.0")]]).At.Release.ToString());
    }

    [Fact]
    public void An_AutoCAD_without_an_engine_is_named_with_the_years_that_have_one()
    {
        var one = Assert.Throws<EngineFailure>(() => Autocad.Find(Engines("2027"), [[Installed("25.0")], []]));
        Assert.Equal((AutocadMcp.Host.Engines.NoneFits, @"AutoCAD 2025 (C:\25.0) has no engine here; there are engines for AutoCAD 2027"), (one.Code, one.Message));
        var old = Assert.Throws<EngineFailure>(() => Autocad.Find(Engines("2025", "2027"), [[Installed("24.3")]]));
        Assert.Equal(@"AutoCAD R24.3 (C:\24.3) has no engine here; there are engines for AutoCAD 2025, 2026, 2027", old.Message);
    }

    [Fact]
    public void No_AutoCAD_at_all_is_told()
    {
        var none = Assert.Throws<EngineFailure>(() => Autocad.Find(Engines("2025", "2027"), [[], []]));
        Assert.Equal("AUTOCAD_NOT_FOUND", none.Code);
        Assert.Contains("AutoCAD 2025, 2026, 2027", none.Message);
        Assert.Contains("AUTOCAD_MCP_AUTOCAD", none.Message);
    }

    [Fact]
    public void A_place_is_the_folder_or_its_accoreconsole()
    {
        var console = Path.Combine(root, "accoreconsole.exe");
        FileCopy.ByReading(Path.Combine(Environment.SystemDirectory, "where.exe"), console);
        var made = FileVersionInfo.GetVersionInfo(console);
        var release = new Version(made.FileMajorPart, made.FileMinorPart);
        Assert.Equal(new Installation(root, release), Installation.At(root));
        Assert.Equal(new Installation(root, release), Installation.At(console));
        Assert.Null(Installation.At(Path.Combine(root, "없음")));
    }

    [Theory]
    [InlineData("25.0s (LMS Tech)", "2025")]
    [InlineData("25.1s (LMS Tech)", "2025")]
    [InlineData("26.0", "2027")]
    public void A_window_gets_the_engine_of_its_own_version(string version, string engine) =>
        Assert.Equal(engine, Engines("2025", "2027").For(new FakeWindow { Version = version }).Year);

    [Theory]
    [InlineData("24.3s (LMS Tech)", "AutoCAD R24.3 (the open window) has no engine here; there are engines for AutoCAD 2027")]
    [InlineData("25.0s (LMS Tech)", "AutoCAD 2025 (the open window) has no engine here; there are engines for AutoCAD 2027")]
    [InlineData(null, "does not tell its version")]
    public void A_window_without_an_engine_is_told_the_same_way(string? version, string message)
    {
        var refused = Assert.Throws<EngineFailure>(() => Engines("2027").For(new FakeWindow { Version = version }));
        Assert.Equal(AutocadMcp.Host.Engines.NoneFits, refused.Code);
        Assert.Contains(message, refused.Message);
    }
}
