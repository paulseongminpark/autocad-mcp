using AutocadMcp.Engine;

namespace AutocadMcp.Tests;

public sealed class WipeoutFrameTests
{
    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, 0, false)]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, true)]
    public void A_drawing_since_2013_says_with_its_variable_whether_frames_show(bool since2013, int? variable, bool shown) =>
        Assert.Equal([shown, shown], [WipeoutFrame.IsShown(since2013, variable, true), WipeoutFrame.IsShown(since2013, variable, false)]);

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    public void An_older_drawing_says_it_with_its_flag(int? variable) =>
        Assert.Equal([true, false], [WipeoutFrame.IsShown(false, variable, true), WipeoutFrame.IsShown(false, variable, false)]);
}
