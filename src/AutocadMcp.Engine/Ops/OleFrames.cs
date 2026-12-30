using System.Buffers.Binary;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class OleFrames
{
    const int Head = 128, Corners = 2;

    public static void Transform(Entity entity, Matrix3d motion)
    {
        if (entity is not Ole2Frame frame) { entity.TransformBy(motion); return; }
        if (!Vector3d.XAxis.TransformBy(motion).IsCodirectionalTo(Vector3d.XAxis) || !Vector3d.YAxis.TransformBy(motion).IsCodirectionalTo(Vector3d.YAxis))
            throw new OpError("OLE_NOT_TURNED", $"{frame.Handle} is an OLE frame, which can be moved and enlarged but not rotated or mirrored");
        Place(frame, Moved(Position(frame), motion));
    }

    public static bool Stretch(Entity entity, IntegerCollection points, Vector3d by)
    {
        if (entity is not Ole2Frame frame) { entity.MoveStretchPointsAt(points, by); return true; }
        using var loaded = (Ole2Frame)frame.Clone();
        loaded.MoveStretchPointsAt(points, by);
        if (Same(loaded.Position3d, Position(frame))) return false;
        Place(frame, loaded.Position3d);
        return true;
    }

    static void Place(Ole2Frame frame, Rectangle3d to)
    {
        if (IsLoaded(frame)) frame.Position3d = to;
        else
        {
            var fields = new FieldTape();
            frame.DwgOut(fields);
            if (fields.Chunks.FirstOrDefault(chunk => chunk.Length >= Head && chunk.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x80, 0x55])) is not { } data) throw new OpError("OLE_WITHOUT_DATA", $"{frame.Handle} is an OLE frame without data, which has no place to move");
            var at = Corners;
            foreach (var corner in (Point3d[])[to.UpperLeft, to.UpperRight, to.LowerRight, to.LowerLeft])
                foreach (var part in corner.ToArray()) { BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(at), part); at += sizeof(double); }
            frame.DwgIn(fields);
        }
        if (!Same(Position(frame), to)) throw new OpError("OLE_NOT_MOVED", $"AutoCAD left the OLE frame {frame.Handle} where it was");
    }

    static Rectangle3d Position(Ole2Frame frame)
    {
        if (IsLoaded(frame)) return frame.Position3d;
        using var loaded = (Ole2Frame)frame.Clone();
        return loaded.Position3d;
    }

    static bool IsLoaded(Ole2Frame frame) => frame.Position3d is var at && at.UpperRight != at.LowerLeft;

    static Rectangle3d Moved(Rectangle3d r, Matrix3d by) => new(r.UpperLeft.TransformBy(by), r.UpperRight.TransformBy(by), r.LowerLeft.TransformBy(by), r.LowerRight.TransformBy(by));

    static bool Same(Rectangle3d a, Rectangle3d b) => a.UpperLeft == b.UpperLeft && a.UpperRight == b.UpperRight && a.LowerLeft == b.LowerLeft && a.LowerRight == b.LowerRight;
}
