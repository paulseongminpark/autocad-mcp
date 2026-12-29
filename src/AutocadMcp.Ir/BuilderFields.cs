using System.Collections.Frozen;
using System.Text;

namespace AutocadMcp.Ir;

enum Lift
{
    Skip, Handle, Layer, Owner, Space, Box, Xdata, Origin, BlockRecord, Clip,
    Entity, EntityNumber,
    Raw, Known, List, Number, Numbers, NumberList, Vertices, Instance, Effective, BlockName, Transform
}

readonly record struct Kind(string Type, byte[] Dxf, byte[] Name, bool Decoded)
{
    static readonly FrozenDictionary<string, Kind>.AlternateLookup<ReadOnlySpan<char>> known = new Dictionary<string, Kind>
    {
        ["AcDbLine"] = Drawn("LINE", "line"),
        ["AcDbArc"] = Drawn("ARC", "arc"),
        ["AcDbCircle"] = Drawn("CIRCLE", "circle"),
        ["AcDbEllipse"] = Drawn("ELLIPSE", "ellipse"),
        ["AcDbPolyline"] = Drawn("LWPOLYLINE", "lwpolyline"),
        ["AcDb2dPolyline"] = Drawn("POLYLINE", "polyline"),
        ["AcDb3dPolyline"] = Drawn("POLYLINE", "polyline"),
        ["AcDbBlockReference"] = Drawn("INSERT", "block_reference"),
        ["AcDbMInsertBlock"] = Drawn("INSERT", "block_reference"),
        ["AcDbMText"] = Drawn("MTEXT", "mtext"),
        ["AcDbText"] = Drawn("TEXT", "text"),
        ["AcDbAttributeDefinition"] = Drawn("ATTDEF", "attribute"),
        ["AcDbAttribute"] = Drawn("ATTRIB", "attribute"),
        ["AcDbHatch"] = Drawn("HATCH", "hatch"),
        ["AcDbSpline"] = Drawn("SPLINE", "spline"),
        ["AcDbPoint"] = Drawn("POINT", "point"),
        ["AcDbSolid"] = Drawn("SOLID", "solid"),
        ["AcDb3dSolid"] = Drawn("3DSOLID", "solid3d"),
        ["AcDbRegion"] = Drawn("REGION", "region"),
        ["AcDbPlaneSurface"] = Drawn("SURFACE", "surface"),
        ["AcDbNurbSurface"] = Drawn("NURBSURFACE", "nurbsurface"),
        ["AcDbBody"] = Drawn("BODY", "body"),
        ["AcDbViewport"] = Drawn("VIEWPORT", "viewport"),
        ["AcDbRotatedDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDbAlignedDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDbRadialDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDbRadialDimensionLarge"] = Drawn("DIMENSION", "dimension"),
        ["AcDbDiametricDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDbOrdinateDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDbArcDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDb2LineAngularDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDb3PointAngularDimension"] = Drawn("DIMENSION", "dimension"),
        ["AcDbLeader"] = Drawn("LEADER", "leader"),
        ["AcDbMLeader"] = Drawn("MULTILEADER", "leader"),
        ["AcDbMline"] = Drawn("MLINE", "mline"),
        ["AcDbRay"] = Drawn("RAY", "ray"),
        ["AcDbXline"] = Drawn("XLINE", "xline"),
        ["AcDbPolygonMesh"] = Drawn("POLYLINE", "polygon_mesh"),
        ["AcDbPolyFaceMesh"] = Drawn("POLYLINE", "poly_face_mesh"),
        ["AcDbFace"] = Drawn("3DFACE", "face3d"),
        ["AcDbTrace"] = Drawn("TRACE", "trace"),
        ["AcDbRasterImage"] = Drawn("IMAGE", "rasterimage"),
        ["AcDbWipeout"] = Drawn("WIPEOUT", "wipeout"),
        ["AcDbMPolygon"] = Drawn("MPOLYGON", "mpolygon"),
        ["AcDbOle2Frame"] = Drawn("OLE2FRAME", "ole2frame"),
        ["AcDbTable"] = Drawn("ACAD_TABLE", "table")
    }.ToFrozenDictionary().GetAlternateLookup<ReadOnlySpan<char>>();

    static readonly byte[] Undecoded = Quoted("unsupported");

    public bool Is(ReadOnlySpan<byte> name) => Name.AsSpan()[1..^1].SequenceEqual(name);

    public static Kind Of(ReadOnlySpan<byte> type)
    {
        Span<char> name = stackalloc char[type.Length];
        Encoding.UTF8.GetChars(type, name);
        return known.TryGetValue(name[1..^1], out var kind) ? kind : UndecodedOf(type);
    }

    public static Kind UndecodedOf(ReadOnlySpan<byte> type) => new(type.Text(), type.ToArray(), Undecoded, false);

    static Kind Drawn(string dxf, string name) => new(dxf, Quoted(dxf), Quoted(name), true);

    static byte[] Quoted(string text) => Encoding.UTF8.GetBytes($"\"{text}\"");
}

static class Field
{
    static readonly FrozenDictionary<string, Lift>.AlternateLookup<ReadOnlySpan<char>> known = new (Lift Lift, string Names)[]
    {
        (Lift.Skip, "dxf_name kind layout"),
        (Lift.Handle, "handle"),
        (Lift.Layer, "layer"),
        (Lift.Owner, "owner_handle"),
        (Lift.Space, "space"),
        (Lift.Box, "bbox"),
        (Lift.Xdata, "xdata"),
        (Lift.Origin, "origin"),
        (Lift.BlockRecord, "block_record_handle"),
        (Lift.Clip, "xclip"),
        (Lift.Entity, "visible color_index true_color lineweight spline_control_points spline_knots color_method linetype extension_dictionary_handle dim_block_handle dim_block_name"),
        (Lift.EntityNumber, "leader_length"),
        (Lift.Number, "radius start_angle end_angle rotation radius_ratio height measurement degree m_size n_size jog_angle style_scale elevation default_start_width default_end_width const_width"
            + " pattern_angle pattern_scale pattern_type hatch_style gradient_type gradient_angle clip_boundary_type attachment_point width loop_count ole_type ole_version"),
        (Lift.Number, "start end center position alignment_point scale normal major_axis xline1_point xline2_point dim_line_point chord_point far_chord_point defining_point"
            + " leader_end_point arc_point xline1_start xline1_end xline2_start xline2_end override_center jog_point base_point unit_dir p0 p1 p2 p3 u_vector v_vector pattern_origin image_size"),
        (Lift.Numbers, "plane_basis_owner"),
        (Lift.Transform, "definition_to_owner_transform"),
        (Lift.NumberList, "fit_points frame_corners attributes"),
        (Lift.Vertices, "vertices"),
        (Lift.Instance, "instance_semantics"),
        (Lift.Effective, "effective_name"),
        (Lift.BlockName, "block_name"),
        (Lift.Known, "text style rows columns pattern_name gradient_name source_file_name ole_user_type ole_data_unavailable_reason tag prompt horizontal_mode vertical_mode is_default_alignment"
            + " closed use_x_axis has_arrow_head splined m_closed n_closed pattern_double is_solid_fill is_associative is_gradient frame_on constant invisible verifiable preset justification start_caps end_caps redrawable"),
        (Lift.Raw, "vertex_count coordinates_frame legacy_polyline_type transform_convention ole_data_b64 ole_data_sha256 ole_data_bytes"),
        (Lift.List, "edge_visibility assoc_source_handles pattern_definitions loops faces clip_boundary merged_ranges cells")
    }.SelectMany(row => row.Names.Split(' ').Select(name => KeyValuePair.Create(name, row.Lift))).ToFrozenDictionary().GetAlternateLookup<ReadOnlySpan<char>>();

    public static bool Find(ReadOnlySpan<byte> name, out Lift lift)
    {
        Span<char> text = stackalloc char[name.Length];
        Encoding.UTF8.GetChars(name, text);
        return known.TryGetValue(text, out lift);
    }

    static readonly (byte[] Kind, byte[][] Names)[] later = [.. new (string Kind, string Names)[]
    {
        ("text", "rotation normal style"),
        ("mtext", "normal style"),
        ("attribute", "rotation normal alignment_point is_default_alignment horizontal_mode vertical_mode style"),
        ("dimension", "position text style"),
        ("viewport", "center height width"),
        ("mline", "style style_scale justification normal start_caps end_caps redrawable")
    }.Select(row => (Encoding.UTF8.GetBytes(row.Kind), row.Names.Split(' ').Select(Encoding.UTF8.GetBytes).ToArray()))];

    public static bool CountsForIdentity(ReadOnlySpan<byte> name, ReadOnlySpan<byte> kind)
    {
        foreach (var (of, names) in later)
            if (kind[1..^1].SequenceEqual(of))
                foreach (var added in names)
                    if (name.SequenceEqual(added)) return false;
        return name.SequenceEqual("kind"u8) || Find(name, out var lift) && lift is not Lift.Effective;
    }
}
