namespace AutocadMcp.Engine;

static class WipeoutFrame
{
    public static bool IsShown(bool since2013, int? variable, bool flag) => since2013 ? variable != 0 : flag;
}
