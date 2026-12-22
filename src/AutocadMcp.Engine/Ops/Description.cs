namespace AutocadMcp.Engine.Ops;

static class Description
{
    [Op("inspect.engine.operations", "Every operation of this engine with its arguments")]
    static object Operations(Job job) => new { operations = Op.All.OrderBy(o => o.Declared.Id, StringComparer.Ordinal).Select(o => o.Describe()) };
}
