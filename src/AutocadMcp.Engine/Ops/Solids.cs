using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Solids
{
    const string Corners = "Box and wedge only; default 1", Round = "Not for box and wedge; default 0.5", Tall = "Pyramid and frustum only; default 1", Top = "Pyramid and frustum only; default 0", Tube = "Torus only; default 0.2";

    [DllImport("AcGeomentObj.dbx", EntryPoint = "?ASMBodyCopy@AcDb3dSolid@@UEBAPEAX_N@Z")]
    static extern nint CopyModel(nint solid, [MarshalAs(UnmanagedType.I1)] bool deep);

    [DllImport("AcGeomentObj.dbx", EntryPoint = "?setASMBody@AcDbBody@@UEAA?AW4ErrorStatus@Acad@@PEBX@Z")]
    static extern Autodesk.AutoCAD.Runtime.ErrorStatus SetModel(nint body, nint model);

    [Op("write.entity.solid3d.primitive", "Create a box, wedge, sphere, torus, pyramid (4 sides) or frustum centered on the origin", Writes = true)]
    static object Primitive(Job job, string primitive = "box", [Also("x_len"), Description(Corners)] double? x = null, [Also("y_len"), Description(Corners)] double? y = null, [Also("z_len"), Description(Corners)] double? z = null,
        [Description(Round)] double? radius = null, [Description(Tall)] double? height = null, [Description(Top)] double? topRadius = null, [Description(Tube)] double? minorRadius = null, string layer = "") =>
        job.Create(Shape(primitive, x, y, z, radius, height, topRadius, minorRadius), layer, new { kind = "AcDb3dSolid" });

    [Op("write.entity.body", "Create a BODY with the shape of a write.entity.solid3d.primitive", Writes = true)]
    static object Body(Job job, string primitive = "box", [Also("x_len"), Description(Corners)] double? x = null, [Also("y_len"), Description(Corners)] double? y = null, [Also("z_len"), Description(Corners)] double? z = null,
        [Description(Round)] double? radius = null, [Description(Tall)] double? height = null, [Description(Top)] double? topRadius = null, [Description(Tube)] double? minorRadius = null, string layer = "")
    {
        using var solid = Shape(primitive, x, y, z, radius, height, topRadius, minorRadius);
        var body = new Body().Filled(made => Try("MODELER_CREATE_FAILED", () => Autodesk.AutoCAD.Runtime.Interop.Check((int)SetModel(made.UnmanagedObject, CopyModel(solid.UnmanagedObject, true)))));
        return job.Create(body, layer, new { kind = "AcDbBody" });
    }

    static Solid3d Shape(string primitive, double? x, double? y, double? z, double? radius, double? height, double? topRadius, double? minorRadius)
    {
        var sizes = new Dictionary<string, double?> { ["x"] = x, ["y"] = y, ["z"] = z, ["radius"] = radius, ["height"] = height, ["top_radius"] = topRadius, ["minor_radius"] = minorRadius };
        return new Solid3d().Filled(solid =>
        {
            Try("MODELER_CREATE_FAILED", () =>
            {
                switch (primitive)
                {
                    case "box": solid.CreateBox(Size("x", 1), Size("y", 1), Size("z", 1)); break;
                    case "wedge": solid.CreateWedge(Size("x", 1), Size("y", 1), Size("z", 1)); break;
                    case "sphere": solid.CreateSphere(Size("radius", 0.5)); break;
                    case "torus": solid.CreateTorus(Size("radius", 0.5), Size("minor_radius", 0.2)); break;
                    case "pyramid": solid.CreatePyramid(Size("height", 1), 4, Size("radius", 0.5), Size("top_radius", 0)); break;
                    case "frustum":
                        var bottom = Size("radius", 0.5);
                        solid.CreateFrustum(Size("height", 1), bottom, bottom, Size("top_radius", 0));
                        break;
                    default: throw new OpError("INVALID_ARGUMENT", "primitive must be box, wedge, sphere, torus, pyramid or frustum");
                }
            });
            if (sizes.FirstOrDefault(s => s.Value is not null).Key is { } extra) throw new OpError("INVALID_ARGUMENT", $"a {primitive} has no {extra}");
        });

        double Size(string name, double standard) => sizes.Remove(name, out var given) && given is { } size ? size : standard;
    }

    [Op("write.entity.solid3d.extrude", "Extrude a width x depth rectangle at the origin along z", Writes = true)]
    static object Extrude(Job job, double width = 1, double depth = 1, double height = 1, string layer = "")
    {
        using var profile = Rectangle(width, depth, nameof(depth));
        using var options = new SweepOptions();
        return Solid(job, layer, "EXTRUDE_FAILED", s => s.CreateExtrudedSolid(profile, new Vector3d(0, 0, height), options));
    }

    [Op("write.entity.solid3d.revolve", "Revolve a width x height rectangle at the origin around the y axis", Writes = true)]
    static object Revolve(Job job, double width = 0.5, double height = 1, [Description("Radians")] double angle = Math.Tau, string layer = "")
    {
        using var profile = Rectangle(width, height);
        using var options = new RevolveOptions();
        return Solid(job, layer, "REVOLVE_FAILED", s => s.CreateRevolvedSolid(profile, Point3d.Origin, Vector3d.YAxis, angle, 0, options));
    }

    [Op("write.entity.solid3d.sweep", "Sweep a width x height rectangle along a z line of the given length", Writes = true)]
    static object Sweep(Job job, double width = 0.2, double height = 0.2, double length = 2, string layer = "")
    {
        using var profile = Rectangle(width, height);
        using var path = new Line(Point3d.Origin, new Point3d(0, 0, length));
        using var options = new SweepOptions();
        return Solid(job, layer, "SWEEP_FAILED", s => s.CreateSweptSolid(profile, path, options));
    }

    [Op("write.entity.solid3d.loft", "Loft from a width x depth rectangle at z 0 to a top_width x top_depth rectangle at z height", Writes = true)]
    static object Loft(Job job, double width = 1, double depth = 1, double topWidth = 0.5, double topDepth = 0.5, double height = 1, string layer = "")
    {
        using var bottom = Rectangle(width, depth, nameof(depth));
        using var top = Rectangle(topWidth, topDepth, "top_depth", "top_width");
        top.TransformBy(Matrix3d.Displacement(new Vector3d(0, 0, height)));
        using var options = new LoftOptions();
        return Solid(job, layer, "LOFT_FAILED", s => s.CreateLoftedSolid([bottom, top], [], null, options));
    }

    [Op("write.entity.surface", "Create a flat width x height surface at the origin", Writes = true)]
    static object Surface(Job job, double width = 1, double height = 1, string layer = "")
    {
        using var profile = Rectangle(width, height);
        return job.Create(Try("SURFACE_CREATE_FAILED", () => Autodesk.AutoCAD.DatabaseServices.Surface.CreateFrom(profile)), layer, new { kind = "AcDbSurface" });
    }

    [Op("write.entity.nurbsurface", "Create a flat width x height NURBS surface at the origin", Writes = true)]
    static object NurbSurface(Job job, double width = 1, double height = 1, string layer = "")
    {
        Point3dCollection corners = [Point3d.Origin, new(Positive(width, nameof(width)), 0, 0), new(0, Positive(height, nameof(height)), 0), new(width, height, 0)];
        var surface = Try("NURBSURFACE_SET_FAILED", () => new Autodesk.AutoCAD.DatabaseServices.NurbSurface(1, 1, false, 2, 2, corners, [1, 1, 1, 1], [0, 0, 1, 1], [0, 0, 1, 1]));
        return job.Create(surface, layer, new { kind = "AcDbNurbSurface" });
    }

    static object Solid(Job job, string layer, string code, Action<Solid3d> make) =>
        job.Create(new Solid3d().Filled(solid => Try(code, () => make(solid))), layer, new { kind = "AcDb3dSolid" });

    static Polyline Rectangle(double width, double height, string heightName = "height", string widthName = "width")
    {
        Positive(width, widthName);
        Positive(height, heightName);
        var line = new Polyline(4);
        foreach (var (i, p) in new Point2d[] { new(0, 0), new(width, 0), new(width, height), new(0, height) }.Index()) line.AddVertexAt(i, p, 0, 0, 0);
        line.Closed = true;
        return line;
    }
}
