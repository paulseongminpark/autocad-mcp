using System.ComponentModel;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

static class LiveDocument
{
    const string HandlesHelp = "Handles of the entities";

    static Document Active(Job job) => job.Host == "side_database"
        ? throw new OpError("DOCUMENT_REQUIRED", "this needs the drawing open as a document")
        : Application.DocumentManager.MdiActiveDocument;

    static Editor Screen(Job job)
    {
        var document = Active(job);
        return job.Host == "full_autocad" ? document.Editor
            : throw new OpError("ATTENDED_ONLY", "this needs a full AutoCAD with a screen", new { host_mode = job.Host, interactive_editor_required = true });
    }

    static int Each(Job job, string[] handles, Action<Entity> act)
    {
        var done = 0;
        foreach (var handle in handles)
            try { act(job.Open<Entity>(handle)); done++; }
            catch (System.Exception e) when (e is OpError or Autodesk.AutoCAD.Runtime.Exception) { }
        return done;
    }

    [Op("live.echo", "Return the message")]
    static object Echo(Job job, string message = "") => new { echo = message };

    [Op("live.status", "Whether the live pipe is being served, and the size of the open drawing")]
    static object Status(Job job) => new { pump = LivePump.Serving ? "running" : "stopped", host_mode = job.Host, has_database = true, modelspace_entities = job.ModelSpaceCount };

    [Op("live.list_documents", "Every open drawing")]
    static object Documents(Job job) => new
    {
        documents = Application.DocumentManager.Cast<Document>().Select(d =>
        {
            using var tr = d.Database.TransactionManager.StartOpenCloseTransaction();
            return new { working_database = d.Database == job.Db, dwg_path = d.Name, modelspace_entities = new Job(d.Database, tr, job.Host).ModelSpaceCount };
        }).ToArray()
    };

    [Op("live.active_document", "File, model space and size of the drawing")]
    static object Document(Job job) => new
    {
        dwg_path = job.Db.OriginalFileName is { Length: > 0 } path ? path : null,
        modelspace_handle = job.ModelSpace().Handle.ToString(),
        modelspace_entities = job.ModelSpaceCount,
        autocad_mcp_probes = job.ModelSpace().Cast<ObjectId>().Count(id => id.ObjectClass.Name == ProbeOverrule.Probe)
    };

    [Op("live.inspect_entity", "Class, layer, owner and main geometry of an entity")]
    static object Entity(Job job, string handle)
    {
        var e = job.Open<Entity>(handle);
        object geometry = e switch
        {
            Line l => new { start = l.StartPoint, end = l.EndPoint },
            Arc a => new { center = a.Center, radius = a.Radius, start_angle = a.StartAngle, end_angle = a.EndAngle },
            Circle c => new { center = c.Center, radius = c.Radius },
            BlockReference b => new { position = b.Position, block_record_handle = b.BlockTableRecord.Handle.ToString() },
            DBText t => new { position = t.Position, text = t.TextString },
            _ => new { }
        };
        return new { entity = new Dictionary<string, object?> { ["handle"] = handle, ["dxf_name"] = e.GetRXClass().Name, ["layer"] = e.Layer, ["owner_handle"] = e.OwnerId.Handle.ToString() }.With(geometry) };
    }

    [Op("live.inspect_selection", "Handles of the entities the person has selected")]
    static object Selection(Job job)
    {
        var selected = Screen(job).SelectImplied().Value?.GetObjectIds() ?? [];
        return new { host_mode = job.Host, selection = selected.Select(id => id.Handle.ToString()).ToArray(), count = selected.Length };
    }

    [Op("live.highlight_handles", "Highlight entities on the screen")]
    static object Highlight(Job job, [Description(HandlesHelp)] string[] handles)
    {
        Screen(job);
        var done = Each(job, handles, e => e.Highlight());
        return new { host_mode = job.Host, requested = handles.Length, highlighted = done, missed = handles.Length - done };
    }

    [Op("live.clear_highlight", "Take the highlight off entities")]
    static object Unhighlight(Job job, [Description(HandlesHelp)] string[] handles)
    {
        Screen(job);
        var done = Each(job, handles, e => e.Unhighlight());
        return new { host_mode = job.Host, requested = handles.Length, cleared = done, missed = handles.Length - done };
    }

    [Op("live.zoom_to_handles", "Show entities in the middle of the screen, seen from above")]
    static object Zoom(Job job, [Description(HandlesHelp)] string[] handles)
    {
        const double margin = 1.15;
        var editor = Screen(job);
        var box = new Extents3d();
        var used = Each(job, handles, e => box.AddExtents(e.GeometricExtents));
        if (used == 0) throw new OpError("ENTITY_NOT_FOUND", "no requested handle has extents");
        var size = box.MaxPoint - box.MinPoint;
        var center = box.MinPoint + size / 2;
        var (width, height) = (Side(size.X), Side(size.Y));
        using var view = new ViewTableRecord { ViewDirection = Vector3d.ZAxis, Target = center, CenterPoint = Point2d.Origin, Width = width, Height = height };
        editor.SetCurrentView(view);
        return new { host_mode = job.Host, requested = handles.Length, used, missed = handles.Length - used, center, width, height };

        static double Side(double length) => (length > 1e-9 ? length : 1) * margin;
    }

    [Op("live.render_view", "Regenerate the screen")]
    static object Render(Job job)
    {
        var editor = Screen(job);
        editor.Regen();
        editor.UpdateScreen();
        return new { host_mode = job.Host, regenerated = true };
    }
}
