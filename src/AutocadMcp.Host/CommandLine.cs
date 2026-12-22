using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class CommandLine
{
    public static async Task<int> Run(string[] args, Services services, TextWriter output, TextWriter errors, CancellationToken stop)
    {
        if (Help.For(args) is { } help) { output.WriteLine(help); return 0; }
        if (args is ["router", .. var asked]) return await Router.Run(asked, services, output, errors, stop);
        if (args is ["call", var name, .. var payload])
        {
            JsonObject sent;
            try { sent = Payload(payload); }
            catch (Exception e) when (e is BadCall or JsonException or IOException or UnauthorizedAccessException) { return Fail(name, e, output); }
            return await Print(name, sent, services, output, stop);
        }
        var verb = Verbs.All.Where(v => v.Name.Split(' ') is var words && args.Length >= words.Length && words.SequenceEqual(args[..words.Length])).MaxBy(v => v.Name.Length);
        if (verb is null)
        {
            var problem = args.Length == 0 ? "the following arguments are required: command" : $"unknown command: {string.Join(' ', args.Take(2))}";
            errors.WriteLine($"{Help.Everything()}\nautocad-mcp: error: {problem}");
            return 2;
        }
        var rest = args[verb.Name.Split(' ').Length..];
        JsonObject given;
        try { given = rest is ["-"] or [['@', ..]] ? Payload(rest) : Read(verb, rest); }
        catch (BadCall e) { errors.WriteLine($"{verb.Usage}\nautocad-mcp {verb.Name}: error: {e.Message}"); return 2; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return Fail(verb.Name, e, output); }
        return await Print(verb.Tool, given, services, output, stop, verb);
    }

    static async Task<int> Print(string name, JsonObject given, Services services, TextWriter output, CancellationToken stop, Verb? verb = null)
    {
        var tool = Tools.Find(name);
        try
        {
            if (tool is null) throw new BadCall($"unknown tool: {name}");
            var answer = verb?.Before?.Invoke(given);
            if (answer is null)
            {
                answer = await tool.Answer(given, services, stop);
                if (verb?.After is { } shape) answer = shape(answer);
            }
            output.WriteLine(answer.ToJsonString(Json.Pretty));
            return (string?)answer["status"] == "error" ? 1 : 0;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return Fail(verb?.Name ?? name, e, output); }
    }

    static int Fail(string command, Exception e, TextWriter output)
    {
        output.WriteLine(new JsonObject { ["schema"] = Names.Of("cadctl.error.v1"), ["status"] = "error", ["command"] = command.Split(' ')[0], ["reason"] = $"{e.GetType().Name}: {e.Message}" }.ToJsonString(Json.Pretty));
        return 1;
    }

    static JsonObject Payload(string[] rest) => rest switch
    {
        [] => [],
        ["-"] => Json.ParseObject(Console.In.ReadToEnd().TrimStart('\uFEFF')),
        [['@', .. var file]] => Json.ReadObject(file),
        [var text] => Typed(text),
        _ => throw new BadCall("call takes a tool name and one JSON object, @file or -")
    };

    static JsonObject Typed(string text)
    {
        try { return Json.ParseObject(text); }
        catch (JsonException e) { throw new BadCall($"{e.Message} Some shells take the double quotes out of an argument; write the JSON to a file and pass @file, or pass - and send it on standard input."); }
    }

    static JsonObject Read(Verb verb, string[] args)
    {
        var given = new JsonObject();
        var seen = new HashSet<Option>();
        for (var i = 0; i < args.Length; i++)
        {
            var (flag, inline) = args[i].StartsWith("--") && args[i].IndexOf('=') is > 0 and var at ? (args[i][..at], args[i][(at + 1)..]) : (args[i], null);
            var option = (flag.StartsWith("--") ? Named(verb, flag) : Array.Find(verb.Options, o => o.Take is Take.Position && !seen.Contains(o))) ?? throw new BadCall($"unrecognized arguments: {args[i]}");
            seen.Add(option);
            if (option.Take is Take.Switch) { if (option.Arg.Length > 0) given[option.Arg] = true; continue; }
            var text = option.Take is Take.Position ? args[i] : inline ?? (++i < args.Length ? args[i] : throw new BadCall($"argument {flag}: expected one argument"));
            if (option.OneOf is not null && !option.OneOf.Contains(text)) throw new BadCall($"argument {flag}: invalid choice: '{text}' (choose from {string.Join(", ", option.OneOf)})");
            given[option.Arg] = Value(verb, option, text);
        }
        var missing = verb.Options.Where(o => o.Required && !seen.Contains(o)).Select(o => o.Flag).ToArray();
        return missing.Length == 0 ? given : throw new BadCall($"the following arguments are required: {string.Join(", ", missing)}");
    }

    static Option? Named(Verb verb, string flag)
    {
        if (Array.Find(verb.Options, o => o.Flag == flag) is { } whole) return whole;
        var begun = flag.Length > 2 ? Array.FindAll(verb.Options, o => o.Flag.StartsWith(flag, StringComparison.Ordinal)) : [];
        return begun.Length < 2 ? begun.FirstOrDefault() : throw new BadCall($"ambiguous option: {flag} could match {string.Join(", ", begun.Select(o => o.Flag))}");
    }

    static JsonNode? Value(Verb verb, Option option, string text) => option.Take switch
    {
        Take.Json => Json.Parse(text),
        Take.JsonFile => Json.Parse(File.ReadAllText(text)),
        _ => Tools.Find(verb.Tool)!.Args.FirstOrDefault(a => a.Name == option.Arg)?.Kind switch
        {
            Kind.Whole => int.TryParse(text, out var n) ? n : throw new BadCall($"argument {option.Flag}: invalid int value: '{text}'"),
            Kind.Texts => new JsonArray([.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => JsonValue.Create(t))]),
            _ => text
        }
    };
}
