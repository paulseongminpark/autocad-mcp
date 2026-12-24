using System.Runtime.InteropServices;
using System.Text;

namespace AutocadMcp.Engine;

sealed class LentFolder : IDisposable
{
    const int Done = 5100, Longest = 32768;

    readonly string searched;

    public LentFolder(string folder)
    {
        var path = new StringBuilder(Longest);
        if (acedGetEnv("ACAD", path, Longest) != Done) throw new OpError("SUPPORT_PATH_UNREADABLE", "AutoCAD did not tell its support path");
        searched = path.ToString();
        Search($"{folder};{searched}");
    }

    public void Dispose() => Search(searched);

    static void Search(string path)
    {
        if (acedSetEnv("ACAD", path) != Done) throw new OpError("SUPPORT_PATH_NOT_SET", "AutoCAD did not take the support path");
    }

    [DllImport("accore.dll", CharSet = CharSet.Unicode)] static extern int acedGetEnv(string name, StringBuilder value, nint size);
    [DllImport("accore.dll", CharSet = CharSet.Unicode)] static extern int acedSetEnv(string name, string value);
}
