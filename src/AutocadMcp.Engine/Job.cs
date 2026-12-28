using System.Globalization;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

public sealed class Job(Database db, Transaction tr, string host)
{
    static readonly RXClass Inserted = RXObject.GetClass(typeof(BlockReference));

    public Database Db => db;
    public Transaction Tr => tr;
    public string Host => host;
    internal Followers? Followers { get; init; }
    internal bool CanBeTakenBack => Followers is null;
    internal bool Alone { get; init; }
    internal bool OnlyReads { get; init; }
    internal Promises Promises { get; init; } = new();

    internal Scratch Empty(bool furnished = true) => new(Drawing.Empty(furnished), Followers);

    internal Scratch CopyOf(Database source, ObjectIdCollection? only = null) => new(Drawing.Copy(source, only), Followers);

    internal Scratch Beside(string path) => new(Drawing.Open(path), Followers);

    public T Open<T>(ObjectId id, bool write = false) where T : DBObject =>
        tr.GetObject(id, write ? OpenMode.ForWrite : OpenMode.ForRead, false, true) as T
        ?? throw new OpError("WRONG_OBJECT_TYPE", $"{id.Handle} is {id.ObjectClass.Name}, not {typeof(T).Name}");

    public T Open<T>(string handle, bool write = false, string missing = "ENTITY_NOT_FOUND") where T : DBObject =>
        TryId(handle, out var id) && tr.GetObject(write ? Editable(id) : id, write ? OpenMode.ForWrite : OpenMode.ForRead, false, true) is T found ? found
        : throw new OpError(missing, $"no {typeof(T).Name} for handle {handle}");

    public bool TryId(string handle, out ObjectId id)
    {
        id = ObjectId.Null;
        return long.TryParse(handle, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            && db.TryGetObjectId(new Handle(value), out id) && !id.IsNull && !id.IsErased;
    }

    public ObjectId Editable(ObjectId id) =>
        Open<DBObject>(id) is Entity e && Open<LayerTableRecord>(e.LayerId).IsLocked ? throw new OpError(nameof(ErrorStatus.OnLockedLayer), $"{id.Handle} is on the locked layer '{e.Layer}'; unlock that layer first") : id;

    public ObjectId Id(string handle, string missing = "ENTITY_NOT_FOUND") => TryId(handle, out var id) ? id : throw new OpError(missing, $"no object for handle {handle}");

    public BlockTableRecord ModelSpace(bool write = false) => Open<BlockTableRecord>(SymbolUtilityServices.GetBlockModelSpaceId(db), write);

    public int ModelSpaceCount => ModelSpace().Cast<ObjectId>().Count();

    public ObjectId Layer(string name) => Layer(name, out _);

    public ObjectId Layer(string name, out bool created)
    {
        var layers = Open<LayerTable>(db.LayerTableId);
        created = !layers.Has(name);
        if (!created) return layers[name];
        var made = new LayerTableRecord { Name = name, Color = Color.FromColorIndex(ColorMethod.ByAci, 7) };
        layers.UpgradeOpen();
        var id = layers.Add(made);
        tr.AddNewlyCreatedDBObject(made, true);
        return id;
    }

    public ObjectId Append(Entity entity, string layer = "", BlockTableRecord? space = null) => entity.Filled(_ =>
    {
        if (entity is BlockReference { BlockTableRecord: { IsNull: false } block } && Holds(block, space?.ObjectId ?? default, []))
            throw new Autodesk.AutoCAD.Runtime.Exception(ErrorStatus.SelfReference, "a layout cannot be inserted, nor a block into itself");
        entity.SetDatabaseDefaults(db);
        if (layer.Length > 0) entity.LayerId = Layer(layer);
        (space ?? ModelSpace(true)).AppendEntity(entity);
        tr.AddNewlyCreatedDBObject(entity, true);
    }).ObjectId;

    bool Holds(ObjectId id, ObjectId space, HashSet<ObjectId> seen)
    {
        if (id.IsNull || !seen.Add(id)) return false;
        var block = Open<BlockTableRecord>(id);
        return block.IsLayout || id == space || !space.IsNull && block.Cast<ObjectId>().Where(e => e.ObjectClass.IsDerivedFrom(Inserted)).Any(e => Holds(Open<BlockReference>(e).BlockTableRecord, space, seen));
    }

    public object Create(Entity entity, string layer = "", object? more = null)
    {
        try
        {
            var id = Append(entity, layer);
            return Report(true, 0, id.Handle.ToString());
        }
        catch (Autodesk.AutoCAD.Runtime.Exception e)
        {
            throw new OpError(e.ErrorStatus.ToString(), e.Message, Report(false, (int)e.ErrorStatus, ""));
        }

        Dictionary<string, object?> Report(bool created, int status, string handle)
        {
            var report = new Dictionary<string, object?> { ["created"] = created, ["errorstatus"] = status, ["handle"] = handle, ["layer"] = layer, ["modelspace_entities_after"] = ModelSpaceCount };
            return more is null ? report : report.With(more);
        }
    }
}
