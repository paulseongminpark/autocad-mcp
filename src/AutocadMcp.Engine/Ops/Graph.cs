using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class Graph
{
    [Op("inspect.database.graph", "The whole drawing in one answer: every entity with its geometry, block definitions, symbol tables, layouts, xrefs, dictionaries, xrecords, and what could not be read")]
    static Action<Utf8JsonWriter> Read(Job job, [Description("false leaves attached drawings unloaded, to read only what is stored in this file")] bool xrefs = true)
    {
        var spool = new Spool();
        Action<Utf8JsonWriter> answer = spool.Replay;
        return new GraphWriter(spool.Writer, xrefs ? job.Resolved() : job.Db, new()).Write() ? answer
            : throw new OpError("POPULATION_INCOMPLETE", "some entities could not be read completely; see coverage.incomplete_entities", answer);
    }
}

sealed class GraphWriter(Utf8JsonWriter w, Database db, EntityExtents extents)
{
    readonly GraphCoverage coverage = new();
    readonly EntityWriter drawn = new(w, extents);
    readonly EntityWriter defined = new(w, extents);
    readonly Dictionary<ObjectId, int> sizes = [];

    public bool Write()
    {
        using (w.Object())
        {
            Blocks();
            Spaces();
            GraphHeader.Write(w, db, extents.Shown(SymbolUtilityServices.GetBlockModelSpaceId(db)));
            new GraphTables(w, coverage).Write(db, drawn.Multilines || defined.Multilines);
            new GraphDictionaries(w, coverage).Write(db, drawn.Extensions);
            coverage["xdata_blocks"] = drawn.XdataBlocks;
            coverage["xdata_items"] = drawn.XdataItems;
            coverage["hatch_loops"] = drawn.HatchLoops;
            coverage["hatch_loop_vertices"] = drawn.HatchVertices;
            coverage.Write(w);
            if (coverage.Whole)
                w.Put("producer_profile", "autocad_mcp.dwg_graph_ir.e212_native_scene_v2").Put("profile_version", "1.0.0").Put("numeric_contract", "binary64_max_digits10;row_major;column_vector;right_handed");
        }
        return coverage.Whole;
    }

    void Spaces()
    {
        var layouts = Layouts();
        int model, paper;
        using (w.List("entities"))
        {
            model = Space(SymbolUtilityServices.GetBlockModelSpaceId(db), "model", "Model");
            paper = layouts.Where(l => l.Name != "Model").Sum(l => Space(l.Block, "paper", l.Name));
        }
        w.Put("modelspace_entities", model).Put("paperspace_entities", paper);
        using (w.List("layouts"))
            foreach (var (handle, name, tab, block) in layouts)
                using (w.Object()) w.Put("handle", handle).Put("name", name).Put("tab_order", tab).Put("block_table_record_handle", block);
        coverage["layouts"] = layouts.Count;
    }

    List<(Handle Handle, string Name, int Tab, ObjectId Block)> Layouts()
    {
        var found = new List<(Handle, string, int, ObjectId)>();
        using var dictionary = Need<DBDictionary>(db.LayoutDictionaryId);
        if (dictionary is null) return found;
        foreach (var entry in dictionary)
        {
            using var layout = Need<Layout>(entry.Value);
            if (layout is not null) found.Add((layout.Handle, layout.LayoutName, layout.TabOrder, layout.BlockTableRecordId));
        }
        return found;
    }

    int Space(ObjectId id, string space, string layout)
    {
        using var block = Need<BlockTableRecord>(id);
        return block is null ? 0 : Members(block, drawn, space, layout);
    }

    int Members(BlockTableRecord block, EntityWriter writer, string space, string? layout = null)
    {
        var count = 0;
        var reach = Reach.Nothing;
        foreach (var id in block)
        {
            count++;
            if (!writer.Write(id, space, layout)) coverage.Missing(id.Handle, writer == defined);
            reach += writer.Reach;
            if (w.BytesPending > 1 << 20) w.Flush();
        }
        extents.Know(block.ObjectId, reach);
        return count;
    }

    void Blocks()
    {
        using var table = Need<BlockTable>(db.BlockTableId);
        ObjectId[] all = table is null ? [] : [.. table];
        coverage["block_table_records"] = all.Length;
        using (w.List("block_definitions")) Each(all, Definition);
        using (w.List("block_table_records")) Each(all, Record);
        using (w.List("xrefs")) Each(all, Reference);
    }

    void Each(ObjectId[] blocks, Action<BlockTableRecord> write)
    {
        foreach (var id in blocks)
            using (var block = Need<BlockTableRecord>(id))
                if (block is not null) write(block);
    }

    void Definition(BlockTableRecord b)
    {
        if (b.IsLayout || b.IsFromExternalReference) return;
        coverage["block_definitions"]++;
        using var _ = w.Object();
        w.Put("handle", b.Handle).Put("name", b.Name).Put("origin", b.Origin);
        if (b.IsAnonymous) w.Put("anonymous", true);
        using (w.List("def_entities")) sizes[b.ObjectId] = Members(b, defined, "block");
        w.Put("entity_count", sizes[b.ObjectId]);
    }

    void Record(BlockTableRecord b)
    {
        using var _ = w.Object();
        w.Put("handle", b.Handle).Put("name", b.Name).Put("is_layout", b.IsLayout).Put("is_anonymous", b.IsAnonymous).Put("is_xref", b.IsFromExternalReference)
            .Put("origin", b.Origin).Put("entity_count", sizes.TryGetValue(b.ObjectId, out var size) ? size : b.Cast<ObjectId>().Count());
        using var source = b.IsFromExternalReference && b.GetXrefDatabase(false) is { } other ? SymbolUtilityServices.GetBlockModelSpaceId(other).Read<BlockTableRecord>() : null;
        using var extension = (source ?? b).ExtensionDictionary.Read<DBDictionary>();
        using var order = extension.Child<DrawOrderTable>("ACAD_SORTENTS");
        if (order is null) return;
        using (w.List("sortents"))
            foreach (ObjectId id in order.GetFullDrawOrder(0))
                if (SortAs(order.UnmanagedObject, id.OldIdPtr, out var place) != 0)
                    using (w.List()) { w.Add(id.Handle); w.Add(new Handle(place)); }
    }

    void Reference(BlockTableRecord b)
    {
        if (!b.IsFromExternalReference) return;
        coverage["xrefs"]++;
        using (w.Object())
            w.Put("handle", b.Handle).Put("name", b.Name).Put("path", b.PathName).Put("is_overlay", b.IsFromOverlayReference).Put("status", b.XrefStatus switch
            {
                XrefStatus.Unloaded => "unloaded",
                XrefStatus.Unreferenced => "unreferenced",
                XrefStatus.FileNotFound => "not_found",
                XrefStatus.Unresolved => "unresolved",
                _ => "resolved"
            });
    }

    T? Need<T>(ObjectId id) where T : DBObject
    {
        var found = id.Read<T>();
        if (found is null) coverage.Missing();
        return found;
    }

    [DllImport(Libraries.Acdb, EntryPoint = "?sortAs@AcDbSortentsTable@@QEBA_NVAcDbObjectId@@AEAVAcDbHandle@@@Z")] static extern byte SortAs(nint table, nint entity, out long place);
}
