using Autodesk.AutoCAD.DatabaseServices;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

readonly record struct PqProblem(string Code, string Message, bool Warning = false);

sealed class PqFields
{
    public const string Schema = "SCHEMA", Class = "CLASS_ID", Kind = "CLASS_KIND", Source = "CLASS_SOURCE", Instance = "INSTANCE_ID";
    public const string Version = "1.1", Derived = "DERIVED", Thing = "THING", Stuff = "STUFF";
    const string App = "Rhino", OldApp = "COMPANY_PQ";
    const short Name = (short)DxfCode.ExtendedDataRegAppName, Text = (short)DxfCode.ExtendedDataAsciiString, Brace = (short)DxfCode.ExtendedDataControlString;
    static readonly string[] Ours = [Schema, Class, Kind, Source, Instance];

    readonly Entity entity;
    readonly bool hadOld;
    readonly Dictionary<string, List<string>> now = new(StringComparer.OrdinalIgnoreCase), old = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string? Key, TypedValue[] Values)> others = [];
    readonly List<PqProblem> problems = [];

    public PqFields(Entity entity)
    {
        this.entity = entity;
        ReadPairs(Xdata.Of(entity, App));
        var before = Xdata.Of(entity, OldApp);
        hadOld = before.Length > 0;
        ReadOld([.. before.Where(v => v.TypeCode == Text).Select(v => (string)v.Value)]);
    }

    public string? ClassId => Filled(Class);
    public string? InstanceId => Filled(Instance);
    public string? ClassKind => KindNamed(this[Kind]);
    public bool IsDerived => Same(this[Source], Derived);

    string? this[string key] => (now.GetValueOrDefault(key) ?? old.GetValueOrDefault(key))?[^1];

    public static string? KindNamed(string? kind) => Same(kind, Thing) ? Thing : Same(kind, Stuff) ? Stuff : null;

    public static bool IsPlain(string id) => id.Length > 0 && !id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or ';');

    public bool SetClass(Job job, string id, string? kind, bool derived = false) =>
        Put(job, (Schema, Version), (Class, id), (Kind, kind), (Source, derived ? Derived : null));

    public bool ClearClass(Job job) => Put(job, (Class, null), (Kind, null), (Source, null));

    public bool SetInstance(Job job, string? id) => id is null ? Put(job, (Instance, null)) : Put(job, (Schema, Version), (Instance, id));

    public bool Modernize(Job job) => old.Count > 0 && Put(job);

    public IEnumerable<PqProblem> Problems()
    {
        foreach (var problem in problems) yield return problem;
        if (!Ours.Any(k => this[k] is not null)) yield break;
        if (old.Count > 0) yield return new("XDATA_LEGACY_PRESENT", $"{OldApp} data remains; run pq_label.migrate", true);
        foreach (var key in Ours)
            if (now.TryGetValue(key, out var one) && old.TryGetValue(key, out var two) && Differing([.. one, .. two]) > 1)
                yield return new("XDATA_RHINO_LEGACY_CONFLICT", $"{App} and {OldApp} hold different values of {key}");
        if (Filled(Schema) is not { } schema) yield return new("XDATA_MISSING_SCHEMA", $"{Schema} is missing or empty");
        else if (schema != Version) yield return new("XDATA_SCHEMA_VERSION", $"{Schema} is '{schema}', not '{Version}'", true);

        if (ClassId is { } id)
        {
            if (this[Kind] is null) yield return new("XDATA_MISSING_CLASS_KIND", $"{Class} without {Kind}");
            if (!IsPlain(id)) yield return new("XDATA_INVALID_CLASS_ID", $"{Class} holds a space, a control character, a quote or a semicolon");
        }
        else
        {
            if (this[Class] is not null) yield return new("XDATA_EMPTY_CLASS", $"{Class} is empty");
            if (this[Kind] is not null) yield return new("XDATA_ORPHAN_CLASS_KIND", $"{Kind} without {Class}");
            if (this[Source] is not null) yield return new("XDATA_ORPHAN_CLASS_SOURCE", $"{Source} without {Class}");
        }
        if (this[Kind] is { } kind && ClassKind is null) yield return new("XDATA_INVALID_CLASS_KIND", $"{Kind} '{kind}' is neither {Thing} nor {Stuff}");

        if (InstanceId is { } instance)
        {
            if (ClassId is null) yield return new("XDATA_INSTANCE_WITHOUT_CLASS", $"{Instance} without {Class}; it is not exported as a labelled instance", true);
            if (!IsPlain(instance)) yield return new("XDATA_INVALID_INSTANCE_ID", $"{Instance} holds a space, a control character, a quote or a semicolon");
            if (ClassKind == Stuff) yield return new("XDATA_STUFF_HAS_INSTANCE", $"{Stuff} carries no {Instance}");
        }
        else if (this[Instance] is not null) yield return new("XDATA_EMPTY_INSTANCE", $"{Instance} is empty");

        if (this[Source] is not { } source) yield break;
        if (!IsDerived) yield return new("XDATA_INVALID_CLASS_SOURCE", $"{Source} '{source}' is not {Derived}");
        if (entity is not BlockReference) yield return new("XDATA_DERIVED_ON_NON_BLOCK", $"{Source} belongs on a block reference only");
    }

    bool Put(Job job, params (string Key, string? Value)[] fields)
    {
        var sets = fields.Length == 0 || fields.Any(f => f.Value is not null);
        if (fields.All(f => Same(this[f.Key], f.Value)) && !(sets && old.Count > 0)) return false;
        var given = fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase);
        if (fields.Length > 0) given[Schema] = Version;
        var pairs = Ours.Select(k => (Key: k, Value: given.TryGetValue(k, out var v) ? v : this[k])).Where(p => p.Value is not null)
            .Concat(old.Where(p => !IsOurs(p.Key) && !now.ContainsKey(p.Key)).Select(p => (p.Key, Value: (string?)p.Value[^1])));
        Xdata.Register(job, App);
        var target = job.Open<Entity>(entity.ObjectId, true);
        using var made = new ResultBuffer([new(Name, App), .. pairs.SelectMany(p => new TypedValue[] { new(Brace, "{"), new(Text, p.Key), new(Text, p.Value), new(Brace, "}") }), .. others.Where(o => o.Key is null || !given.ContainsKey(o.Key)).SelectMany(o => o.Values)]);
        target.XData = made;
        if (!hadOld) return true;
        using var none = new ResultBuffer(new TypedValue(Name, OldApp));
        target.XData = none;
        return true;
    }

    void ReadPairs(TypedValue[] all)
    {
        var open = -1;
        for (var i = 1; i < all.Length; i++)
        {
            var brace = all[i].TypeCode == Brace ? (string)all[i].Value : null;
            if (brace == "{")
            {
                if (open >= 0)
                {
                    problems.Add(new("XDATA_NESTED_GROUP", $"{App} data has a group inside a group"));
                    others.Add((null, all[open..i]));
                }
                open = i;
            }
            else if (open < 0)
            {
                problems.Add(brace is null ? new("XDATA_VALUE_OUTSIDE_GROUP", $"{App} data has a value outside a group") : new("XDATA_UNEXPECTED_CLOSE", $"{App} data closes a group that is not open"));
                others.Add((null, [all[i]]));
            }
            else if (brace is not null)
            {
                ReadPair(all[open..(i + 1)]);
                open = -1;
            }
            else if (all[i].TypeCode != Text) problems.Add(new("XDATA_NON_STRING_VALUE", $"{App} data has a group value that is not a text"));
        }
        if (open >= 0)
        {
            problems.Add(new("XDATA_UNCLOSED_GROUP", $"{App} data does not close a group"));
            others.Add((null, all[open..]));
        }
        TellRepeated(App, now);
    }

    void ReadPair(TypedValue[] group)
    {
        string[] texts = [.. group.Where(v => v.TypeCode == Text).Select(v => (string)v.Value)];
        if (texts.Length != 2) problems.Add(new("XDATA_INVALID_GROUP_ARITY", $"{App} data has a group of {texts.Length} texts; a key and a value are expected"));
        else if (string.IsNullOrWhiteSpace(texts[0])) problems.Add(new("XDATA_EMPTY_KEY", $"{App} data has an empty key"));
        else
        {
            Add(now, texts[0], texts[1]);
            if (IsOurs(texts[0])) return;
        }
        others.Add((texts.FirstOrDefault(), group));
    }

    void ReadOld(string[] texts)
    {
        for (var i = 0; i + 1 < texts.Length; i += 2) Add(old, texts[i], texts[i + 1]);
        if (texts.Length % 2 != 0) problems.Add(new("XDATA_ODD_LEGACY_VALUES", $"{OldApp} data has a key without a value"));
        TellRepeated(OldApp, old);
    }

    void TellRepeated(string app, Dictionary<string, List<string>> read)
    {
        foreach (var (key, values) in read.Where(p => p.Value.Count > 1))
            problems.Add(Differing(values) > 1 ? new("XDATA_CONFLICTING_KEY", $"{app} data holds {values.Count} different values of {key}") : new("XDATA_DUPLICATE_KEY", $"{app} data holds {key} {values.Count} times"));
    }

    string? Filled(string key) => this[key]?.Trim() is { Length: > 0 } value ? value : null;

    static bool IsOurs(string key) => Ours.Contains(key, StringComparer.OrdinalIgnoreCase);

    static void Add(Dictionary<string, List<string>> to, string key, string value)
    {
        if (to.TryGetValue(key, out var values)) values.Add(value); else to[key] = [value];
    }

    static int Differing(IEnumerable<string> values) => values.Distinct(StringComparer.OrdinalIgnoreCase).Count();

    static bool Same(string? one, string? two) => string.Equals(one, two, StringComparison.OrdinalIgnoreCase);
}
