using System.Diagnostics;
using System.Text.RegularExpressions;
using AutocadMcp.Compare;
using AutocadMcp.Host;

const string Usage = "usage: [followers|pump] [--old <folder>] [--new <folder>] [--family <name>]... [--op <regex>]... [--jobs 4] [--show 6] [--document|--window] [--mix <seed>] [--work <folder>]";

var given = new[] { "--old", "--new", "--family", "--op", "--jobs", "--show", "--work", "--mix" }.ToDictionary(name => name, _ => new List<string>());
var (verb, usual) = ("cases", Mode.Beside);
for (var i = 0; i < args.Length; i++)
    if (args[i] is "followers" or "pump") verb = args[i];
    else if (args[i] == "--document") usual = Mode.Alone;
    else if (args[i] == "--window") usual = Mode.Window;
    else if (given.TryGetValue(args[i], out var values) && i + 1 < args.Length) values.Add(args[++i]);
    else
    {
        Console.Error.WriteLine($"unknown argument {args[i]}\n{Usage}");
        return 2;
    }
string? One(string name) => given[name].LastOrDefault();

var home = Home.Find();
var runner = new Runner(home.Root, One("--work") ?? Path.Combine(home.Local, "compare"), Math.Clamp(int.Parse(One("--jobs") ?? "4"), 1, 6));
var newEngine = One("--new") ?? Built();
var show = int.Parse(One("--show") ?? "6");
return verb switch
{
    "followers" => await Followers.Run(runner, newEngine),
    "pump" => await Pump.Run(runner, One("--old") ?? Committed(), newEngine, show),
    _ => await Comparison.Run(runner, One("--old") ?? Committed(), newEngine, given["--family"],
        [.. given["--op"].Select(pattern => new Regex($"^(?:{pattern})$"))], usual, One("--mix") is { } seed ? int.Parse(seed) : null, show)
};

string Built()
{
    using var build = Process.Start("dotnet", ["build", Path.Combine(home.Root, "src", "AutocadMcp.Engine.Ui"), "-c", "Release", "-v", "q", "-nologo"]);
    build.WaitForExit();
    return build.ExitCode == 0 ? Path.Combine(home.Root, "src", "AutocadMcp.Engine", "bin") : throw new InvalidOperationException($"the engine of these sources did not build, exit {build.ExitCode}");
}

string Committed()
{
    const string Released = "prebuilt/2027";
    var folder = Directory.CreateDirectory($"{runner.Work}/committed").FullName;
    var files = System.Text.Encoding.UTF8.GetString(Git("ls-tree", "--name-only", "HEAD", $"{Released}/")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    if (!files.Contains($"{Released}/AutocadMcp.Engine.dll")) throw new FileNotFoundException($"HEAD has no engine in {Released}; pass --old <folder>");
    foreach (var file in files) File.WriteAllBytes(Path.Combine(folder, Path.GetFileName(file)), Git("cat-file", "blob", $"HEAD:{file}"));
    return folder;
}

byte[] Git(params string[] command)
{
    using var git = Process.Start(new ProcessStartInfo("git", ["-C", home.Root, .. command]) { RedirectStandardOutput = true })!;
    using var output = new MemoryStream();
    git.StandardOutput.BaseStream.CopyTo(output);
    git.WaitForExit();
    return git.ExitCode == 0 ? output.ToArray() : throw new InvalidOperationException($"git {string.Join(' ', command)} ended with {git.ExitCode}");
}
