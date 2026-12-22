using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

sealed class PreviewJig(Point3d from, string prompt) : EntityJig(new Line(from, from)), IDisposable
{
    public PromptPointResult? Last { get; private set; }
    public Point3d Point { get; private set; } = from;

    protected override SamplerStatus Sampler(JigPrompts prompts)
    {
        Last = prompts.AcquirePoint(new JigPromptPointOptions(prompt) { BasePoint = ((Line)Entity).StartPoint, UseBasePoint = true, UserInputControls = UserInputControls.Accept3dCoordinates });
        if (Last.Status != PromptStatus.OK) return SamplerStatus.Cancel;
        if (Last.Value == Point) return SamplerStatus.NoChange;
        Point = Last.Value;
        return SamplerStatus.OK;
    }

    protected override bool Update()
    {
        ((Line)Entity).EndPoint = Point;
        return true;
    }

    public void Dispose() => Entity.Dispose();
}

static class Jigs
{
    [Op("interact.jig.acquire", "Ask the user for a point while a preview line follows the cursor", Needs = Needs.Document)]
    static object Acquire(Job job, [Also("base"), Description("Start of the preview line")] Point3d? point = null, string prompt = "\nSpecify point: ", [Description(Input.Execute)] bool execute = false) =>
        Input.Ask(job, prompt, point, execute, editor =>
        {
            using var jig = new PreviewJig(point ?? default, prompt);
            var ended = editor.Drag(jig);
            return jig.Last ?? ended;
        });

    [Op("interact.jig.run", "Let the user drag a preview line from a base point; nothing is added to the drawing", Needs = Needs.Document)]
    static object Run(Job job, [Also("base"), Description("Start of the preview line")] Point3d? point = null, [Description(Input.Execute)] bool execute = false)
    {
        var from = point ?? default;
        using var jig = new PreviewJig(from, "\nSpecify end point: ");
        var (code, name) = !execute ? (-6, "kNoChange") : Input.Attended(job).Drag(jig).Status switch
        {
            PromptStatus.OK => (0, "kNormal"),
            PromptStatus.None => (-1, "kNull"),
            PromptStatus.Cancel => (-4, "kCancel"),
            PromptStatus.Modeless => (-17, "kModeless"),
            _ => (-3, "kOther")
        };
        return new
        {
            jig = "AutocadMcpLineJig", execute_requested = execute, drag_status = code, drag_status_name = name,
            @base = from, point = jig.Point, appended_to_dwg = false, original_dwg_written = false
        };
    }
}
