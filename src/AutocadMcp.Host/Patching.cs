using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Patching
{
    static readonly Arg Dwg = new("dwg", Kind.Text, "Drawing to start from. It is never written.", true, Also: ["dwg_path"]);
    static readonly Arg Handle = new("handle", Kind.Text, "Entity handle in hexadecimal.", true);
    static readonly Arg Author = new("author_agent", Kind.Text, "Who is writing.", true);
    static readonly Arg Out = new("out", Kind.Text, "Folder for the new drawing and the result files. The same call into the same folder gives the same result; a folder that holds another result is refused.", true, Also: ["out_dir"]);

    static readonly Arg Given = new("patch", Kind.Object,
        "A cad_patch.v1 object. Any argument of an operation may be {\"$handle\": \"<step_id>\"}: the handle of the entity an earlier operation makes.", true);

    static readonly Arg Batch = new("batch", Kind.Object,
        "{enabled, pre_inspect: skip|full, post_inspect: skip|full, resume, batch_timeout_ms, max_ops_per_batch}. With enabled, the drawing is not read back before and after unless asked, and before when the patch has preconditions: "
        + "use it for big drawings. resume false starts over in a folder that already holds a result and sets the old drawing aside. All operations run as one order, so max_ops_per_batch changes nothing.");

    public static readonly Tool[] Tools = Make(PatchParts.Real);

    public static Tool[] Make(PatchParts parts) =>
    [
        new("cad.patch_dry_run", "Check a patch, grade its risk and list the operations it would run, without running them.",
            [Given, Dwg with { Required = false }, Out with { Required = false, Help = "Folder to write patch.json and dry_run_plan.json to." }], DryRun),
        new("cad.patch_apply_staged", "Apply a patch and save the result as a new drawing, or save nothing when an operation fails. The original is never written. The answer lists what each operation did and what changed.",
            [Given, Dwg with { Name = "dwg_path", Also = ["dwg"] }, Out with { Name = "out_dir", Also = ["out"] }, Batch], call => Apply(call, parts)),
        new("cad.anchor_set", "Attach an interpretation of an entity, as JSON, to the entity in a new drawing.",
            [Dwg, Handle, new("body", Kind.Object, "The interpretation.", true), Author, new("tags", Kind.Texts, "Free tags."), Out],
            call => Anchor(call, parts, "set", () => PatchAnchors.Set(call.Text("handle"), call.Object("body")!, call.Text("author_agent"), call.Texts("tags") ?? [], DateTimeOffset.UtcNow))),
        new("cad.anchor_clear", "Remove an entity's semantic anchor in a new drawing.", [Dwg, Handle, Author, Out],
            call => Anchor(call, parts, "clear", () => PatchAnchors.Clear(call.Text("handle"), call.Text("author_agent"))))
    ];

    static Task<JsonObject> DryRun(Call call) => Task.FromResult(Plan(call.Raw("patch"), call.Maybe("dwg"), call.Maybe("out")));

    static JsonObject Plan(JsonNode? patch, string? dwg, string? into)
    {
        var plan = new PatchPlan(Patch.Read(patch)).Report();
        if (into is not { Length: > 0 }) return plan;
        var folder = Path.GetFullPath(into);
        var (patchFile, planFile) = (Path.Combine(folder, "patch.json"), Path.Combine(folder, "dry_run_plan.json"));
        if (patch is not null) Json.Save(patch, patchFile);
        Json.Save(plan, planFile);
        (plan["out_dir"], plan["patch_ref"], plan["plan_ref"], plan["dwg"]) = (folder, patchFile, planFile, dwg);
        return plan;
    }

    static async Task<JsonObject> Apply(Call call, PatchParts parts)
    {
        var (patch, dwg, into) = (call.Raw("patch"), call.Text("dwg_path"), call.Text("out_dir"));
        var read = Patch.Read(patch);
        return read.DryRun ? Plan(patch, dwg, into) : await PatchRun.Apply(call.Services, parts, PatchOptions.Read(call.Object("batch"), read), patch, dwg, into, call.Stop);
    }

    static async Task<JsonObject> Anchor(Call call, PatchParts parts, string action, Func<JsonObject> make)
    {
        var answer = new JsonObject { ["schema"] = Names.Of($"cadctl.anchor_{action}.v1"), ["status"] = "blocked", ["handle"] = call.Text("handle") };
        JsonObject patch;
        try { patch = make(); }
        catch (ArgumentException e)
        {
            answer["reason"] = e.Message;
            return answer;
        }
        var folder = new PatchFolder(Path.GetFullPath(call.Text("out")));
        if (folder.Kept(folder.Patch) is JsonObject earlier && JsonNode.DeepEquals(earlier["idempotency_key"], patch["idempotency_key"])) patch = earlier;
        var result = await PatchRun.Apply(call.Services, parts, PatchOptions.Read(null, Patch.Read(patch)), patch, call.Text("dwg"), folder.Root, call.Stop);
        (answer["status"], answer["patch_result"]) = ((string?)result["status"], result);
        if (result["reason"] is { } why) answer["reason"] = why.DeepClone();
        return answer;
    }
}
