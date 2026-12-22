using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

public static class TypedValues
{
    public static void Add(this Utf8JsonWriter w, TypedValue v)
    {
        using var _ = w.Object();
        w.Put("code", v.TypeCode);
        switch (v.TypeCode)
        {
            case >= 1 and <= 9 or 100 or 102 or >= 300 and <= 309 or >= 1000 and <= 1003 or 1005: w.Put("value", v.Value?.ToString() ?? ""); break;
            case >= 10 and <= 18 or >= 1010 and <= 1013: w.Put("value", (Point3d)v.Value); break;
            case >= 40 and <= 59 or >= 1040 and <= 1042: w.Put("value", (double)v.Value); break;
            case >= 60 and <= 79 or >= 90 and <= 99 or 1070 or 1071: w.Put("value", Convert.ToInt32(v.Value)); break;
            case >= 290 and <= 299: w.Put("value", Convert.ToInt32(v.Value) != 0); break;
            case 310 or 1004 when v.Value is byte[] bytes: w.Put("value_kind", "binary").Put("byte_count", bytes.Length).Put("value", Convert.ToHexStringLower(bytes)); break;
            default: w.Put("value_kind", "unhandled"); break;
        }
    }
}
