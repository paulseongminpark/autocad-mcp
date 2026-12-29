using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public enum Risk { Low, Medium, High, Blocked }

public sealed record PatchOp(string Name, string Engine, Risk Risk, string Takes, string? Made = null, string? EngineOnHandle = null)
{
    readonly (string Given, string Sent)[] args = [.. Takes.Split(' ').Select(Pair)];

    public string Target(JsonObject given) => EngineOnHandle is not null && given["handle"] is not null ? EngineOnHandle : Engine;

    public string[] Accepted => [.. args.Select(a => a.Given)];

    public JsonObject Translate(JsonObject given, Action<string> problem)
    {
        var sent = new JsonObject();
        foreach (var (name, value) in given)
        {
            if (Sent(name) is not { } to) problem($"{name} is not an argument of {Name} (it takes {string.Join(", ", Accepted)})");
            else if (to.Length == 0 || value is null) continue;
            else if (!sent.TryGetPropertyValue(to, out var other)) sent[to] = value.DeepClone();
            else if (!JsonNode.DeepEquals(other, value)) problem($"{name} and another argument both set {to} to different values");
        }
        return sent;
    }

    string? Sent(string name)
    {
        foreach (var (given, sent) in args)
            if (given == name) return sent;
            else if (given.EndsWith('*') && name.StartsWith(given[..^1], StringComparison.Ordinal)) return name;
        return null;
    }

    static (string, string) Pair(string token) => token.IndexOf('=') is >= 0 and var at ? (token[..at], token[(at + 1)..]) : (token, token);
}

public static class PatchOps
{
    const string Hatches = "write.block.relink_hatch_assoc";

    public static readonly PatchOp[] All =
    [
        Draw("create_line", "write.entity.line", "start end layer"),
        Draw("create_circle", "write.entity.circle", "center radius layer"),
        Draw("create_arc", "write.entity.arc", "center radius start_angle end_angle layer"),
        Draw("create_ellipse", "write.entity.ellipse", "center normal major_axis radius_ratio start_angle end_angle layer"),
        Draw("create_point", "write.entity.point", "position layer"),
        Draw("create_ray", "write.entity.ray", "base direction layer"),
        Draw("create_xline", "write.entity.xline", "base direction layer"),
        Draw("create_spline", "write.entity.spline", "points order layer"),
        Draw("create_polyline", "write.entity.polyline", "points closed layer"),
        Draw("create_polyline2d", "write.entity.polyline2d", "points closed layer"),
        Draw("create_polyline2d_deep", "write.entity.polyline2d.deep", "points closed elevation default_start_width default_end_width layer"),
        Draw("create_polyline3d", "write.entity.polyline3d", "points closed layer"),
        Draw("create_mline", "write.entity.mline", "points vertices=points closed scale style justification normal start_caps end_caps layer"),
        Draw("create_text", "write.entity.text", "position text height layer"),
        Draw("create_mtext", "write.entity.mtext", "position text height layer"),
        Draw("create_leader", "write.entity.leader", "vertices points=vertices text height layer"),
        Draw("create_mleader", "write.entity.mleader", "vertices points=vertices text height layer"),
        Draw("create_mpolygon", "write.entity.mpolygon", "points vertices=points layer"),
        Draw("create_region", "write.entity.region", "curves layer", "handles.0"),
        Draw("create_face3d", "write.entity.face", "p0 p1 p2 p3 layer"),
        Draw("create_solid2d", "write.entity.solid2d", "p0 p1 p2 p3 layer"),
        Draw("create_trace", "write.entity.trace", "p0 p1 p2 p3 layer"),
        Draw("create_polygonmesh", "write.entity.polygonmesh", "m_size n_size points m_closed n_closed layer"),
        Draw("create_polyfacemesh", "write.entity.polyfacemesh", "points vertices=points faces layer"),
        Draw("create_dimension", "write.entity.dim.rotated", "xline1 xline2 dim_line dim_text rotation layer"),
        Draw("create_dimension_aligned", "write.entity.dim.aligned", "xline1 xline2 dim_line dim_text layer"),
        Draw("create_dimension_radial", "write.entity.dim.radial", "center chord_point leader_length dim_text layer"),
        Draw("create_dimension_radiallarge", "write.entity.dim.radiallarge", "center chord_point override_center jog_point jog_angle dim_text layer"),
        Draw("create_dimension_diametric", "write.entity.dim.diametric", "chord_point far_chord_point leader_length dim_text layer"),
        Draw("create_dimension_ordinate", "write.entity.dim.ordinate", "defining_point leader_end_point use_x_axis dim_text layer"),
        Draw("create_dimension_arc", "write.entity.dim.arc", "center xline1 xline2 arc_point dim_text layer"),
        Draw("create_dimension_angular3pt", "write.entity.dim.angular3pt", "center xline1 xline2 arc_point dim_text layer"),
        Draw("create_dimension_angular2line", "write.entity.dim.angular2line", "xline1_start xline1_end xline2_start xline2_end arc_point dim_text layer"),
        Draw("create_solid3d_primitive", "write.entity.solid3d.primitive", "primitive x y z radius height top_radius minor_radius layer"),
        Draw("create_solid3d_extrude", "write.entity.solid3d.extrude", "width depth height layer"),
        Draw("create_solid3d_revolve", "write.entity.solid3d.revolve", "width height angle layer"),
        Draw("create_solid3d_sweep", "write.entity.solid3d.sweep", "width height length layer"),
        Draw("create_solid3d_loft", "write.entity.solid3d.loft", "width depth top_width top_depth height layer"),
        Draw("create_surface", "write.entity.surface", "width height layer"),
        Draw("create_nurbsurface", "write.entity.nurbsurface", "width height layer"),
        Draw("create_body", "write.entity.body", "primitive x y z radius height top_radius minor_radius layer"),
        Draw("create_blockref", "write.entity.blockref", "block_name=name position scale rotation attributes layer"),
        Draw("create_attribdef", "write.entity.attribdef", "position tag text prompt height block constant invisible verifiable preset layer"),

        new("create_block", "write.block.simple_create", Risk.Low, "name seed_line origin"),
        new("create_block_simple", "write.block.simple_create", Risk.Low, "name seed_line origin"),
        new("append_block_entity", "write.block.append_entity", Risk.Low, "block_name entity layer", "new_handle"),
        new("copy_from_drawing", "transform.database.copy_from", Risk.Low, "path objects sha256", "clones.0.clone_handle"),
        new("relink_hatch_assoc", Hatches, Risk.Medium, "block_name= hatch_handle loops_source_handles"),

        new("create_layer", "write.layer.create", Risk.Medium, "name layer=name color_index linetype lineweight plottable frozen off locked"),
        new("create_linetype", "write.linetype.create", Risk.Medium, "name description dash_lengths"),
        new("create_textstyle", "write.textstyle.create", Risk.Medium, "name font_file big_font_file height width_factor oblique_angle is_shape_file is_vertical"),
        new("create_dimstyle", "write.dimstyle.create", Risk.Medium, "name dim*"),
        new("create_mlinestyle", "write.mlinestyle.create", Risk.Medium, "name description elements filled fill_color_index fill_true_color show_miters start_angle end_angle start_square_cap start_round_cap start_inner_arcs end_square_cap end_round_cap end_inner_arcs"),
        new("create_ucs", "write.ucs.create", Risk.Medium, "name origin x_axis y_axis"),
        new("create_view", "write.view.create", Risk.Medium, "name center height width target view_direction twist lens_length perspective_enabled front_clip_distance front_clip_enabled back_clip_distance back_clip_enabled"),
        new("create_vport", "write.vport.create", Risk.Medium, "name lower_left upper_right center height width target view_direction twist ucs_follow_mode circle_sides grid_enabled snap_enabled snap_angle ucs_per_viewport"),

        new("set_layer", "modify.entity.common", Risk.Medium, "handle layer=set_layer"),
        new("move_entity", "modify.entity.transform", Risk.Medium, "handle delta=translate translate rotate scale pivot"),
        new("delete_entity", "modify.entity.erase", Risk.High, "handle"),
        new("set_entity_xdata_by_handle", "modify.entity.xdata", Risk.Medium, "handle app_name values"),
        new("set_entity_xdata", "write.xdata.set", Risk.Medium, "handle app value", EngineOnHandle: "write.entity.set_xdata")
    ];

    static readonly Dictionary<string, PatchOp> ByName = All.ToDictionary(o => o.Name);

    public static PatchOp? Find(string name) => ByName.GetValueOrDefault(name);

    public static bool RelinksHatches(this PatchOp op) => op.Engine == Hatches;

    static PatchOp Draw(string name, string engine, string takes, string made = "handle") => new(name, engine, Risk.Low, takes, made);
}
