using System.Diagnostics;
using System.Text;

namespace AutocadMcp.Host;

public sealed record Finished(int ExitCode, string Output, string Errors);

public static class Programs
{
    public static string? Find(string name, params string?[] first)
    {
        if (Path.IsPathRooted(name)) return File.Exists(name) ? name : null;
        var file = Path.HasExtension(name) ? name : name + ".exe";
        return first.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.Combine(folder!.Trim('"'), file))
            .FirstOrDefault(path => new FileInfo(path) is { Exists: true, Length: > 0 });
    }

    public static async Task<Finished> Run(string program, IEnumerable<string> arguments, TimeSpan limit, CancellationToken stop)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        (start.Environment["PYTHONUTF8"], start.Environment["PYTHONIOENCODING"]) = ("1", "utf-8");
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(limit);
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await process.WaitForExitAsync(clock.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            stop.ThrowIfCancellationRequested();
            return new(-2, await output, $"{await errors}\nstopped after {limit.TotalSeconds:0} s");
        }
        return new(process.ExitCode, await output, await errors);
    }
}
