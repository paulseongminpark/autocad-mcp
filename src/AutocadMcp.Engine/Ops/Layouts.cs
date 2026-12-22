using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class Layouts
{
    [Op("write.layout.create", "Create a paper space layout", Writes = true)]
    static object Create(Job job, string name)
    {
        var created = !LayoutManager.Current.LayoutExists(Tables.Given(name));
        return Tables.Attempt(() => { if (created) LayoutManager.Current.CreateLayout(name); }, status => new { created = created && status == 0, errorstatus = status, name, layouts_after = Entries(job).Count() });
    }

    [Op("inspect.layout.list", "Names of the layouts")]
    static object List(Job job)
    {
        var names = Entries(job).Select(e => job.Open<Layout>(e.Value).LayoutName).ToArray();
        return new { layouts = names.Length, names };
    }

    static IEnumerable<DBDictionaryEntry> Entries(Job job) => Dictionaries.Entries(job.Open<DBDictionary>(job.Db.LayoutDictionaryId));
}
