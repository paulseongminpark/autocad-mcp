using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class DisplayMembership
{
    const string Strict = "strict_layer_entities_v1", Linear = "linear_segments_v1";
    const string Scopes = $"{Strict} refuses a target layer that holds anything but straight lines; {Linear} takes the straight segments and counts what it leaves out";

    [Op("e2.inspect.xclip_membership", "The straight segments of the target layers that model space shows, through inserts, layer states and clips. An entity counts for its own layer only: one on layer 0 of a block does not count for the layer of its insert")]
    static object Inspect(Job job, [Description("Names of the layers to resolve")] string[] targetLayers, [Description(Scopes)] string geometryScope = Strict)
    {
        if (targetLayers.Length == 0) throw new OpError("TARGET_LAYERS_REQUIRED", "target_layers must name at least one layer");
        var layers = job.Open<LayerTable>(job.Db.LayerTableId);
        var targets = targetLayers.Select(name => layers.Has(name) ? layers[name] : throw new OpError("LAYER_NOT_FOUND", $"the drawing has no layer {name}")).ToArray();
        if (targets.Distinct().Count() != targets.Length) throw new OpError("DUPLICATE_TARGET_LAYER", "target_layers names a layer twice");
        if (geometryScope is not (Strict or Linear)) throw new OpError("GEOMETRY_SCOPE_INVALID", $"geometry_scope must be {Strict} or {Linear}");

        var names = targets.ToDictionary(id => id, id => job.Open<LayerTableRecord>(id).Name);
        var walk = new DisplayWalk(job.Resolved(), targets, geometryScope == Linear);
        walk.Run();
        var root = walk.Root.Handle;
        return new
        {
            schema = "autocad_mcp.e2.native_xclip_membership_raw.v1",
            oracle_method = "xclip_polygon_segment_intersection",
            geometry_scope = geometryScope,
            host_mode = job.Host,
            native_membership_resolved = true,
            measurement_granularity = "source_segment_instance",
            camera_extent_applied = false,
            layer_visibility_applied = true,
            entity_visibility_applied = true,
            drawing_path = job.Db.Filename,
            root_def_handle = root,
            target_layers = names.Values,
            unresolved_xrefs = walk.Missing,
            layer_summary = targets.Select(id => (Name: names[id], Tally: walk.Tallies[id])).Select(t => new
            {
                layer = t.Name,
                native_source_entity_templates = t.Tally.Entities,
                expected_source_segments = t.Tally.Expected,
                native_visible_source_segments = t.Tally.Shown.Count,
                clipped_away_source_segments = t.Tally.Expected - t.Tally.Shown.Count,
                excluded_curved_source_segments = t.Tally.Curved,
                excluded_degenerate_source_segments = t.Tally.Points,
                excluded_unsupported_entity_templates = t.Tally.Unsupported.Count
            }),
            records = targets.OrderBy(id => names[id], StringComparer.Ordinal).SelectMany(id => walk.Tallies[id].Shown
                .OrderBy(s => s.Definition, StringComparer.Ordinal).ThenBy(s => s.Entity, StringComparer.Ordinal).ThenBy(s => s.Lineage.Length)
                .ThenBy(s => string.Join(' ', s.Lineage.Select(step => step.InsertEntityHandle)), StringComparer.Ordinal).ThenBy(s => s.Ordinal)
                .Select(s => new
                {
                    root_def_handle = root,
                    source_def_handle = s.Definition,
                    source_entity_handle = s.Entity,
                    source_layer = names[id],
                    lineage_path = s.Lineage,
                    active_xclip_handles = s.Clips.Select(c => c.Insert),
                    subentity_ordinal = s.Ordinal,
                    clip_fragment_ordinal = 0,
                    p0_world = s.World.From,
                    p1_world = s.World.To
                }))
        };
    }
}
