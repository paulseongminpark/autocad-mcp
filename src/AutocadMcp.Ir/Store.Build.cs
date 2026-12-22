using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SQLitePCL;

namespace AutocadMcp.Ir;

public sealed partial class Store
{
    const string Tables = """
        CREATE TABLE drawings (id INTEGER PRIMARY KEY, source TEXT, dwg_name TEXT, format TEXT, extractor TEXT, engine_tier TEXT, entity_count INTEGER, coverage_level TEXT, sha256 TEXT);
        CREATE TABLE entities (handle TEXT PRIMARY KEY, class TEXT, dxf_name TEXT, layer TEXT, owner_handle TEXT, space TEXT, geometry_kind TEXT, bbox_min_x REAL, bbox_min_y REAL, bbox_max_x REAL, bbox_max_y REAL, geometry_json TEXT);
        CREATE TABLE layers (name TEXT PRIMARY KEY, handle TEXT, color_index INTEGER, linetype TEXT, frozen INTEGER, locked INTEGER, off INTEGER);
        CREATE TABLE blocks (name TEXT PRIMARY KEY, handle TEXT, is_layout INTEGER, is_anonymous INTEGER, is_xref INTEGER, entity_count INTEGER);
        CREATE TABLE geometry_vertices (entity_handle TEXT, idx INTEGER, x REAL, y REAL, z REAL);
        CREATE TABLE diagnostics (key TEXT PRIMARY KEY, value TEXT);
        CREATE TABLE linetypes (name TEXT, handle TEXT, description TEXT, pattern_length REAL, extra_json TEXT);
        CREATE TABLE text_styles (name TEXT, handle TEXT, font_file TEXT, big_font_file TEXT, height REAL, width_factor REAL, extra_json TEXT);
        CREATE TABLE dim_styles (name TEXT, handle TEXT, extra_json TEXT);
        CREATE TABLE layouts (handle TEXT, name TEXT, tab_order INTEGER, block_table_record_handle TEXT, plot_settings_ref TEXT, extra_json TEXT);
        CREATE TABLE xrefs (handle TEXT, name TEXT, path TEXT, resolved_path TEXT, status TEXT, is_overlay INTEGER, nesting_depth INTEGER, extra_json TEXT);
        CREATE TABLE dictionaries (id INTEGER PRIMARY KEY, handle TEXT, name TEXT, owner_handle TEXT, is_hard_owner INTEGER, entry_count INTEGER, extra_json TEXT);
        CREATE TABLE dictionary_entries (dictionary_id INTEGER, dictionary_name TEXT, key TEXT, value_handle TEXT);
        CREATE TABLE xrecords (handle TEXT, owner_handle TEXT, dictionary TEXT, key TEXT, resbuf_json TEXT, extra_json TEXT);
        CREATE TABLE block_references (handle TEXT, block_name TEXT, block_record_handle TEXT, space TEXT, layer TEXT, ins_x REAL, ins_y REAL, ins_z REAL, scale_x REAL, scale_y REAL, scale_z REAL, rotation REAL, is_dynamic INTEGER, attributes_json TEXT, extra_json TEXT);
        CREATE TABLE block_definitions (name TEXT, handle TEXT, entity_count INTEGER, origin_x REAL, origin_y REAL, origin_z REAL, extra_json TEXT);
        CREATE TABLE block_table_records (name TEXT, handle TEXT, is_layout INTEGER, is_anonymous INTEGER, is_xref INTEGER, entity_count INTEGER, source_table TEXT, extra_json TEXT);
        CREATE VIRTUAL TABLE bbox_index USING rtree(id, minx, maxx, miny, maxy);
        CREATE TABLE bbox_index_map (id INTEGER PRIMARY KEY, handle TEXT);
        CREATE TABLE ir_source (stamp TEXT, report TEXT);
        """;

    const string Indexes = """
        CREATE INDEX idx_entities_dxf_name ON entities(dxf_name);
        CREATE INDEX idx_entities_layer ON entities(layer);
        CREATE INDEX idx_entities_owner ON entities(owner_handle);
        CREATE INDEX idx_vertices_handle ON geometry_vertices(entity_handle);
        CREATE INDEX idx_dict_entries_dict ON dictionary_entries(dictionary_id);
        CREATE INDEX idx_dict_entries_value ON dictionary_entries(value_handle);
        CREATE INDEX idx_xrecords_owner ON xrecords(owner_handle);
        CREATE INDEX idx_block_refs_name ON block_references(block_name);
        CREATE INDEX idx_block_refs_handle ON block_references(handle);
        CREATE INDEX idx_block_refs_btr ON block_references(block_record_handle);
        CREATE INDEX idx_block_defs_handle ON block_definitions(handle);
        CREATE INDEX idx_btr_handle ON block_table_records(handle);
        """;

    static void Build(sqlite3 db, JsonElement ir, string stamp)
    {
        Sql.Run(db, "PRAGMA journal_mode=OFF");
        Sql.Run(db, "BEGIN");
        Sql.Run(db, Tables);
        var symbols = At(ir, "symbol_tables");
        var json = new SortedJson();
        var diagnostics = At(ir, "diagnostics");
        var expectedEntities = Integer(At(diagnostics, "entity_count"));
        var layers = At(symbols, "layers");
        var expectedLayers = layers.ValueKind is JsonValueKind.Array ? layers.GetArrayLength() : 0;

        var drawings = Drawing(db, ir, expectedEntities);
        var layerRows = Layers(db, layers);
        var blockRows = Blocks(db, At(symbols, "block_table_records"));
        var (entities, vertices, boxes) = Entities(db, At(ir, "entities"), json);
        var counts = new JsonObject
        {
            ["drawings"] = drawings,
            ["entities"] = entities,
            ["layers"] = layerRows,
            ["blocks"] = blockRows,
            ["geometry_vertices"] = vertices,
            ["bbox_index"] = boxes,
            ["diagnostics"] = Diagnostics(db, diagnostics, json),
            ["linetypes"] = Kept(db, "linetypes", At(symbols, "linetypes"), json, "name", "handle", "description", "pattern_length"),
            ["text_styles"] = Kept(db, "text_styles", At(symbols, "text_styles"), json, "name", "handle", "font_file", "big_font_file", "height", "width_factor"),
            ["dim_styles"] = Kept(db, "dim_styles", At(symbols, "dim_styles"), json, "name", "handle"),
            ["layouts"] = Kept(db, "layouts", At(ir, "layouts"), json, "handle", "name", "tab_order", "block_table_record_handle", "plot_settings_ref"),
            ["xrefs"] = Kept(db, "xrefs", At(ir, "xrefs"), json, "handle", "name", "path", "resolved_path", "status", "is_overlay?", "nesting_depth")
        };
        var (dictionaries, entries) = Dictionaries(db, At(ir, "dictionaries"), json);
        counts["dictionaries"] = dictionaries;
        counts["dictionary_entries"] = entries;
        counts["xrecords"] = Xrecords(db, At(ir, "xrecords"), json);
        counts["block_references"] = BlockReferences(db, ir, json);
        counts["block_definitions"] = BlockDefinitions(db, At(ir, "block_definitions"), json);
        counts["block_table_records"] = BlockTableRecords(db, ir, json);
        Sql.Run(db, Indexes);

        var report = new JsonObject
        {
            ["schema_ok"] = At(ir, "schema") is { ValueKind: JsonValueKind.String } schema && Names.Is(schema.GetString(), "dwg_graph_ir.v1"),
            ["row_counts"] = counts,
            ["capability"] = new JsonObject { ["rtree_available"] = true },
            ["validation"] = new JsonObject
            {
                ["entity_count_match"] = entities == expectedEntities,
                ["expected_entity_count"] = expectedEntities,
                ["actual_entity_rows"] = entities,
                ["layer_count_match"] = layerRows == expectedLayers,
                ["expected_layer_count"] = expectedLayers,
                ["actual_layer_rows"] = layerRows,
                ["ok"] = entities == expectedEntities && layerRows == expectedLayers
            }
        };
        using (var source = new Insert(db, "ir_source", "stamp,report"))
            source.Text(stamp).Text(report.ToJsonString(Json.Tight)).Done();
        Sql.Run(db, "COMMIT");
    }

    static int Drawing(sqlite3 db, JsonElement ir, long entityCount)
    {
        var source = At(ir, "source");
        using var insert = new Insert(db, "drawings", "id,source,dwg_name,format,extractor,engine_tier,entity_count,coverage_level,sha256");
        insert.Whole(1);
        var named = Array.Find([At(source, "dwg_path"), At(source, "original_path"), At(source, "dwg_name")], Truthy);
        if (Truthy(named)) insert.Value(named); else insert.Text("");
        foreach (var key in (string[])["dwg_name", "format", "extractor", "engine_tier"]) insert.Value(At(source, key));
        insert.Whole(entityCount).Value(At(ir, "coverage_level")).Value(At(source, "sha256")).Done();
        return insert.Count;
    }

    static int Layers(sqlite3 db, JsonElement layers)
    {
        using var insert = new Insert(db, "layers", "name,handle,color_index,linetype,frozen,locked,off");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in Records(layers))
        {
            if (Key(At(layer, "name")) is not { } name || !seen.Add(name)) continue;
            foreach (var key in (string[])["name", "handle", "color_index", "linetype"]) insert.Value(At(layer, key));
            foreach (var key in (string[])["frozen", "locked", "off"]) insert.Flag(At(layer, key));
            insert.Done();
        }
        return insert.Count;
    }

    static int Blocks(sqlite3 db, JsonElement records)
    {
        using var insert = new Insert(db, "blocks", "name,handle,is_layout,is_anonymous,is_xref,entity_count");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in Records(records))
        {
            if (Key(At(block, "name")) is not { } name || !seen.Add(name)) continue;
            insert.Value(At(block, "name")).Value(At(block, "handle"));
            foreach (var key in (string[])["is_layout", "is_anonymous", "is_xref"]) insert.Flag(At(block, key));
            insert.Value(At(block, "entity_count")).Done();
        }
        return insert.Count;
    }

    static int Diagnostics(sqlite3 db, JsonElement diagnostics, SortedJson json)
    {
        using var insert = new Insert(db, "diagnostics", "key,value");
        if (diagnostics.ValueKind is not JsonValueKind.Object) return 0;
        foreach (var member in diagnostics.EnumerateObject())
        {
            insert.Text(member.Name);
            if (member.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null) insert.Value(member.Value);
            else insert.Utf8(json.Of(member.Value));
            insert.Done();
        }
        return insert.Count;
    }

    static int Kept(sqlite3 db, string table, JsonElement records, SortedJson json, params string[] fields)
    {
        var columns = fields.Select(f => f.TrimEnd('?')).ToArray();
        var mapped = columns.ToHashSet(StringComparer.Ordinal);
        using var insert = new Insert(db, table, string.Join(',', columns) + ",extra_json");
        foreach (var record in Records(records))
        {
            for (var i = 0; i < fields.Length; i++)
                if (fields[i].EndsWith('?')) insert.Flag(At(record, columns[i]));
                else insert.Value(At(record, columns[i]));
            insert.Rest(record, mapped, json).Done();
        }
        return insert.Count;
    }

    static (int, int) Dictionaries(sqlite3 db, JsonElement records, SortedJson json)
    {
        using var dictionary = new Insert(db, "dictionaries", "id,handle,name,owner_handle,is_hard_owner,entry_count,extra_json");
        using var entry = new Insert(db, "dictionary_entries", "dictionary_id,dictionary_name,key,value_handle");
        var mapped = new HashSet<string>(["handle", "name", "owner_handle", "is_hard_owner", "entries"], StringComparer.Ordinal);
        var id = 0;
        foreach (var record in records.ValueKind is JsonValueKind.Array ? records.EnumerateArray() : default)
        {
            id++;
            if (record.ValueKind is not JsonValueKind.Object) continue;
            var entries = At(record, "entries");
            dictionary.Whole(id).Value(At(record, "handle")).Value(At(record, "name")).Value(At(record, "owner_handle"))
                .Flag(At(record, "is_hard_owner")).Whole(entries.ValueKind is JsonValueKind.Array ? entries.GetArrayLength() : 0)
                .Rest(record, mapped, json).Done();
            foreach (var item in Records(entries))
                entry.Whole(id).Value(At(record, "name")).Value(At(item, "key")).Value(At(item, "value_handle")).Done();
        }
        return (dictionary.Count, entry.Count);
    }

    static int Xrecords(sqlite3 db, JsonElement records, SortedJson json)
    {
        using var insert = new Insert(db, "xrecords", "handle,owner_handle,dictionary,key,resbuf_json,extra_json");
        var mapped = new HashSet<string>(["handle", "owner_handle", "dictionary", "key", "resbuf"], StringComparer.Ordinal);
        foreach (var record in Records(records))
        {
            foreach (var key in (string[])["handle", "owner_handle", "dictionary", "key"]) insert.Value(At(record, key));
            insert.Sorted(At(record, "resbuf"), json).Rest(record, mapped, json).Done();
        }
        return insert.Count;
    }

    static int BlockDefinitions(sqlite3 db, JsonElement records, SortedJson json)
    {
        using var insert = new Insert(db, "block_definitions", "name,handle,entity_count,origin_x,origin_y,origin_z,extra_json");
        var mapped = new HashSet<string>(["name", "handle", "entity_count", "origin"], StringComparer.Ordinal);
        foreach (var record in Records(records))
            insert.Value(At(record, "name")).Value(At(record, "handle")).Value(At(record, "entity_count"))
                .Point(At(record, "origin")).Rest(record, mapped, json).Done();
        return insert.Count;
    }

    static int BlockTableRecords(sqlite3 db, JsonElement ir, SortedJson json)
    {
        var records = At(At(ir, "symbol_tables"), "block_table_records");
        var from = "symbol_tables.block_table_records";
        if (records.ValueKind is not JsonValueKind.Array || records.GetArrayLength() == 0)
            (records, from) = (At(ir, "block_definitions"), "block_definitions");
        using var insert = new Insert(db, "block_table_records", "name,handle,is_layout,is_anonymous,is_xref,entity_count,source_table,extra_json");
        var mapped = new HashSet<string>(["name", "handle", "is_layout", "is_anonymous", "is_xref", "entity_count"], StringComparer.Ordinal);
        foreach (var record in Records(records))
        {
            insert.Value(At(record, "name")).Value(At(record, "handle"));
            foreach (var key in (string[])["is_layout", "is_anonymous", "is_xref"]) insert.Flag(At(record, key));
            insert.Value(At(record, "entity_count")).Text(from).Rest(record, mapped, json).Done();
        }
        return insert.Count;
    }

    static JsonElement At(JsonElement owner, string name) =>
        owner.ValueKind is JsonValueKind.Object && owner.TryGetProperty(name, out var value) ? value : default;

    static IEnumerable<JsonElement> Records(JsonElement list) =>
        list.ValueKind is JsonValueKind.Array ? list.EnumerateArray().Where(e => e.ValueKind is JsonValueKind.Object) : [];

    static string? Key(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText()
    };

    internal static bool Truthy(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.String => value.GetString()!.Length > 0,
        JsonValueKind.Number => value.GetDouble() != 0,
        JsonValueKind.Array => value.GetArrayLength() > 0,
        JsonValueKind.Object => value.EnumerateObject().Any(),
        _ => false
    };

    static long Integer(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => checked((long)value.GetDouble()),
        JsonValueKind.String when value.GetString()!.Length > 0 => long.Parse(value.GetString()!, CultureInfo.InvariantCulture),
        JsonValueKind.True => 1,
        _ => 0
    };
}
