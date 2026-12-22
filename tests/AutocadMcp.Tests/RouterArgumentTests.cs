using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class RouterArgumentTests
{
    static readonly string[] Names =
    [
        "Action", "Intent", "Route", "InputPath", "InputPath2", "Out", "Script", "JobPath", "ExtractMode", "WriteMode", "HostMode", "Operation",
        "OpListPath", "JobListPath", "BatchTimeoutMs", "ScriptTimeoutMs", "RouterHome", "ConfigPath", "PythonExe"
    ];

    [Fact]
    public void Nothing_given_means_the_old_defaults()
    {
        var asked = new RouterArguments([]);
        Assert.Equal(("status", "auto", "truth_chain", "read", "auto"), (asked.Action, asked.Intent, asked.ExtractMode, asked.WriteMode, asked.HostMode));
        Assert.Null(asked.BatchLimit);
        Assert.Equal(TimeSpan.FromMinutes(2), asked.ScriptLimit);
        Assert.All([asked.Route, asked.InputPath, asked.InputPath2, asked.Out, asked.Script, asked.JobPath, asked.Operation, asked.OpListPath, asked.JobListPath, asked.RouterHome, asked.ConfigPath, asked.PythonExe], Assert.Empty);
    }

    [Fact]
    public void Every_name_is_taken()
    {
        string[] values = ["run", "dwg", "r", "a b.dwg", "2.dwg", "out", "s.scr", "j.json", "summary", "write_copy", "coreconsole", "inspect.layers", "ops.json", "jobs.json", "7", "8", "home", "c.json", "py.exe"];
        var asked = new RouterArguments([.. Names.Zip(values, (n, v) => (string[])["-" + n, v]).SelectMany(p => p)]);
        Assert.Equal<string[]>(values,
        [
            asked.Action, asked.Intent, asked.Route, asked.InputPath, asked.InputPath2, asked.Out, asked.Script, asked.JobPath, asked.ExtractMode, asked.WriteMode, asked.HostMode, asked.Operation,
            asked.OpListPath, asked.JobListPath, $"{asked.BatchLimit!.Value.TotalMilliseconds}", $"{asked.ScriptLimit.TotalMilliseconds}", asked.RouterHome, asked.ConfigPath, asked.PythonExe
        ]);
    }

    [Theory]
    [InlineData("run", "-action", "RUN")]
    [InlineData("run", "-Action:run")]
    [InlineData("run", "-Action:", "run")]
    [InlineData("run", "-A", "run")]
    [InlineData("run", "run")]
    [InlineData("select", "-Intent", "-Action", "select")]
    public void Powershell_ways_to_write_an_argument_work(string action, params string[] args) => Assert.Equal(action, new RouterArguments(args).Action);

    [Theory]
    [InlineData("live_autocad", "live_edit")]
    [InlineData("active_document", "live_edit")]
    [InlineData("write_original", "write_original")]
    [InlineData("dwg", "read")]
    public void The_intent_chooses_the_write_mode(string intent, string mode)
    {
        Assert.Equal(mode, new RouterArguments(["-Intent", intent]).WriteMode);
        Assert.Equal("write_copy", new RouterArguments(["-Intent", intent, "-WriteMode", "write_copy"]).WriteMode);
    }

    [Theory]
    [InlineData("does not belong to the set \"status,select,run,explain,run-native-batch,run-native-write-batch\"", "-Action", "dance")]
    [InlineData("does not belong to the set \"summary,geometry_native,objectdbx,truth_chain\"", "-ExtractMode", "guess")]
    [InlineData("parameter 'HostMode'", "-HostMode", "")]
    [InlineData("is not a whole number", "-ScriptTimeoutMs", "soon")]
    [InlineData("matches parameter name 'Nope'", "-Nope", "1")]
    [InlineData("'Input' is ambiguous. Possible matches: -InputPath, -InputPath2.", "-Input", "a")]
    [InlineData("specified more than once", "-Route", "a", "-Route", "b")]
    public void A_wrong_argument_is_refused(string because, params string[] args) =>
        Assert.Contains(because, Assert.Throws<RouterRefusal>(() => new RouterArguments(args)).Message);
}
