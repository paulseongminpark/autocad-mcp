using System.Text.Json;

namespace AutocadMcp.Ir;

sealed class DiffSketch(DiffTolerance tolerance)
{
    const double Rounding = 1e-15;

    int shape, numbers;
    double at, reach, size;

    public static (int Shape, double At, double Reach) Of(JsonElement geometry, DiffTolerance tolerance)
    {
        var sketch = new DiffSketch(tolerance);
        sketch.Add(geometry, null, 17);
        return (sketch.shape, sketch.at, sketch.reach + sketch.numbers * sketch.size * Rounding);
    }

    void Add(JsonElement value, string? key, int path)
    {
        var what = 0;
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                var weight = 1 + (uint)path / (double)uint.MaxValue;
                var part = weight * value.GetDouble();
                at += part;
                size += Math.Abs(part);
                reach += weight * tolerance.For(key);
                numbers++;
                what = 1;
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject()) Add(property.Value, property.Name, HashCode.Combine(path, property.Name));
                what = value.GetPropertyCount();
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) Add(item, key, HashCode.Combine(path, ++what));
                break;
            case JsonValueKind.String: what = value.GetString()!.GetHashCode(); break;
            case JsonValueKind.True: what = 2; break;
            case JsonValueKind.False: what = 3; break;
        }
        shape += HashCode.Combine(path, what);
    }
}
