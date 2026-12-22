using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Registry
{
    public static readonly Tool[] Tools =
    [
        new("cad.registry_status", "How many operations there are, by family and status.", [], Coverage),
        new("cad.registry_explain", "The full record of one operation: arguments, what it needs, whether it writes.",
            [new("op_id", Kind.Text, "Operation id, for example inspect.database.graph.", true, Also: ["operation", "id"])], Explain),
        new("cad.registry_list", "Every operation.", [], List, Listed: false)
    ];

    static Task<JsonObject> Coverage(Call call) => throw new NotImplementedException();
    static Task<JsonObject> Explain(Call call) => throw new NotImplementedException();
    static Task<JsonObject> List(Call call) => throw new NotImplementedException();
}
