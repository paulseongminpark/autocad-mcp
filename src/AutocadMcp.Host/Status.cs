using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Status
{
    public static readonly Tool[] Tools =
    [
        new("cad.status", "Versions, available operations and the state of this installation. Does not start AutoCAD.",
        [
            new("schema_version", Kind.Whole, "1 is the older flat shape, 2 separates revision, capability and proof.", OneOf: ["1", "2"], Default: "1"),
            new("expected_revision", Kind.Text, "Commit the caller expects this installation to be built from. Needs schema_version 2.", Extra: """{"pattern":"^[0-9a-f]{40}$"}""")
        ], Read, """{"allOf":[{"if":{"required":["expected_revision"]},"then":{"properties":{"schema_version":{"const":2}},"required":["schema_version"]}}]}""")
    ];

    static Task<JsonObject> Read(Call call) => throw new NotImplementedException();
}
