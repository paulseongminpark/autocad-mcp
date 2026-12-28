using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

static class ArchitecturalInsert
{
    public static void Bring(Job job, Database source, Action insert)
    {
        if (!ArchitecturalObjects.AreIn(source))
        {
            ArchitecturalSettings.Forget(source);
            insert();
            return;
        }
        ArchitecturalSettings.KeepOne(source, job.Db, job.CanBeTakenBack);
        if (job.CanBeTakenBack) ArchitecturalSettings.GoneWhileReplayed(job.Db, () => CurtainWalls.GoneBeforeTheirParts(job.Db, insert));
        else insert();
    }
}
