using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Patching
{
    static readonly Arg Patch = new("patch", Kind.Object, "A cad_patch.v1 object.", true);
    static readonly Arg Dwg = new("dwg", Kind.Text, "Drawing to start from. It is never written.", true, Also: ["dwg_path"]);
    static readonly Arg Handle = new("handle", Kind.Text, "Entity handle in hexadecimal.", true);
    static readonly Arg Author = new("author_agent", Kind.Text, "Who is writing.", true);
    static readonly Arg Out = new("out", Kind.Text, "Folder for the new drawing and the result files.", true, Also: ["out_dir"]);

    public static readonly Tool[] Tools =
    [
        new("cad.patch_dry_run", "Check a patch, grade its risk and list the operations it would run, without running them.",
            [Patch, Dwg with { Required = false }, Out with { Required = false, Help = "Folder to write patch.json and dry_run_plan.json to." }], DryRun),
        new("cad.patch_apply_staged", "Apply a patch and save the result as a new drawing. The original is never written. The answer lists what each operation did and what changed.",
        [
            Patch, Dwg with { Name = "dwg_path", Also = ["dwg"] }, Out with { Name = "out_dir", Also = ["out"] },
            new("batch", Kind.Object, "{enabled, max_ops_per_batch, pre_inspect: skip|full, post_inspect: skip|full, resume, batch_timeout_ms}. Use it for patches with hundreds of operations.")
        ], Apply),
        new("cad.anchor_set", "Attach an interpretation of an entity, as JSON, to the entity in a new drawing.",
            [Dwg, Handle, new("body", Kind.Object, "The interpretation.", true), Author, new("tags", Kind.Texts, "Free tags."), Out], AnchorSet),
        new("cad.anchor_clear", "Mark an entity's semantic anchor as cleared in a new drawing.", [Dwg, Handle, Author, Out], AnchorClear)
    ];

    static Task<JsonObject> DryRun(Call call) => throw new NotImplementedException();
    static Task<JsonObject> Apply(Call call) => throw new NotImplementedException();
    static Task<JsonObject> AnchorSet(Call call) => throw new NotImplementedException();
    static Task<JsonObject> AnchorClear(Call call) => throw new NotImplementedException();
}
