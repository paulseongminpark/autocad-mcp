using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Engine;

public enum Needs { Database, Document, Window }

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class OpAttribute(string id, string summary = "") : Attribute
{
    public string Id => id;
    public string Summary => summary;
    public bool Writes { get; init; }
    public bool Settles { get; init; }
    public Needs Needs { get; init; }
}

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class AlsoAttribute(params string[] names) : Attribute { public string[] Names => names; }

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class RestAttribute(Type of, string prefix = "") : Attribute
{
    public IReadOnlyDictionary<string, PropertyInfo> Properties { get; } = of.GetProperties().Where(p => p.CanWrite && p.Name.StartsWith(prefix)).ToDictionary(p => p.Name.ToLowerInvariant());
}

public sealed class OpError(string code, string message, object? result = null) : Exception(message)
{
    public const string DocumentRequired = "DOCUMENT_REQUIRED";

    public string Code => code;
    public object? Result => result;
}

public sealed class Op
{
    static readonly HashSet<string> Reserved = ["schema", "operation", "args", "write_mode", "host_mode", "job_id", "request_id"];
    static readonly Dictionary<string, Op> Known = Load(typeof(Op).Assembly.GetTypes().Concat(Screen.Types()));
    static readonly JsonElement None = JsonElement.Parse("{}");

    readonly MethodInfo method;
    readonly Argument[] arguments;

    public OpAttribute Declared { get; }
    public static IReadOnlyCollection<Op> All => Known.Values;

    Op(OpAttribute declared, MethodInfo method)
    {
        Declared = declared;
        this.method = method;
        arguments = [.. method.GetParameters().Skip(1).Select(p => new Argument(p))];
    }

    static Dictionary<string, Op> Load(IEnumerable<Type> types) => types
        .Where(t => t is { IsAbstract: true, IsSealed: true })
        .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        .SelectMany(m => m.GetCustomAttributes<OpAttribute>().Select(a => new Op(a, m)))
        .ToDictionary(o => o.Declared.Id);

    public static Op Find(string id) => Known.TryGetValue(id, out var op) ? op : throw new OpError("OPERATION_NOT_IMPLEMENTED", $"operation '{id}' is not implemented");

    public static bool OnlyReads(string id) => !Known.TryGetValue(id, out var op) || !op.Declared.Writes;

    public void Admit(string host)
    {
        if (Declared.Needs == Needs.Window && !Screen.Here) throw new OpError("HOST_UNAVAILABLE", $"{Declared.Id} needs the full AutoCAD window");
        if (Declared.Needs != Needs.Database && host == "side_database") throw new OpError(OpError.DocumentRequired, $"{Declared.Id} works on an open document, not on a side database");
    }

    public (JsonElement Args, string[] Ignored) Given(JsonElement request)
    {
        if (request.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return (None, []);
        if (!request.TryGetProperty("operation", out var named) || named.ValueKind != JsonValueKind.String || !named.ValueEquals(Declared.Id)) return (request, []);
        var args = request.TryGetProperty("args", out var inner) && inner.ValueKind == JsonValueKind.Object ? JsonObject.Create(inner)! : [];
        var beside = request.EnumerateObject().Where(p => !Reserved.Contains(p.Name)).ToLookup(p => arguments.Any(x => x.Answers(p.Name)));
        foreach (var p in beside[true]) args.TryAdd(p.Name, p.Value.Deserialize<JsonNode>());
        return (JsonSerializer.SerializeToElement(args), [.. beside[false].Select(p => p.Name)]);
    }

    public object? Run(Job job, JsonElement args)
    {
        var unknown = args.EnumerateObject().Select(p => p.Name).Where(n => !Reserved.Contains(n) && !arguments.Any(x => x.Answers(n))).ToArray();
        if (unknown.Length > 0)
            throw new OpError("INVALID_ARGUMENT", $"unknown argument {string.Join(", ", unknown)}; {Declared.Id} takes {(arguments.Length == 0 ? "no arguments" : string.Join(", ", arguments.Select(x => x.Name)))}");
        var values = new object?[arguments.Length + 1];
        values[0] = job;
        for (var i = 0; i < arguments.Length; i++) values[i + 1] = arguments[i].Read(args);
        return method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, values, null);
    }

    public JsonObject Describe() => new()
    {
        ["id"] = Declared.Id,
        ["summary"] = Declared.Summary,
        ["writes"] = Declared.Writes,
        ["needs"] = Declared.Needs.ToString().ToLowerInvariant(),
        ["args"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(arguments.SelectMany(x => x.Schemas())),
            ["required"] = new JsonArray([.. arguments.Where(x => x.Required).Select(x => (JsonNode)x.Name)]),
            ["additionalProperties"] = false
        }
    };

    sealed class Argument(ParameterInfo parameter)
    {
        readonly RestAttribute? rest = parameter.GetCustomAttribute<RestAttribute>();
        readonly string[] names = [JsonNamingPolicy.SnakeCaseLower.ConvertName(parameter.Name!), .. parameter.GetCustomAttribute<AlsoAttribute>()?.Names ?? []];

        public string Name => names[0];
        public bool Required => !parameter.HasDefaultValue && rest is null;
        public bool Answers(string name) => names.Contains(name) || rest?.Properties.ContainsKey(name) == true;

        public object? Read(JsonElement args)
        {
            if (rest is not null)
                return args.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null && rest.Properties.ContainsKey(p.Name)).ToDictionary(p => rest.Properties[p.Name], p => p.Value);
            var given = args.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null && names.Contains(p.Name)).ToArray();
            if (given.Any(p => !JsonNode.DeepEquals(p.Value.Deserialize<JsonNode>(), given[0].Value.Deserialize<JsonNode>())))
                throw new OpError("INVALID_ARGUMENT", $"{string.Join(", ", given.Select(p => p.Name))} name one argument and hold different values");
            if (given is [var one, ..])
                try { return one.Value.Deserialize(parameter.ParameterType, Wire.Options); }
                catch (JsonException e) { throw new OpError("INVALID_ARGUMENT", $"{one.Name}: {e.InnerException?.Message ?? e.Message}"); }
            if (Required) throw new OpError("MISSING_ARG", $"{Name} is required");
            return parameter.DefaultValue ?? (parameter.ParameterType.IsValueType && Nullable.GetUnderlyingType(parameter.ParameterType) is null ? Activator.CreateInstance(parameter.ParameterType) : null);
        }

        public IEnumerable<KeyValuePair<string, JsonNode?>> Schemas() => rest is null ? [new(Name, Schema())]
            : rest.Properties.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, p.Value.PropertyType == typeof(string) || p.Value.PropertyType.IsPrimitive ? Wire.Schema(p.Value.PropertyType) : new JsonObject()));

        JsonNode Schema()
        {
            var node = Wire.Schema(parameter.ParameterType);
            if (parameter.GetCustomAttribute<DescriptionAttribute>() is { } d) node["description"] = d.Description;
            if (parameter is { HasDefaultValue: true, DefaultValue: not null }) node["default"] = JsonValue.Create(parameter.DefaultValue);
            return node;
        }
    }
}
