using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Leaders
{
    [Op("write.entity.leader", "Create a leader, with an MTEXT annotation when text is given", Writes = true)]
    static object Legacy(Job job, [Also("points")] Point3d[] vertices, string text = "", double height = 2.5, string layer = "")
    {
        Require(vertices);
        var elevation = vertices[0].Z;
        var points = Array.ConvertAll(vertices, v => new Point3d(v.X, v.Y, elevation));
        using var note = text.Length > 0 ? Note(job, text, points[^1], height) : null;
        ObjectId? annotation = note is null ? null : job.Add(note, layer, "ANNOTATION_APPEND_FAILED");
        var leader = new Leader();
        leader.SetDatabaseDefaults(job.Db);
        leader.DimensionStyle = job.Db.Dimstyle;
        leader.IsSplined = false;
        leader.HasArrowHead = true;
        foreach (var point in points) leader.AppendVertex(point);
        leader.TransformBy(Matrix3d.Displacement(Vector3d.ZAxis * elevation));
        var report = job.Created(leader, layer, new { annotation_handle = annotation, vertex_count = vertices.Length });
        if (annotation is { } attached)
        {
            Annotations.Measure(note!);
            leader.Annotation = attached;
        }
        return report;
    }

    [Op("write.entity.mleader", "Create a multileader with MTEXT content", Writes = true)]
    static object Multi(Job job, [Also("points")] Point3d[] vertices, string text = "", double height = 2.5, string layer = "")
    {
        Require(vertices);
        var sized = Annotations.Given(height, "height");
        using var note = Note(job, text.Length > 0 ? text : "MLeader", vertices[^1], height);
        var leader = new MLeader();
        leader.SetDatabaseDefaults(job.Db);
        leader.ContentType = ContentType.MTextContent;
        leader.MText = note;
        if (sized) leader.TextHeight = height;
        leader.LeaderLineType = LeaderType.StraightLeader;
        int group = -1, line = -1;
        Annotations.Must("MLEADER_BUILD_FAILED", () =>
        {
            group = leader.AddLeader();
            line = leader.AddLeaderLine(group);
            leader.AddFirstVertex(line, vertices[0]);
            foreach (var vertex in vertices.Skip(1)) leader.AddLastVertex(line, vertex);
        });
        return job.Created(leader, layer, new { leader_index = group, leader_line_index = line, vertex_count = vertices.Length });
    }

    static void Require(Point3d[] vertices)
    {
        if (vertices.Length < 2) throw new OpError("MISSING_ARG", "vertices needs at least 2 points");
    }

    static MText Note(Job job, string text, Point3d at, double height)
    {
        var note = new MText();
        note.SetDatabaseDefaults(job.Db);
        note.Location = at;
        if (Annotations.Given(height, "height")) note.TextHeight = height;
        note.Contents = text;
        return note;
    }
}
