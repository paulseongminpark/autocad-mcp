using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class FontsTests
{
    readonly string folder = Scratch.New("fonts");

    [Fact]
    public void A_new_font_in_a_folder_autocad_searches_is_noticed()
    {
        var autocad = new Installation(Path.Combine(folder, "autocad"), new(99, 0));
        var (mine, other) = (Path.Combine(folder, "a", "1.dwg"), Path.Combine(folder, "b", "2.dwg"));
        foreach (var made in new[] { Path.Combine(autocad.Folder, "Fonts"), Path.GetDirectoryName(mine)!, Path.GetDirectoryName(other)! }) Directory.CreateDirectory(made);

        var before = Fonts.Seen(autocad, mine);
        Assert.Equal(before, Fonts.Seen(autocad, other));
        Assert.Equal(before, Fonts.Seen(autocad, null));

        Font("a");
        var beside = Fonts.Seen(autocad, mine);
        Assert.NotEqual(before, beside);
        Assert.Equal(before, Fonts.Seen(autocad, other));

        Font("b");
        Assert.Equal(beside, Fonts.Seen(autocad, other));

        File.WriteAllText(Path.Combine(autocad.Folder, "Fonts", "new.shx"), "2");
        Assert.NotEqual(beside, Fonts.Seen(autocad, other));

        void Font(string at)
        {
            var file = Path.Combine(folder, at, "벽.shx");
            File.WriteAllText(file, "1");
            File.SetLastWriteTimeUtc(file, new(2026, 1, 1));
        }
    }
}
