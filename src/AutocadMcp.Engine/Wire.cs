using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine;

public readonly record struct Vertex(double X, double Y, double Z = 0, double Bulge = 0, double StartWidth = 0, double EndWidth = 0)
{
    public Point3d Point => new(X, Y, Z);
    public Point2d Flat => new(X, Y);
}

public static class Wire
{
    public const string Range = "from -1e15 to 1e15";
    const double Largest = 1e15;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters =
        {
            new Real(), new Whole<int>(), new Whole<short>(), new Choices(), new Flag(), new Words(),
            new Tuple<Point3d>(3, v => new(v[0], v[1], v[2]), p => [p.X, p.Y, p.Z]),
            new Tuple<Vector3d>(3, v => new(v[0], v[1], v[2]), p => [p.X, p.Y, p.Z]),
            new Tuple<Point2d>(2, v => new(v[0], v[1]), p => [p.X, p.Y]),
            new Tuple<Vector2d>(2, v => new(v[0], v[1]), p => [p.X, p.Y]),
            new Tuple<Vertex>(3, v => new(v[0], v[1], v[2]), p => [p.X, p.Y, p.Z], ["bulge", "start_width", "end_width"], (v, x) => v with { Bulge = x[0], StartWidth = x[1], EndWidth = x[2] }),
            new Named<ObjectId>(id => id.IsNull ? "" : id.Handle.ToString()),
            new Named<Handle>(h => h.ToString()),
            new Streamed()
        }
    };

    public static Utf8JsonWriter Writer(Stream to) => new(to, new JsonWriterOptions { Encoder = Options.Encoder, SkipValidation = true });

    public static JsonNode Schema(Type type)
    {
        var plain = Nullable.GetUnderlyingType(type) ?? type;
        if (plain == typeof(Point3d) || plain == typeof(Vector3d)) return Place("[x, y, z] or {x, y, z}");
        if (plain == typeof(Point2d) || plain == typeof(Vector2d)) return Place("[x, y] or {x, y}");
        if (plain == typeof(Vertex)) return Place("[x, y, z] or {x, y, z, bulge, start_width, end_width}");
        if (plain == typeof(double)) return new JsonObject { ["type"] = "number" };
        if (plain == typeof(int) || plain == typeof(short) || plain == typeof(byte)) return new JsonObject { ["type"] = "integer" };
        if (plain == typeof(bool)) return new JsonObject { ["type"] = "boolean" };
        if (plain == typeof(string)) return new JsonObject { ["type"] = "string" };
        if (plain == typeof(JsonElement)) return new JsonObject();
        if (plain.IsArray) return new JsonObject { ["type"] = "array", ["items"] = Schema(plain.GetElementType()!) };
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(plain.GetProperties().Select(p => KeyValuePair.Create<string, JsonNode?>(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name), Schema(p.PropertyType))))
        };
    }

    static JsonObject Place(string shape) => new() { ["type"] = new JsonArray("array", "object"), ["description"] = shape };

    static T ReadWhole<T>(ref Utf8JsonReader r) where T : INumberBase<T>
    {
        var value = ReadNumber(ref r);
        if (!double.IsInteger(value)) throw Unusable("whole number expected");
        try { return T.CreateChecked(value); }
        catch (OverflowException) { throw Unusable($"{value} is out of range"); }
    }

    public static bool Fits(double number) => Math.Abs(number) <= Largest;

    public static double Number(JsonElement given)
    {
        try { return given.Deserialize<double>(Options); }
        catch (JsonException e) { throw new OpError("INVALID_ARGUMENT", (e.InnerException ?? e).Message); }
    }

    static JsonException Unusable(string why) => new(why, new FormatException(why));

    static double ReadNumber(ref Utf8JsonReader r) => r.TokenType switch
    {
        JsonTokenType.Number => r.GetDouble() is var n && Fits(n) ? n : throw Unusable($"{n} is out of range; a number must be {Range}"),
        JsonTokenType.True => 1,
        JsonTokenType.False => 0,
        _ => throw Unusable("number expected")
    };

    static void WriteNumber(Utf8JsonWriter w, double v)
    {
        if (double.IsFinite(v)) w.WriteNumberValue(v == 0 ? 0 : v); else w.WriteNullValue();
    }

    sealed class Real : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => ReadNumber(ref r);
        public override void Write(Utf8JsonWriter w, double v, JsonSerializerOptions o) => WriteNumber(w, v);
    }

    sealed class Whole<T> : JsonConverter<T> where T : INumberBase<T>
    {
        public override T Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => ReadWhole<T>(ref r);
        public override void Write(Utf8JsonWriter w, T v, JsonSerializerOptions o) => w.WriteNumberValue(int.CreateChecked(v));
    }

    sealed class Choices : JsonConverterFactory
    {
        public override bool CanConvert(Type t) => t.IsEnum;
        public override JsonConverter CreateConverter(Type t, JsonSerializerOptions o) => (JsonConverter)Activator.CreateInstance(typeof(Choice<>).MakeGenericType(t))!;
    }

    sealed class Choice<T> : JsonConverter<T> where T : struct, Enum
    {
        static readonly bool Combines = typeof(T).IsDefined(typeof(FlagsAttribute), false);

        public override T Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
        {
            var value = ReadWhole<int>(ref r);
            var choice = (T)Enum.ToObject(typeof(T), value);
            if (Combines || Enum.IsDefined(choice)) return choice;
            throw Unusable($"{value} is none of {string.Join(", ", Enum.GetValues<T>().Select(v => $"{v:D} ({v})"))}");
        }

        public override void Write(Utf8JsonWriter w, T v, JsonSerializerOptions o) => w.WriteNumberValue(Convert.ToInt32(v));
    }

    sealed class Flag : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => ReadNumber(ref r) != 0;
        public override void Write(Utf8JsonWriter w, bool v, JsonSerializerOptions o) => w.WriteBooleanValue(v);
    }

    sealed class Words : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.TokenType == JsonTokenType.String ? r.GetString()!
            : throw Unusable("string expected");
        public override void Write(Utf8JsonWriter w, string v, JsonSerializerOptions o) => w.WriteStringValue(v);
    }

    sealed class Tuple<T>(int size, Func<double[], T> make, Func<T, double[]> split, string[]? extras = null, Func<T, double[], T>? extend = null) : JsonConverter<T>
    {
        static readonly string[] Axes = ["x", "y", "z"];

        public override T Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
        {
            var axes = new double[3];
            var more = new double[extras?.Length ?? 0];
            if (r.TokenType == JsonTokenType.StartArray)
            {
                var n = 0;
                while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                {
                    if (n == 3) throw Wrong();
                    axes[n++] = ReadNumber(ref r);
                }
                if (n < 2) throw Wrong();
            }
            else if (r.TokenType == JsonTokenType.StartObject)
                while (r.Read() && r.TokenType != JsonTokenType.EndObject)
                {
                    var name = r.GetString()!;
                    r.Read();
                    if (Array.IndexOf(Axes, name) is >= 0 and var i) axes[i] = ReadNumber(ref r);
                    else if (extras is not null && Array.IndexOf(extras, name) is >= 0 and var k) more[k] = ReadNumber(ref r);
                    else throw Unusable($"unknown field {name}");
                }
            else throw Wrong();
            var made = make(axes);
            return extend is null ? made : extend(made, more);
        }

        public override void Write(Utf8JsonWriter w, T v, JsonSerializerOptions o)
        {
            w.WriteStartArray();
            foreach (var x in split(v).AsSpan(0, size)) WriteNumber(w, x);
            w.WriteEndArray();
        }

        static JsonException Wrong() => Unusable("[x, y], [x, y, z] or {x, y, z} expected");
    }

    sealed class Named<T>(Func<T, string> text) : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter w, T v, JsonSerializerOptions o) => w.WriteStringValue(text(v));
    }

    sealed class Streamed : JsonConverter<Action<Utf8JsonWriter>>
    {
        public override Action<Utf8JsonWriter> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter w, Action<Utf8JsonWriter> v, JsonSerializerOptions o) => v(w);
    }
}
