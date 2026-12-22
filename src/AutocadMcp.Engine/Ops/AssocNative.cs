using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static unsafe class AssocNative
{
    const string Acdb = Libraries.Acdb;

    [DllImport(Acdb, EntryPoint = "?isDisabled@AcDbAssocNetworkEvaluationDisabler@@SA_NPEBVAcDbDatabase@@@Z")] [return: MarshalAs(UnmanagedType.I1)] static extern bool IsDisabled(nint database);
    [DllImport(Acdb, EntryPoint = "??0AcDbAssocNetworkEvaluationDisabler@@QEAA@PEAVAcDbDatabase@@_N@Z")] static extern nint Disabler(nint* previous, nint database, byte disable);
    [DllImport(Acdb, EntryPoint = "?doNotCheckNewlyAddedConstraints@AcDbAssoc2dConstraintGroup@@SA_NXZ")] [return: MarshalAs(UnmanagedType.I1)] public static extern bool SkipsNewConstraintChecks();
    [DllImport(Acdb, EntryPoint = "?getControllingActionBody@AcDbAssocArrayActionBody@@SA?AVAcDbObjectId@@PEBVAcDbEntity@@PEBVAcDbItemLocator@@@Z")] static extern nint ArrayBody(out ObjectId body, nint entity, nint locator);
    [DllImport(Acdb, EntryPoint = "?setValueParam@AcDbAssocAction@@QEAA?AW4ErrorStatus@Acad@@AEBVAcString@@AEBVAcDbEvalVariant@@00AEAV4@_NH@Z")] static extern ErrorStatus SetValueParam(nint action, in Text name, nint value, in Text expression, in Text evaluator, ref Text error, byte silent, int index);
    [DllImport(Acdb, EntryPoint = "?evaluateExpression@AcDbAssocVariable@@SA?AW4ErrorStatus@Acad@@AEBVAcString@@0AEBVAcDbObjectId@@AEAVAcDbEvalVariant@@AEAV4@3@Z")] static extern ErrorStatus Evaluate(in Text expression, in Text evaluator, in ObjectId network, nint value, ref Text assigned, ref Text error);
    [DllImport(Acdb, EntryPoint = "??0AcDbEvalVariant@@QEAA@XZ")] static extern nint NewVariant(nint variant);
    [DllImport(Acdb, EntryPoint = "??0AcDbEvalVariant@@QEAA@N@Z")] static extern nint NewVariant(nint variant, double value);
    [DllImport(Acdb, EntryPoint = "??1AcDbEvalVariant@@UEAA@XZ")] static extern void FreeVariant(nint variant);
    [DllImport(Acdb, EntryPoint = "?getValue@AcDbEvalVariant@@QEBA?AW4ErrorStatus@Acad@@AEAN@Z")] static extern ErrorStatus Get(nint variant, out double value);
    [DllImport(Acdb, EntryPoint = "?getValue@AcDbEvalVariant@@QEBA?AW4ErrorStatus@Acad@@AEAH@Z")] static extern ErrorStatus Get(nint variant, out int value);
    [DllImport(Acdb, EntryPoint = "?getValue@AcDbEvalVariant@@QEBA?AW4ErrorStatus@Acad@@AEAVAcString@@@Z")] static extern ErrorStatus Get(nint variant, ref Text value);
    [DllImport(Acdb, EntryPoint = "?getValue@AcDbEvalVariant@@QEBA?AW4ErrorStatus@Acad@@AEAVAcGePoint3d@@@Z")] static extern ErrorStatus Get(nint variant, out Autodesk.AutoCAD.Geometry.Point3d value);
    [DllImport("acpal.dll", EntryPoint = "?acHeapFree@@YAXPEAX0@Z")] static extern void Free(nint heap, void* block);

    const int VariantSize = 64;

    public static bool EvaluationDisabled(Database db) => IsDisabled(db.UnmanagedObject);

    public static void DisableEvaluation(Database db, bool disable)
    {
        var previous = stackalloc nint[2];
        Disabler(previous, db.UnmanagedObject, (byte)(disable ? 1 : 0));
    }

    public static ObjectId ArrayBody(Entity array)
    {
        ArrayBody(out var body, array.UnmanagedObject, 0);
        return body;
    }

    public static void SetValueParam(AssocAction action, string name, double value)
    {
        var memory = stackalloc byte[VariantSize];
        var variant = (nint)memory;
        fixed (char* p = name)
        {
            Text error = default;
            NewVariant(variant, value);
            try { Check(SetValueParam(action.UnmanagedObject, new Text(p, name.Length), variant, default, default, ref error, 1, 0), error.Take()); }
            finally { FreeVariant(variant); }
        }
    }

    public static (ErrorStatus Status, object? Value, string Message) Evaluate(string expression, ObjectId network)
    {
        var memory = stackalloc byte[VariantSize];
        var variant = (nint)memory;
        fixed (char* p = expression)
        {
            Text assigned = default, error = default, text = default;
            NewVariant(variant);
            try
            {
                var status = Evaluate(new Text(p, expression.Length), default, network, variant, ref assigned, ref error);
                assigned.Take();
                object? value = status != ErrorStatus.OK ? null
                    : Get(variant, out double real) == ErrorStatus.OK ? real
                    : Get(variant, out int whole) == ErrorStatus.OK ? whole
                    : Get(variant, out Autodesk.AutoCAD.Geometry.Point3d point) == ErrorStatus.OK ? point
                    : Get(variant, ref text) == ErrorStatus.OK ? text.Take() : null;
                return (status, value, error.Take());
            }
            finally { FreeVariant(variant); }
        }
    }

    static void Check(ErrorStatus status, string message)
    {
        if (status != ErrorStatus.OK) throw new Autodesk.AutoCAD.Runtime.Exception(status, message);
    }

    [StructLayout(LayoutKind.Explicit, Size = 48, CharSet = CharSet.Unicode)]
    internal struct Text(char* text, int length)
    {
        const uint OnHeap = 0x80000000;

        [FieldOffset(4)] uint size = (uint)length | OnHeap;
        [FieldOffset(8)] fixed char inline[20];
        [FieldOffset(8)] char* heap = text;
        [FieldOffset(16)] nint utf8 = 0;
        [FieldOffset(24)] int allocated = length + 1;

        public string Take()
        {
            var count = (int)(size & 0x3FFFFFFF);
            if ((size & OnHeap) == 0) fixed (char* p = inline) return new string(p, 0, count);
            var taken = new string(heap, 0, count);
            Free(0, heap);
            this = default;
            return taken;
        }
    }
}
