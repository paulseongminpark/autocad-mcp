using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class RouterPythonTests
{
    static readonly CancellationToken Stop = TestContext.Current.CancellationToken;
    readonly string folder = Directory.CreateTempSubdirectory("autocad-mcp-python-").FullName;
    readonly string packages;
    readonly Home home;

    public RouterPythonTests()
    {
        home = new(Path.Combine(folder, "home"), Path.Combine(folder, "local"));
        packages = Directory.CreateDirectory(Path.Combine(folder, "packages")).FullName;
        Assert.SkipWhen(new RouterPython(home, "").Program is null, "Python is not installed");
        Script($$$"""
            import json, pathlib, sys
            count = pathlib.Path(r"{{{folder}}}") / "count.txt"
            if "--probe" in sys.argv:
                count.write_text((count.read_text() if count.exists() else "") + "x")
                print(json.dumps({"routes": {"mesh": {"available": True, "required": [{"import": "trimesh"}]}}, "folders": [r"{{{packages}}}"] }))
            else:
                print(json.dumps({"given": sys.argv[1:], "word": "벽"}, ensure_ascii=False))
                sys.exit(5)
            """);
    }

    void Script(string text)
    {
        Directory.CreateDirectory(Path.Combine(home.Root, "tools"));
        File.WriteAllText(Path.Combine(home.Root, "tools", "run_route.py"), text);
    }

    int Probes => File.ReadAllText(Path.Combine(folder, "count.txt")).Length;

    Task<(bool Available, JsonArray Required)> Mesh() => new RouterPython(home, "").Tools("mesh", Stop);

    [Fact]
    public async Task The_libraries_are_looked_at_once_until_something_is_installed()
    {
        var (available, required) = await Mesh();
        Assert.True(available);
        Assert.Equal("trimesh", (string)required[0]!["import"]!);
        await Mesh();
        Assert.Equal(1, Probes);
        Directory.SetLastWriteTimeUtc(packages, DateTime.UtcNow.AddMinutes(1));
        await Mesh();
        Assert.Equal(2, Probes);
    }

    [Fact]
    public async Task A_route_the_script_does_not_know_is_not_available() => Assert.False((await new RouterPython(home, "").Tools("other", Stop)).Available);

    [Fact]
    public async Task A_run_hands_over_the_files_and_keeps_the_exit_code()
    {
        var ran = await new RouterPython(home, "").Run("mesh", new(["-InputPath", "가 나.stl", "-InputPath2", "b", "-Out", "c"]), Stop);
        Assert.Equal(5, ran.Code);
        Assert.Equal(["--route", "mesh", "--input", "가 나.stl", "--input2", "b", "--out", "c"], ran.Output!["given"]!.AsArray().Select(g => (string)g!));
        Assert.Equal("벽", (string)ran.Output["word"]!);
    }

    [Fact]
    public async Task A_broken_look_is_an_error_and_not_an_empty_status()
    {
        Script("raise SystemExit('no module')");
        Assert.Contains("no module", (await Assert.ThrowsAsync<RouterRefusal>(Mesh)).Message);
    }
}
