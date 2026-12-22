using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

public readonly ref struct Nest(Utf8JsonWriter w, bool list)
{
    public void Dispose()
    {
        if (list) w.WriteEndArray(); else w.WriteEndObject();
    }
}

public static class JsonPut
{
    extension(Utf8JsonWriter w)
    {
        public Nest Object() { w.WriteStartObject(); return new(w, false); }
        public Nest Object(string name) { w.WriteStartObject(name); return new(w, false); }
        public Nest List() { w.WriteStartArray(); return new(w, true); }
        public Nest List(string name) { w.WriteStartArray(name); return new(w, true); }

        public Utf8JsonWriter Put(string name, string? value) { w.WriteString(name, value); return w; }
        public Utf8JsonWriter Put(string name, bool value) { w.WriteBoolean(name, value); return w; }
        public Utf8JsonWriter Put(string name, int value) { w.WriteNumber(name, value); return w; }
        public Utf8JsonWriter Put(string name, double value) { w.WritePropertyName(name); w.Add(value); return w; }
        public Utf8JsonWriter Put(string name, ObjectId value) => w.Put(name, value.Handle);
        public Utf8JsonWriter Put(string name, Handle value) { w.WritePropertyName(name); w.Add(value); return w; }
        public Utf8JsonWriter Put(string name, Point3d value) { w.WritePropertyName(name); w.Add(value); return w; }
        public Utf8JsonWriter Put(string name, Vector3d value) { w.WritePropertyName(name); w.Add(value.X, value.Y, value.Z); return w; }
        public Utf8JsonWriter Put(string name, Point2d value) { w.WritePropertyName(name); w.Add(value); return w; }
        public Utf8JsonWriter Put(string name, Vector2d value) { w.WritePropertyName(name); w.Add(value.X, value.Y); return w; }
        public Utf8JsonWriter Put(string name, params ReadOnlySpan<double> values) { w.WritePropertyName(name); w.Add(values); return w; }
        public Utf8JsonWriter Put(string name, ReadOnlySpan<string> values) { using (w.List(name)) foreach (var x in values) w.WriteStringValue(x); return w; }
        public Utf8JsonWriter Put(string name, int count, Func<int, Point3d> at) { using (w.List(name)) for (var i = 0; i < count; i++) w.Add(at(i)); return w; }
        public Utf8JsonWriter Put(string name, int count, Func<int, Point2d> at) { using (w.List(name)) for (var i = 0; i < count; i++) w.Add(at(i)); return w; }
        public Utf8JsonWriter Put(string name, int count, Func<int, double> at) { using (w.List(name)) for (var i = 0; i < count; i++) w.Add(at(i)); return w; }

        public Utf8JsonWriter PutXY(string name, Point2d p) { using (w.Object(name)) w.Put("x", p.X).Put("y", p.Y); return w; }
        public Utf8JsonWriter PutXYZ(string name, Point3d p) { using (w.Object(name)) w.Put("x", p.X).Put("y", p.Y).Put("z", p.Z); return w; }
        public Utf8JsonWriter PutXYZ(string name, Vector3d v) => w.PutXYZ(name, Point3d.Origin + v);

        public void Add(Point3d p) => w.Add(p.X, p.Y, p.Z);
        public void Add(Point2d p) => w.Add(p.X, p.Y);
        public void Add(params ReadOnlySpan<double> values) { using (w.List()) foreach (var x in values) w.Add(x); }
        public void Add(double value)
        {
            if (double.IsFinite(value)) w.WriteNumberValue(value == 0 ? 0 : value); else w.WriteNullValue();
        }
        public void Add(Handle value)
        {
            Span<byte> text = stackalloc byte[16];
            value.Value.TryFormat(text, out var length, "X");
            w.WriteStringValue(text[..length]);
        }
    }
}
