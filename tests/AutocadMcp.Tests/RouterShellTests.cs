using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class RouterShellTests
{
    static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    static async Task<(int Code, string Output, string Errors)> Run(string shell, params string[] args)
    {
        var start = new ProcessStartInfo(shell, args) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        start.Environment["AUTOCAD_MCP_EXE"] = Path.Combine(AppContext.BaseDirectory, "autocad-mcp.exe");
        start.Environment["AUTOCAD_MCP_HOME"] = Root();
        Process process;
        try { process = Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception) { Assert.Skip($"{shell} is not installed"); throw; }
        using (process)
        {
            var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (process.ExitCode, await output, await errors);
        }
    }

    static string Script => Path.Combine(Root(), "tools", "autocad-router.ps1");

    [Theory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public async Task The_old_script_passes_every_argument_on(string shell)
    {
        var (code, output, errors) = await Run(shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Script, "-Action", "explain", "-Operation", @"벽 하나\");
        Assert.True(code == 0, errors);
        Assert.Equal(("NOT_FOUND", @"벽 하나\"), ((string)Json.ParseObject(output)["status"]!, (string)Json.ParseObject(output)["operation"]!));
    }

    [Theory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public async Task A_script_that_calls_it_can_splat_and_read_the_exit_code(string shell)
    {
        var (code, output, _) = await Run(shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
            $"$p = @{{ Action = 'explain'; Operation = 'no.such' }}; $told = & '{Script}' @p | Out-String | ConvertFrom-Json; $told.status; & '{Script}' -Action dance 2>$null; exit $LASTEXITCODE");
        Assert.Equal((1, "NOT_FOUND"), (code, output.Trim()));
    }

    [Theory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public async Task A_refusal_goes_to_the_error_stream_with_exit_code_1(string shell)
    {
        var (code, output, errors) = await Run(shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Script, "-Action", "dance");
        Assert.Equal((1, ""), (code, output));
        Assert.Contains("status,select,run,explain,run-native-batch,run-native-write-batch", errors);
    }
}
