using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine;

public static class Values
{
    static bool IsText(short c) => c is >= 1 and <= 9 or 100 or 102 or >= 300 and <= 309 or >= 1000 and <= 1003 or 1005;
    static bool IsPoint(short c) => c is >= 10 and <= 18 or >= 1010 and <= 1013;
    static bool IsReal(short c) => c is >= 40 and <= 59 or >= 1040 and <= 1042;
    static bool IsWhole(short c) => c is >= 60 and <= 79 or 1070 or >= 90 and <= 99 or 1071;

    public static object Item(TypedValue v)
    {
        var code = v.TypeCode;
        if (IsText(code)) return new { code, value = v.Value?.ToString() ?? "" };
        if (IsPoint(code)) return new { code, value = v.Value is Point2d p ? new Point3d(p.X, p.Y, 0) : (Point3d)v.Value };
        if (IsReal(code)) return new { code, value = Convert.ToDouble(v.Value) };
        if (IsWhole(code)) return new { code, value = Convert.ToInt32(v.Value) };
        if (code is >= 290 and <= 299) return new { code, value = Convert.ToInt32(v.Value) != 0 };
        if (code is 310 or 1004 && v.Value is byte[] bytes) return new { code, value_kind = "binary", byte_count = bytes.Length, value = Convert.ToHexStringLower(bytes) };
        return new { code, value_kind = "unhandled" };
    }

    public static object[] Items(ResultBuffer? data) => data is null ? [] : [.. data.Cast<TypedValue>().Select(Item)];

    public static List<(string App, List<object> Rows)> ByApp(ResultBuffer? data)
    {
        var blocks = new List<(string App, List<object> Rows)>();
        foreach (var v in data?.Cast<TypedValue>() ?? [])
            if (v.TypeCode == (int)DxfCode.ExtendedDataRegAppName) blocks.Add((v.Value?.ToString() ?? "", []));
            else
            {
                if (blocks.Count == 0) blocks.Add(("", []));
                blocks[^1].Rows.Add(Item(v));
            }
        return blocks;
    }

    public static Dictionary<string, object?> Common(DBObject o)
    {
        var r = new Dictionary<string, object?> { ["handle"] = o.Handle, ["class"] = o.GetRXClass().Name, ["owner"] = o.OwnerId };
        if (o is Entity e)
        {
            r["layer"] = e.Layer;
            r["color_index"] = e.ColorIndex;
            r["linetype"] = e.Linetype;
            r["visible"] = e.Visible;
        }
        return r;
    }

    public static Dictionary<string, object?> With(this Dictionary<string, object?> all, object more)
    {
        foreach (var p in more.GetType().GetProperties()) all[p.Name] = p.GetValue(more);
        return all;
    }
}
