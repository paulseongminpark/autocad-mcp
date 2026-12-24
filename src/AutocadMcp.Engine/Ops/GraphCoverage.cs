using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

sealed class GraphCoverage
{
    static readonly string[] Counted = [
        "layers", "linetypes", "text_styles", "dim_styles", "viewports", "app_ids", "ucs", "views", "block_table_records", "block_definitions", "layouts", "xrefs",
        "dictionary_entries", "xrecords", "xrecord_items", "xdata_blocks", "xdata_items", "extension_dictionaries", "extension_dictionary_entries",
        "extension_xrecords", "extension_xrecord_items", "hatch_loops", "hatch_loop_vertices"];
    static readonly string[] Implemented = [
        "layers", "linetypes", "text_styles", "dim_styles", "ucs", "views", "viewports", "block_table_records", "block_definitions", "layouts", "xrefs",
        "dictionaries", "xrecords", "xdata", "extension_dictionaries", "hatch_loops"];
    static readonly string[] Present = [
        "database", "symbol_tables", "block_table_records", "block_definitions", "layouts", "xrefs", "dictionaries", "extension_dictionaries", "xrecords", "xdata", "hatch_loops"];

    readonly Dictionary<string, int> counts = Counted.ToDictionary(name => name, _ => 0);
    readonly List<Handle> drawn = [], defined = [];

    public bool Whole { get; private set; } = true;
    public int this[string name] { get => counts[name]; set => counts[name] = value; }

    public void Missing() => Whole = false;
    public void Missing(Handle entity, bool inBlock)
    {
        Whole = false;
        (inBlock ? defined : drawn).Add(entity);
    }

    public void Write(Utf8JsonWriter w)
    {
        using var _ = w.Object("coverage");
        w.Put("population_entities", Whole ? "implemented" : "partial");
        foreach (var section in Implemented) w.Put(section, "implemented");
        w.Put("proxy_objects", "partial");
        using (w.Object("counts"))
            foreach (var (name, count) in counts) w.Put(name, count);
        w.Put("sections_present", Present);
        using (w.List("incomplete_entities"))
            foreach (var handle in drawn.Concat(defined)) w.Add(handle);
        w.Put("sections_skipped", ["groups", "materials", "plot_settings"]);
    }
}
