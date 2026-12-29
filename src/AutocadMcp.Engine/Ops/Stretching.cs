using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Stretching
{
    [Op("modify.entity.stretch", "Move every end, corner and whole object inside a rectangle of model space, so that walls that meet stay joined and hatches and dimensions follow", Writes = true)]
    static object Stretch(Job job, [Description("Two opposite corners of the rectangle, seen from above")] Point3d[] window, Vector3d translate,
        [Description("Only these objects; without it, all that show and are not on a locked layer")] string[]? handles = null)
    {
        if (window.Length != 2) throw new OpError("INVALID_ARGUMENT", "window must be two opposite corners");
        var area = new Box(Math.Min(window[0].X, window[1].X), Math.Min(window[0].Y, window[1].Y), Math.Max(window[0].X, window[1].X), Math.Max(window[0].Y, window[1].Y));
        var (moved, stretched, locked, tied) = (new HashSet<ObjectId>(), new List<ObjectId>(), new List<ObjectId>(), new List<Hatch>());
        foreach (var id in handles?.Select(handle => job.Editable(job.Source<Entity>(handle).ObjectId)).Distinct() ?? job.ModelSpace().Cast<ObjectId>().ToArray())
        {
            if (job.Open<DBObject>(id) is not Entity entity || handles is null && !Shows(entity)) continue;
            if (entity is Hatch { Associative: true } hatch) { tied.Add(hatch); continue; }
            var (inside, whole) = Inside(entity, area);
            if (inside.Count == 0 && !whole) continue;
            if (job.Open<LayerTableRecord>(entity.LayerId).IsLocked) locked.Add(id);
            else if (whole) Move(entity);
            else
            {
                var changed = true;
                Change(entity, () => changed = OleFrames.Stretch(entity, inside, translate));
                if (changed) stretched.Add(id);
            }
        }
        foreach (var hatch in tied.Where(hatch => HatchTies.Sources(hatch)!.SelectMany(ids => ids).All(moved.Contains) && !job.Open<LayerTableRecord>(hatch.LayerId).IsLocked)) Move(hatch);
        return new { moved = Handles(moved), stretched = Handles(stretched), locked = Handles(locked) };

        void Move(Entity entity)
        {
            Change(entity, () => OleFrames.Transform(entity, Matrix3d.Displacement(translate)));
            moved.Add(entity.ObjectId);
        }

        bool Shows(Entity entity) => entity.Visible && job.Open<LayerTableRecord>(entity.LayerId) is { IsOff: false, IsFrozen: false };
    }

    static void Change(Entity entity, Action change) => Try("STRETCH_FAILED", () =>
    {
        entity.UpgradeOpen();
        change();
    }, errorstatus => new { errorstatus, handle = entity.Handle.ToString() });

    static (IntegerCollection Points, bool Whole) Inside(Entity entity, Box area)
    {
        var points = new Point3dCollection();
        using var loaded = entity is Ole2Frame ? (Entity)entity.Clone() : null;
        ObjectReading.Ask(() => { (loaded ?? entity).GetStretchPoints(points); return true; }, out _);
        var inside = Enumerable.Range(0, points.Count).Where(i => Holds(points[i])).ToArray();
        return (new(inside), points.Count > 0 ? inside.Length == points.Count : entity.Bounds is { } box && Holds(box.MinPoint) && Holds(box.MaxPoint));

        bool Holds(Point3d p) => area.Holds(new(p.X, p.Y), 0);
    }

    static string[] Handles(IEnumerable<ObjectId> ids) => [.. ids.Select(id => id.Handle.ToString())];
}
