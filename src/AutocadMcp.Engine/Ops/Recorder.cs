using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Pline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using Polyline = Autodesk.AutoCAD.GraphicsInterface.Polyline;
using Viewport = Autodesk.AutoCAD.GraphicsInterface.Viewport;

namespace AutocadMcp.Engine.Ops;

sealed class Drawn
{
    public Dictionary<string, int> Primitives { get; } = new[] { "circle", "circular_arc", "elliptical_arc", "polyline", "polygon", "poly_polyline", "poly_polygon", "mesh", "shell", "text", "xline", "ray", "pline", "image", "draw_nested", "edge", "dots" }.ToDictionary(k => k, _ => 0);
    public int Total => Primitives.Values.Sum();
    public int Vertices { get; private set; }
    public int FacedSurfaces { get; private set; }
    public Point3d? First { get; private set; }
    public Extents3d? Extents { get; private set; }
    public Matrix3d World => worlds.TryPeek(out var world) ? world : Matrix3d.Identity;
    readonly Stack<Matrix3d> worlds = [];

    public bool Push(Matrix3d matrix)
    {
        worlds.Push(World * matrix);
        return true;
    }

    public bool Pop() => worlds.TryPop(out _);

    public void Bound(Extents3d extents)
    {
        extents.TransformBy(World);
        Extents = extents;
    }

    public bool Add(string kind, Point3dCollection? points = null, FaceData? faces = null, bool eye = false)
    {
        Primitives[kind]++;
        if (faces is not null) FacedSurfaces++;
        if (points is { Count: > 0 })
        {
            Vertices += points.Count;
            First ??= eye ? points[0] : points[0].TransformBy(World);
        }
        return true;
    }
}

sealed partial class DrawContext(Database db) : Context
{
    public override Database Database => db;
    public override bool IsBoundaryClipping => false;
    public override bool IsPlotGeneration => false;
}

sealed class DrawTraits : SubEntityTraits
{
    public HashSet<string> Given { get; } = [];
    public override short Color { get; set { field = value; Given.Add(nameof(Color)); } } = 256;
    public override EntityColor TrueColor { get; set { field = value; Given.Add(nameof(TrueColor)); } }
    public override LineWeight LineWeight { get; set { field = value; Given.Add(nameof(LineWeight)); } } = LineWeight.ByLayer;
    public override ObjectId Layer { get; set; }
    public override ObjectId LineType { get; set; }
    public override double LineTypeScale { get; set; } = 1;
    public override double Thickness { get; set; }
    public override FillType FillType { get; set; } = FillType.FillNever;
    public override Fill? Fill { get; set; }
    public override Transparency Transparency { get; set; }
    public override bool SelectionOnlyGeometry { get; set; }
    public override ShadowFlags ShadowFlags { get; set; }
    public override int DrawFlags { get; set; }
    public override ObjectId VisualStyle { get; set; }
    public override bool Sectionable { get; set; }
    public override Mapper? Mapper { get; set; }
    public override ObjectId Material { get; set; }
    public override PlotStyleDescriptor PlotStyleDescriptor { get; set; }
    public override void SetSelectionMarker(IntPtr marker) { }
}

sealed class WorldRecorder(Database db, RegenType regen, Drawn drawn) : WorldDraw
{
    readonly WorldPen pen = new(drawn);
    readonly DrawContext context = new(db);
    public DrawTraits Traits { get; } = new();
    public override WorldGeometry Geometry => pen;
    public override Geometry RawGeometry => pen;
    public override Context Context => context;
    public override SubEntityTraits SubEntityTraits => Traits;
    public override RegenType RegenType => regen;
    public override int NumberOfIsolines => 4;
    public override bool IsDragging => false;
    public override bool RegenAbort => false;
    public override double Deviation(DeviationType type, Point3d point) => 0;
}

sealed class ViewportRecorder(Database db, RegenType regen, Drawn drawn) : ViewportDraw
{
    readonly ViewportPen pen = new(drawn);
    readonly TopView view = new();
    readonly DrawContext context = new(db);
    readonly DrawTraits traits = new();
    public override ViewportGeometry Geometry => pen;
    public override Geometry RawGeometry => pen;
    public override Viewport Viewport => view;
    public override Context Context => context;
    public override SubEntityTraits SubEntityTraits => traits;
    public override RegenType RegenType => regen;
    public override int NumberOfIsolines => 4;
    public override bool IsDragging => false;
    public override bool RegenAbort => false;
    public override int SequenceNumber => 0;
    public override ObjectId ViewportObjectId => ObjectId.Null;
    public override bool IsValidId(IntPtr id) => true;
    public override double Deviation(DeviationType type, Point3d point) => 0;
}

sealed class TopView : Viewport
{
    public override Point3d CameraLocation => Point3d.Origin;
    public override Point3d CameraTarget => Point3d.Origin;
    public override Vector3d CameraUpVector => Vector3d.YAxis;
    public override Matrix3d EyeToWorldTransform => Matrix3d.Identity;
    public override Matrix3d WorldToEyeTransform => Matrix3d.Identity;
    public override Matrix3d EyeToModelTransform => Matrix3d.Identity;
    public override Matrix3d ModelToEyeTransform => Matrix3d.Identity;
    public override Extents2d DeviceContextViewportCorners => new(0, 0, 100, 100);
    public override FrontAndBackClipping FrontAndBackClipping => new();
    public override bool IsPerspective => false;
    public override double LinetypeScaleMultiplier => 1;
    public override double LinetypeGenerationCriteria => 1;
    public override IntPtr ViewportId => 0;
    public override int AcadWindowId => 0;
    public override Point3d DoPerspective(Point3d point) => point;
    public override Point3d DoInversePerspective(Point3d point) => point;
    public override Point2d GetNumPixelsInUnitSquare(Point3d point) => new(0, 0);
}

sealed class WorldPen(Drawn drawn) : WorldGeometry
{
    public override void SetExtents(Extents3d extents) => drawn.Bound(extents);
    public override void StartAttributesSegment() { }

    public override Matrix3d ModelToWorldTransform => drawn.World;
    public override Matrix3d WorldToModelTransform => drawn.World.Inverse();
    public override bool PushModelTransform(Vector3d normal) => drawn.Push(Matrix3d.PlaneToWorld(normal));
    public override bool PushModelTransform(Matrix3d matrix) => drawn.Push(matrix);
    public override bool PopModelTransform() => drawn.Pop();
    public override Matrix3d PushPositionTransform(PositionBehavior behavior, Point3d offset) => Matrix3d.Identity;
    public override Matrix3d PushPositionTransform(PositionBehavior behavior, Point2d offset) => Matrix3d.Identity;
    public override Matrix3d PushScaleTransform(ScaleBehavior behavior, Point3d extents) => Matrix3d.Identity;
    public override Matrix3d PushScaleTransform(ScaleBehavior behavior, Point2d extents) => Matrix3d.Identity;
    public override Matrix3d PushOrientationTransform(OrientationBehavior behavior) => Matrix3d.Identity;
    public override bool PushClipBoundary(ClipBoundary boundary) => true;
    public override void PopClipBoundary() { }

    public override bool Circle(Point3d center, double radius, Vector3d normal) => drawn.Add("circle");
    public override bool Circle(Point3d a, Point3d b, Point3d c) => drawn.Add("circle");
    public override bool CircularArc(Point3d center, double radius, Vector3d normal, Vector3d start, double sweep, ArcType type) => drawn.Add("circular_arc");
    public override bool CircularArc(Point3d a, Point3d b, Point3d c, ArcType type) => drawn.Add("circular_arc");
    public override bool EllipticalArc(Point3d center, Vector3d normal, double major, double minor, double start, double end, double tilt, ArcType type) => drawn.Add("elliptical_arc");
    public override bool Polyline(Point3dCollection points, Vector3d normal, IntPtr marker) => drawn.Add("polyline", points);
    public override bool Polyline(Polyline line) => drawn.Add("polyline", line.Points);
    public override bool Polyline(Pline line, int from, int segments) => drawn.Add("pline");
    public override bool PolyPolyline(PolylineCollection lines) => drawn.Add("poly_polyline");
    public override bool Polypoint(Point3dCollection points, Vector3dCollection normals, IntPtrCollection markers) => drawn.Add("dots", points);
    public override bool Polygon(Point3dCollection points) => drawn.Add("polygon", points);
    public override bool PolyPolygon(UInt32Collection counts, Point3dCollection positions, UInt32Collection sizes, Point3dCollection points, EntityColorCollection outlines, LinetypeCollection linetypes, EntityColorCollection fills, TransparencyCollection opacities) => drawn.Add("poly_polygon");
    public override bool Mesh(int rows, int columns, Point3dCollection points, EdgeData edges, FaceData faces, VertexData vertices, bool normals) => drawn.Add("mesh", points, faces);
    public override bool Shell(Point3dCollection points, IntegerCollection list, EdgeData edges, FaceData faces, VertexData vertices, bool normals) => drawn.Add("shell", points, faces);
    public override bool Text(Point3d position, Vector3d normal, Vector3d direction, double height, double width, double oblique, string message) => drawn.Add("text");
    public override bool Text(Point3d position, Vector3d normal, Vector3d direction, string message, bool raw, TextStyle style) => drawn.Add("text");
    public override bool Xline(Point3d a, Point3d b) => drawn.Add("xline");
    public override bool Ray(Point3d a, Point3d b) => drawn.Add("ray");
    public override bool WorldLine(Point3d a, Point3d b) => drawn.Add("polyline");
    public override bool Draw(Drawable value) => drawn.Add("draw_nested");
    public override bool Image(ImageBGRA32 image, Point3d position, Vector3d u, Vector3d v) => drawn.Add("image");
    public override bool Image(ImageBGRA32 image, Point3d position, Vector3d u, Vector3d v, TransparencyMode mode) => drawn.Add("image");
    public override bool RowOfDots(int count, Point3d start, Vector3d step) => drawn.Add("dots");
    public override bool OwnerDraw(GdiDrawObject value, Point3d position, Vector3d u, Vector3d v) => drawn.Add("image");
    public override bool Edge(Curve2dCollection curves) => drawn.Add("edge");
    public override bool Curve(Curve3d curve) => drawn.Add("polyline");
}

sealed class ViewportPen(Drawn drawn) : ViewportGeometry
{
    public override bool PolylineEye(Point3dCollection points) => drawn.Add("polyline", points, eye: true);
    public override bool PolygonEye(Point3dCollection points) => drawn.Add("polygon", points, eye: true);
    public override bool DeviceContextPolyline(Point3dCollection points) => drawn.Add("polyline", points, eye: true);
    public override bool DeviceContextPolygon(Point3dCollection points) => drawn.Add("polygon", points, eye: true);
    public override bool DeviceContextRasterImage(Point3d origin, Vector3d u, Vector3d v, Matrix2d pixel, ObjectId entity, ImageOrg org, int width, int height, short depth, bool transparency, ImageSource source, Vector3d unrotated, ImageOrg original, Matrix2d unrotatedPixel, int unrotatedWidth, int unrotatedHeight) => drawn.Add("image");

    public override Matrix3d ModelToWorldTransform => drawn.World;
    public override Matrix3d WorldToModelTransform => drawn.World.Inverse();
    public override bool PushModelTransform(Vector3d normal) => drawn.Push(Matrix3d.PlaneToWorld(normal));
    public override bool PushModelTransform(Matrix3d matrix) => drawn.Push(matrix);
    public override bool PopModelTransform() => drawn.Pop();
    public override Matrix3d PushPositionTransform(PositionBehavior behavior, Point3d offset) => Matrix3d.Identity;
    public override Matrix3d PushPositionTransform(PositionBehavior behavior, Point2d offset) => Matrix3d.Identity;
    public override Matrix3d PushScaleTransform(ScaleBehavior behavior, Point3d extents) => Matrix3d.Identity;
    public override Matrix3d PushScaleTransform(ScaleBehavior behavior, Point2d extents) => Matrix3d.Identity;
    public override Matrix3d PushOrientationTransform(OrientationBehavior behavior) => Matrix3d.Identity;
    public override bool PushClipBoundary(ClipBoundary boundary) => true;
    public override void PopClipBoundary() { }

    public override bool Circle(Point3d center, double radius, Vector3d normal) => drawn.Add("circle");
    public override bool Circle(Point3d a, Point3d b, Point3d c) => drawn.Add("circle");
    public override bool CircularArc(Point3d center, double radius, Vector3d normal, Vector3d start, double sweep, ArcType type) => drawn.Add("circular_arc");
    public override bool CircularArc(Point3d a, Point3d b, Point3d c, ArcType type) => drawn.Add("circular_arc");
    public override bool EllipticalArc(Point3d center, Vector3d normal, double major, double minor, double start, double end, double tilt, ArcType type) => drawn.Add("elliptical_arc");
    public override bool Polyline(Point3dCollection points, Vector3d normal, IntPtr marker) => drawn.Add("polyline", points);
    public override bool Polyline(Polyline line) => drawn.Add("polyline", line.Points);
    public override bool Polyline(Pline line, int from, int segments) => drawn.Add("pline");
    public override bool PolyPolyline(PolylineCollection lines) => drawn.Add("poly_polyline");
    public override bool Polypoint(Point3dCollection points, Vector3dCollection normals, IntPtrCollection markers) => drawn.Add("dots", points);
    public override bool Polygon(Point3dCollection points) => drawn.Add("polygon", points);
    public override bool PolyPolygon(UInt32Collection counts, Point3dCollection positions, UInt32Collection sizes, Point3dCollection points, EntityColorCollection outlines, LinetypeCollection linetypes, EntityColorCollection fills, TransparencyCollection opacities) => drawn.Add("poly_polygon");
    public override bool Mesh(int rows, int columns, Point3dCollection points, EdgeData edges, FaceData faces, VertexData vertices, bool normals) => drawn.Add("mesh", points, faces);
    public override bool Shell(Point3dCollection points, IntegerCollection list, EdgeData edges, FaceData faces, VertexData vertices, bool normals) => drawn.Add("shell", points, faces);
    public override bool Text(Point3d position, Vector3d normal, Vector3d direction, double height, double width, double oblique, string message) => drawn.Add("text");
    public override bool Text(Point3d position, Vector3d normal, Vector3d direction, string message, bool raw, TextStyle style) => drawn.Add("text");
    public override bool Xline(Point3d a, Point3d b) => drawn.Add("xline");
    public override bool Ray(Point3d a, Point3d b) => drawn.Add("ray");
    public override bool WorldLine(Point3d a, Point3d b) => drawn.Add("polyline");
    public override bool Draw(Drawable value) => drawn.Add("draw_nested");
    public override bool Image(ImageBGRA32 image, Point3d position, Vector3d u, Vector3d v) => drawn.Add("image");
    public override bool Image(ImageBGRA32 image, Point3d position, Vector3d u, Vector3d v, TransparencyMode mode) => drawn.Add("image");
    public override bool RowOfDots(int count, Point3d start, Vector3d step) => drawn.Add("dots");
    public override bool OwnerDraw(GdiDrawObject value, Point3d position, Vector3d u, Vector3d v) => drawn.Add("image");
    public override bool Edge(Curve2dCollection curves) => drawn.Add("edge");
    public override bool Curve(Curve3d curve) => drawn.Add("polyline");
}
