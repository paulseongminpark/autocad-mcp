using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

sealed class FieldTape : DwgFiler
{
    readonly List<object> fields = [];
    int at;

    public IEnumerable<byte[]> Chunks => fields.OfType<byte[]>();

    T Next<T>() => (T)fields[at++];

    public override FilerType FilerType => FilerType.CopyFiler;
    public override ErrorStatus FilerStatus { get; set; } = ErrorStatus.OK;
    public override long Position => at;
    public override void ResetFilerStatus() => FilerStatus = ErrorStatus.OK;
    public override void Seek(long offset, int method) => at = checked((int)(method == 0 ? offset : at + offset));

    public override IntPtr ReadAddress() => Next<IntPtr>();
    public override byte[] ReadBinaryChunk() => Next<byte[]>();
    public override bool ReadBoolean() => Next<bool>();
    public override byte ReadByte() => Next<byte>();
    public override void ReadBytes(byte[] value) => Next<byte[]>().CopyTo(value, 0);
    public override double ReadDouble() => Next<double>();
    public override Handle ReadHandle() => Next<Handle>();
    public override ObjectId ReadHardOwnershipId() => Next<ObjectId>();
    public override ObjectId ReadHardPointerId() => Next<ObjectId>();
    public override short ReadInt16() => Next<short>();
    public override int ReadInt32() => Next<int>();
    public override long ReadInt64() => Next<long>();
    public override Point2d ReadPoint2d() => Next<Point2d>();
    public override Point3d ReadPoint3d() => Next<Point3d>();
    public override Scale3d ReadScale3d() => Next<Scale3d>();
    public override ObjectId ReadSoftOwnershipId() => Next<ObjectId>();
    public override ObjectId ReadSoftPointerId() => Next<ObjectId>();
    public override string ReadString() => Next<string>();
    public override ushort ReadUInt16() => Next<ushort>();
    public override uint ReadUInt32() => Next<uint>();
    public override ulong ReadUInt64() => Next<ulong>();
    public override Vector2d ReadVector2d() => Next<Vector2d>();
    public override Vector3d ReadVector3d() => Next<Vector3d>();

    public override void WriteAddress(IntPtr value) => fields.Add(value);
    public override void WriteBinaryChunk(byte[] value) => fields.Add(value.ToArray());
    public override void WriteBoolean(bool value) => fields.Add(value);
    public override void WriteByte(byte value) => fields.Add(value);
    public override void WriteBytes(byte[] value) => fields.Add(value.ToArray());
    public override void WriteDouble(double value) => fields.Add(value);
    public override void WriteHandle(Handle value) => fields.Add(value);
    public override void WriteHardOwnershipId(ObjectId value) => fields.Add(value);
    public override void WriteHardPointerId(ObjectId value) => fields.Add(value);
    public override void WriteInt16(short value) => fields.Add(value);
    public override void WriteInt32(int value) => fields.Add(value);
    public override void WriteInt64(long value) => fields.Add(value);
    public override void WritePoint2d(Point2d value) => fields.Add(value);
    public override void WritePoint3d(Point3d value) => fields.Add(value);
    public override void WriteScale3d(Scale3d value) => fields.Add(value);
    public override void WriteSoftOwnershipId(ObjectId value) => fields.Add(value);
    public override void WriteSoftPointerId(ObjectId value) => fields.Add(value);
    public override void WriteString(string value) => fields.Add(value ?? "");
    public override void WriteUInt16(ushort value) => fields.Add(value);
    public override void WriteUInt32(uint value) => fields.Add(value);
    public override void WriteUInt64(ulong value) => fields.Add(value);
    public override void WriteVector2d(Vector2d value) => fields.Add(value);
    public override void WriteVector3d(Vector3d value) => fields.Add(value);
}
