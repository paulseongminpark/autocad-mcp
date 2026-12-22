using Microsoft.Win32;

namespace AutocadMcp.Compare;

sealed record Branch(Dictionary<string, (RegistryValueKind Kind, object Value)> Values, Dictionary<string, Branch> Keys)
{
    public static Branch Of(RegistryKey key) => new(ValuesOf(key), key.GetSubKeyNames().ToDictionary(name => name, name =>
    {
        using var inner = key.OpenSubKey(name)!;
        return Of(inner);
    }));

    public Branch With(Func<string, string> change) => new(
        Values.ToDictionary(v => v.Key, v => v.Value.Value is string text ? (v.Value.Kind, change(text)) : v.Value),
        Keys.ToDictionary(k => k.Key, k => k.Value.With(change)));

    public void WriteTo(RegistryKey key)
    {
        foreach (var extra in key.GetSubKeyNames().Except(Keys.Keys)) key.DeleteSubKeyTree(extra);
        var held = ValuesOf(key);
        foreach (var extra in held.Keys.Except(Values.Keys)) key.DeleteValue(extra);
        foreach (var (name, (kind, value)) in Values)
            if (!held.TryGetValue(name, out var now) || now.Kind != kind || !Same(now.Value, value)) key.SetValue(name, value, kind);
        foreach (var (name, branch) in Keys)
        {
            using var inner = key.CreateSubKey(name);
            branch.WriteTo(inner);
        }
    }

    static Dictionary<string, (RegistryValueKind Kind, object Value)> ValuesOf(RegistryKey key) =>
        key.GetValueNames().ToDictionary(name => name, name => (key.GetValueKind(name), key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!));

    static bool Same(object one, object other) => one is Array a && other is Array b ? a.Cast<object>().SequenceEqual(b.Cast<object>()) : one.Equals(other);
}
