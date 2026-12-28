using System.Reflection;

namespace AutocadMcp.Tests;

public sealed class OtherAutocadsTests
{
    static readonly string Packages = typeof(OtherAutocadsTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "packages").Value!;

    static IEnumerable<string> Api(string package, string version) => Directory.GetFiles(Path.Combine(Packages, package, version, "lib"), "*.dll", SearchOption.AllDirectories);

    [Theory]
    [InlineData("25.0.0", "25.0.1", "AutoCAD 2025 as it first came")]
    [InlineData("25.1.0", "25.1.0", "AutoCAD 2026 as it first came")]
    public void The_engine_of_2025_uses_only_what_every_AutoCAD_it_serves_has(string core, string windows, string which)
    {
        using var there = new Assemblies([.. Api("autocad.net.model", core), .. Api("autocad.net.core", core), .. Api("autocad.net", windows)]);
        foreach (var name in (string[])["AutocadMcp.Engine.dll", "AutocadMcp.Engine.Ui.dll"])
        {
            var engine = Repository.At("prebuilt", "2025", name);
            Assert.SkipUnless(File.Exists(engine), "prebuilt/2025 has no engine");
            var lacking = there.Lacking(engine, out var elsewhere);
            Assert.True(!lacking.Any(), $"{name} on {which}: {string.Join("\n", lacking)}");
            Assert.All(elsewhere, assembly => Assert.Matches("^(System|Microsoft|WindowsBase|Presentation|AutocadMcp|netstandard|AcMPolygonMGD)", assembly));
        }
    }
}
