using System.Text.Json.Nodes;

namespace AutocadMcp.Tests;

public sealed class StatusTests
{
    const string Head = "1111111111111111111111111111111111111111";
    const string Other = "2222222222222222222222222222222222222222";
    readonly ShimHome box = new();

    static JsonObject V2(string? expected = null) =>
        expected is null ? new() { ["schema_version"] = 2 } : new() { ["schema_version"] = 2, ["expected_revision"] = expected };

    [Fact]
    public async Task Version_1_says_what_is_installed_and_what_is_missing()
    {
        var answer = await box.Call("cad.status");
        Assert.Equal("autocad_mcp.cadctl.status.v1", (string?)answer["schema"]);
        Assert.Equal("partial", (string?)answer["status"]);
        Assert.Equal("2.0.0", (string?)answer["version"]);
        Assert.Equal(box.Root, (string?)answer["router_home"]);
        Assert.Null(answer["commit"]);
        Assert.Equal(4, (int)answer["registry"]!["operation_count"]!);
        Assert.Equal(3, (int)answer["registry"]!["implemented"]!);
        Assert.Equal(1, (int)answer["registry"]!["blocked"]!);
        Assert.False((bool)answer["autocad"]!["found"]!);
        Assert.False((bool)answer["engine"]!["present"]!);
        Assert.False((bool)answer["native_available"]!);
        Assert.Contains("AutocadMcp.Engine.dll", (string?)answer["reason"]);
    }

    [Fact]
    public async Task The_engine_hash_follows_the_engine_bytes()
    {
        box.Write("prebuilt/1999/AutocadMcp.Engine.dll", "one");
        var first = await box.Call("cad.status");
        box.Write("prebuilt/1999/AutocadMcp.Engine.dll", "two");
        var second = await box.Call("cad.status");
        Assert.True((bool)first["engine"]!["present"]!);
        Assert.Matches("^[0-9a-f]{12}$", (string?)first["engine"]!["version"]);
        Assert.NotEqual((string?)first["engine"]!["version"], (string?)second["engine"]!["version"]);
    }

    [Fact]
    public async Task The_commit_is_read_from_a_branch_ref()
    {
        box.Write(".git/HEAD", "ref: refs/heads/main\n");
        box.Write(".git/refs/heads/main", Head + "\n");
        Assert.Equal(Head, (string?)(await box.Call("cad.status"))["commit"]);
    }

    [Fact]
    public async Task The_commit_is_read_from_a_detached_head()
    {
        box.Write(".git/HEAD", Head + "\n");
        Assert.Equal(Head, (string?)(await box.Call("cad.status"))["commit"]);
    }

    [Fact]
    public async Task The_commit_is_read_through_a_worktree_link_and_packed_refs()
    {
        box.Write(".git", "gitdir: shared/worktrees/copy\n");
        box.Write("shared/worktrees/copy/HEAD", "ref: refs/heads/host/copy\n");
        box.Write("shared/worktrees/copy/commondir", "../..\n");
        box.Write("shared/packed-refs", $"# pack-refs with: peeled\n{Other} refs/heads/host/other\n{Head} refs/heads/host/copy\n");
        Assert.Equal(Head, (string?)(await box.Call("cad.status"))["commit"]);
    }

    [Theory]
    [InlineData(Head, "PASS", "VERIFIED", null)]
    [InlineData(Other, "BLOCKED", "BLOCKED", "HEAD_MISMATCH")]
    [InlineData(null, "BLOCKED", "UNKNOWN", "EXPECTED_REVISION_NOT_BOUND")]
    public async Task Version_2_judges_the_expected_revision(string? expected, string status, string verification, string? code)
    {
        box.Write(".git/HEAD", Head + "\n");
        var answer = await box.Call("cad.status", V2(expected));
        Assert.Equal("autocad_mcp.cadctl.status.v2", (string?)answer["schema"]);
        Assert.Equal("PASS", (string?)answer["status"]);
        var anchor = answer["anchor"]!;
        Assert.Equal(status, (string?)anchor["status"]);
        Assert.Equal(verification, (string?)anchor["verification"]);
        Assert.Equal(code, (string?)anchor["reason_code"]);
        Assert.Equal(Head, (string?)anchor["observed_revision"]);
        Assert.Equal(expected, (string?)anchor["expected_revision"]);
        Assert.Equal(code is null ? 0 : 1, anchor["errors"]!.AsArray().Count);
    }

    [Fact]
    public async Task Version_2_tells_whether_a_file_was_changed_since_the_commit()
    {
        box.Write("kept.txt", "one");
        Git("init", "-q");
        Git("add", "-A");
        Git("-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", "one");
        box.Write("new.txt", "not added");
        Assert.False((bool)(await box.Call("cad.status", V2()))["anchor"]!["uncommitted_changes"]!);
        box.Write("kept.txt", "two");
        Assert.True((bool)(await box.Call("cad.status", V2()))["anchor"]!["uncommitted_changes"]!);
        foreach (var file in Directory.EnumerateFiles(box.Root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);

        void Git(params string[] words)
        {
            using var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", ["-C", box.Root, .. words]) { CreateNoWindow = true })!;
            git.WaitForExit();
            Assert.Equal(0, git.ExitCode);
        }
    }

    [Fact]
    public async Task Version_2_cannot_verify_without_a_git_folder()
    {
        var anchor = (await box.Call("cad.status", V2(Head)))["anchor"]!;
        Assert.Equal("UNKNOWN", (string?)anchor["verification"]);
        Assert.Equal("REVISION_NOT_OBSERVED", (string?)anchor["reason_code"]);
        Assert.Equal("UNKNOWN", (string?)anchor["uncommitted_changes"]);
    }

    [Fact]
    public async Task Version_2_separates_capability_from_what_was_not_run()
    {
        var answer = await box.Call("cad.status", V2());
        Assert.Equal(4, (int)answer["capability"]!["operation_registry"]!["operation_count"]!);
        Assert.Equal(20, (int)answer["capability"]!["mcp_surface"]!["tool_count"]!);
        Assert.Equal("NOT_RUN", (string?)answer["runtime_observation"]!["observation"]);
    }

    [Fact]
    public async Task A_whole_number_may_be_written_as_2_0() =>
        Assert.NotNull((await box.Call("cad.status", JsonNode.Parse("""{"schema_version":2.0}""")!.AsObject()))["capability"]);

    [Theory]
    [InlineData("""{"schema_version":1,"expected_revision":"1111111111111111111111111111111111111111"}""", "expected_revision is valid only when schema_version is 2")]
    [InlineData("""{"schema_version":3}""", "schema_version must be exactly 1 or 2")]
    [InlineData("""{"schema_version":2.5}""", "schema_version must be an integer")]
    public async Task A_contradicting_request_is_refused(string args, string message) =>
        Assert.Contains(message, await box.Refused("cad.status", JsonNode.Parse(args)!.AsObject()));
}
