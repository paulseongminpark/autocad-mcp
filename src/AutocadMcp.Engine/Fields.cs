using Autodesk.AutoCAD.DatabaseServices;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

static class Fields
{
    static readonly HashSet<string> Properties = new(["Author", "Comments", "HyperlinkBase", "Keywords", "LastSavedBy", "RevisionNumber", "Subject", "Title"], StringComparer.OrdinalIgnoreCase);

    public static void EvaluateOwn(Database db)
    {
        var when = (FieldEvaluationOptions)(db.Variable("FIELDEVAL") ?? (int)FieldEvaluationOptions.Automatic);
        if (!when.HasFlag(FieldEvaluationOptions.OnSave)) return;
        var paused = new Dictionary<ObjectId, FieldEvaluationOptions>();
        Change(db, All(db), field =>
        {
            if (field.EvaluationOption.HasFlag(FieldEvaluationOptions.OnSave) && AsksTheOpenDocument(field)) paused.Add(field.ObjectId, Set(field, FieldEvaluationOptions.Disable));
        });
        try { db.EvaluateFields(FieldEvaluationContext.Save); }
        finally { Change(db, paused.Keys, field => Set(field, paused[field.ObjectId])); }
    }

    static IEnumerable<ObjectId> All(Database db)
    {
        using var named = db.NamedObjectsDictionaryId.Read<DBDictionary>();
        return named?.Contains("ACAD_FIELDLIST") == true ? [.. DrawingVariables.Groups(named.GetAt("ACAD_FIELDLIST")).Select(g => g.Value).OfType<ObjectId>()] : [];
    }

    static bool AsksTheOpenDocument(Field field) => field.EvaluatorId.Split('.')[0] switch
    {
        "_text" or "AcObjProp" or "AcExpr" => false,
        "AcVar" => field.GetFieldCode(FieldCodeFlags.FieldCode).Split([' ', '\\'], StringSplitOptions.RemoveEmptyEntries) is not [_, var name, ..]
            || !Properties.Contains(name) && !name.StartsWith("CustomDP.", StringComparison.OrdinalIgnoreCase),
        _ => true
    };

    static void Change(Database db, IEnumerable<ObjectId> fields, Action<Field> what)
    {
        using var tr = db.TransactionManager.StartTransaction();
        foreach (var id in fields)
            if (!id.IsErased && tr.GetObject(id, OpenMode.ForRead) is Field field) what(field);
        tr.Commit();
    }

    static FieldEvaluationOptions Set(Field field, FieldEvaluationOptions option)
    {
        var before = field.EvaluationOption;
        field.UpgradeOpen();
        field.EvaluationOption = option;
        return before;
    }
}
