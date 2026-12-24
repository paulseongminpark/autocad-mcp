using System.Text.Json;
using SQLitePCL;

namespace AutocadMcp.Ir;

public sealed partial class Store
{
    static (int Entities, int Vertices, int Boxes) Entities(sqlite3 db, JsonElement entities, SortedJson json)
    {
        using var row = new Insert(db, "entities", "handle,class,dxf_name,layer,owner_handle,space,geometry_kind,bbox_min_x,bbox_min_y,bbox_max_x,bbox_max_y,geometry_json");
        using var vertex = new Insert(db, "geometry_vertices", "entity_handle,idx,x,y,z");
        using var box = new Insert(db, "bbox_index", "id,minx,maxx,miny,maxy");
        using var boxOwner = new Insert(db, "bbox_index_map", "id,handle");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in Records(entities))
        {
            var handle = At(entity, "handle");
            if (Key(handle) is not { } key || !seen.Add(key)) continue;
            var geometry = At(entity, "geometry");
            if (!Truthy(geometry)) geometry = default;
            var bounds = Bounds(At(entity, "bbox"));
            row.Value(handle);
            foreach (var name in (string[])["class", "dxf_name", "layer", "owner_handle", "space"]) row.Value(At(entity, name));
            row.Value(At(geometry, "kind"))
                .Real(bounds?.MinX).Real(bounds?.MinY).Real(bounds?.MaxX).Real(bounds?.MaxY)
                .Utf8(geometry.ValueKind is JsonValueKind.Undefined ? "{}"u8 : json.Of(geometry))
                .Done();

            var vertices = At(geometry, "vertices");
            if (vertices.ValueKind is JsonValueKind.Array)
            {
                var index = 0;
                foreach (var item in vertices.EnumerateArray())
                {
                    var point = item.ValueKind is JsonValueKind.Object ? At(item, "point") : item;
                    if (point.ValueKind is JsonValueKind.Array && point.GetArrayLength() >= 2)
                        vertex.Value(handle).Whole(index).Real(Axis(point, 0) ?? 0).Real(Axis(point, 1) ?? 0).Real(Axis(point, 2) ?? 0).Done();
                    index++;
                }
            }

            if (bounds is { } b)
            {
                var id = box.Count + 1;
                box.Whole(id).Real(b.MinX).Real(b.MaxX).Real(b.MinY).Real(b.MaxY).Done();
                boxOwner.Whole(id).Value(handle).Done();
            }
        }
        return (row.Count, vertex.Count, box.Count);
    }

    static (double MinX, double MinY, double MaxX, double MaxY)? Bounds(JsonElement box)
    {
        if (box.ValueKind is not JsonValueKind.Array) return null;
        var length = box.GetArrayLength();
        int[] picked = length >= 6 ? [0, 1, 3, 4] : length == 4 ? [0, 1, 2, 3] : [];
        return picked.Length == 4 && Axis(box, picked[0]) is { } a && Axis(box, picked[1]) is { } b && Axis(box, picked[2]) is { } c && Axis(box, picked[3]) is { } d
            ? (a, b, c, d)
            : null;
    }

    internal static double? Axis(JsonElement point, int index)
    {
        if (point.ValueKind is not JsonValueKind.Array || index >= point.GetArrayLength()) return null;
        var value = point[index];
        return value.ValueKind switch { JsonValueKind.Number => value.GetDouble(), JsonValueKind.True => 1, JsonValueKind.False => 0, _ => null };
    }

    static int BlockReferences(sqlite3 db, JsonElement ir, SortedJson json)
    {
        using var insert = new Insert(db, "block_references", "handle,block_name,block_record_handle,space,layer,ins_x,ins_y,ins_z,scale_x,scale_y,scale_z,rotation,is_dynamic,attributes_json,extra_json");
        var listed = At(ir, "block_references");
        if (listed.ValueKind is JsonValueKind.Array && listed.GetArrayLength() > 0)
        {
            var mapped = new HashSet<string>(["handle", "block_name", "block_record_handle", "space", "layer", "insertion_point", "scale", "rotation", "is_dynamic", "attributes"], StringComparer.Ordinal);
            foreach (var record in Records(listed))
            {
                foreach (var key in (string[])["handle", "block_name", "block_record_handle", "space", "layer"]) insert.Value(At(record, key));
                insert.Point(At(record, "insertion_point")).Point(At(record, "scale")).Value(At(record, "rotation"))
                    .Flag(At(record, "is_dynamic")).Sorted(At(record, "attributes"), json).Rest(record, mapped, json).Done();
            }
            return insert.Count;
        }
        foreach (var entity in Records(At(ir, "entities")))
        {
            if (At(entity, "dxf_name") is not { ValueKind: JsonValueKind.String } name || !name.ValueEquals("INSERT"u8)) continue;
            var geometry = At(entity, "geometry");
            insert.Value(At(entity, "handle")).Value(At(geometry, "block_name")).Null().Value(At(entity, "space")).Value(At(entity, "layer"))
                .Point(At(geometry, "position")).Point(At(geometry, "scale")).Value(At(geometry, "rotation"))
                .Whole(0).Null().Null().Done();
        }
        return insert.Count;
    }
}
