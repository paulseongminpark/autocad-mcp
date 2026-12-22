using System.Text;
using System.Text.Json;

namespace AutocadMcp.Ir;

sealed record DiffTolerance(double Length, double Angle = 1e-9, double Scale = 1e-9)
{
    public const double LargeCoordinate = 1e6;
    public const double LargeCoordinateRelative = 1e-9;

    static bool IsAngle(string? key) => key is "start_angle" or "end_angle" or "rotation";

    static bool IsRatio(string? key) => key is "scale" or "bulge" or "minor_ratio";

    double For(string? key) => IsAngle(key) ? Angle : IsRatio(key) ? Scale : Length;

    public DiffTolerance Widened(IEnumerable<DiffEntity> entities)
    {
        var extent = 0.0;
        foreach (var entity in entities) extent = Math.Max(extent, Extent(entity.Geometry, null));
        return extent <= LargeCoordinate ? this : this with { Length = Math.Max(Length, extent * LargeCoordinateRelative) };
    }

    static double Extent(JsonElement value, string? key)
    {
        var extent = 0.0;
        switch (value.ValueKind)
        {
            case JsonValueKind.Number when !IsAngle(key) && !IsRatio(key):
                return Math.Abs(value.GetDouble());
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject()) extent = Math.Max(extent, Extent(property.Value, property.Name));
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) extent = Math.Max(extent, Extent(item, key));
                break;
        }
        return extent;
    }

    public bool Within(JsonElement a, JsonElement b, string? key = null)
    {
        if (a.Absent() || b.Absent()) return a.Absent() && b.Absent();
        if (a.ValueKind != b.ValueKind) return false;
        switch (a.ValueKind)
        {
            case JsonValueKind.Number: return Math.Abs(a.GetDouble() - b.GetDouble()) <= For(key);
            case JsonValueKind.Object:
                if (a.GetPropertyCount() != b.GetPropertyCount()) return false;
                foreach (var property in a.EnumerateObject())
                    if (!b.TryGetProperty(property.Name, out var other) || !Within(property.Value, other, property.Name)) return false;
                return true;
            case JsonValueKind.Array:
                if (a.GetArrayLength() != b.GetArrayLength()) return false;
                using (var others = b.EnumerateArray())
                    foreach (var item in a.EnumerateArray())
                        if (!others.MoveNext() || !Within(item, others.Current, key)) return false;
                return true;
            default: return DiffValues.Same(a, b);
        }
    }

    public void Quantized(StringBuilder into, JsonElement value, string? key = null)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number when For(key) > 0:
                into.Append(SortedJson.Float(Math.Round(value.GetDouble() / For(key))));
                break;
            case JsonValueKind.Object:
                into.Append('{');
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    DiffValues.Quote(into, property.Name);
                    Quantized(into.Append(':'), property.Value, property.Name);
                    into.Append(',');
                }
                into.Append('}');
                break;
            case JsonValueKind.Array:
                into.Append('[');
                foreach (var item in value.EnumerateArray())
                {
                    Quantized(into, item, key);
                    into.Append(',');
                }
                into.Append(']');
                break;
            default: DiffValues.Canonical(into, value); break;
        }
    }
}

static class DiffGeometry
{
    public static DiffJoin Join(IReadOnlyList<DiffEntity> before, IReadOnlyList<DiffEntity> after, DiffTolerance requested)
    {
        var tolerance = requested.Widened(before.Concat(after));
        var join = new DiffJoin();
        var (left, right) = Exact(before, after, join);
        (left, right) = Near(left, right, tolerance, join);
        foreach (var (lefts, rights) in ByTypeAndLayer(left, right))
        {
            var n = Math.Min(lefts.Count, rights.Count);
            for (var i = 0; i < n; i++)
            {
                var changed = DiffEntity.Changes(lefts[i], rights[i]);
                changed.Remove("xdata");
                if (changed.Count == 0) join.Unchanged++;
                else join.Modified.Add(new DiffPair(rights[i].Order.Length > 0 ? rights[i].Order : lefts[i].Order, lefts[i], rights[i], changed));
            }
            join.Added.AddRange(rights.Skip(n));
            join.Removed.AddRange(lefts.Skip(n));
        }
        return join;
    }

    static (List<DiffEntity>, List<DiffEntity>) Exact(IReadOnlyList<DiffEntity> before, IReadOnlyList<DiffEntity> after, DiffJoin join)
    {
        var text = new StringBuilder();
        string Key(in DiffEntity entity)
        {
            text.Clear();
            DiffValues.Canonical(text, entity.DxfName, true);
            DiffValues.Canonical(text.Append('\u0001'), entity.Layer, true);
            DiffValues.Canonical(text.Append('\u0001'), entity.Geometry, true);
            return text.ToString();
        }

        var waiting = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        foreach (var i in Enumerable.Range(0, after.Count).OrderBy(i => after[i].Order, StringComparer.Ordinal))
        {
            var key = Key(after[i]);
            if (!waiting.TryGetValue(key, out var queue)) waiting[key] = queue = new Queue<int>();
            queue.Enqueue(i);
        }
        var taken = new bool[after.Count];
        var left = new List<DiffEntity>();
        foreach (var entity in before.OrderBy(e => e.Order, StringComparer.Ordinal))
        {
            if (waiting.TryGetValue(Key(entity), out var queue) && queue.TryDequeue(out var i))
            {
                taken[i] = true;
                join.Unchanged++;
            }
            else left.Add(entity);
        }
        return (left, [.. after.Where((_, i) => !taken[i])]);
    }

    static (List<DiffEntity>, List<DiffEntity>) Near(List<DiffEntity> before, List<DiffEntity> after, DiffTolerance tolerance, DiffJoin join)
    {
        var left = new List<DiffEntity>();
        var right = new List<DiffEntity>();
        foreach (var (lefts, rights) in ByTypeAndLayer(before, after))
        {
            var used = new bool[rights.Count];
            var first = 0;
            foreach (var entity in lefts)
            {
                while (first < used.Length && used[first]) first++;
                var found = -1;
                for (var j = first; j < rights.Count && found < 0; j++)
                    if (!used[j] && tolerance.Within(entity.Geometry, rights[j].Geometry)) found = j;
                if (found < 0) left.Add(entity);
                else
                {
                    used[found] = true;
                    join.Unchanged++;
                }
            }
            right.AddRange(rights.Where((_, j) => !used[j]));
        }
        return (left, right);
    }

    static IEnumerable<(List<DiffEntity> Before, List<DiffEntity> After)> ByTypeAndLayer(List<DiffEntity> before, List<DiffEntity> after)
    {
        var groups = new Dictionary<(string?, string?), (List<DiffEntity> Before, List<DiffEntity> After)>();
        (List<DiffEntity> Before, List<DiffEntity> After) Group(in DiffEntity entity)
        {
            var key = (entity.DxfName.Str(), entity.Layer.Str());
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = ([], []);
            return group;
        }

        foreach (var entity in before) Group(entity).Before.Add(entity);
        foreach (var entity in after) Group(entity).After.Add(entity);
        return groups
            .OrderBy(g => g.Key.Item1 ?? "", StringComparer.Ordinal).ThenBy(g => g.Key.Item2 ?? "", StringComparer.Ordinal)
            .Select(g => ((List<DiffEntity>)[.. g.Value.Before.OrderBy(e => e.Order, StringComparer.Ordinal)], (List<DiffEntity>)[.. g.Value.After.OrderBy(e => e.Order, StringComparer.Ordinal)]));
    }
}
