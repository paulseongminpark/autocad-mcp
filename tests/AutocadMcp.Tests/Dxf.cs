namespace AutocadMcp.Tests;

static class Dxf
{
    public static Dictionary<string, (string Code, string Value)[]> Records(string path)
    {
        var pairs = File.ReadLines(path).Select(line => line.Trim()).Chunk(2).Where(pair => pair.Length == 2).Select(pair => (Code: pair[0], Value: pair[1])).ToArray();
        var starts = pairs.Index().Where(pair => pair.Item.Code == "0").Select(pair => pair.Index).Append(pairs.Length).ToArray();
        return starts.Zip(starts.Skip(1), (from, to) => pairs[from..to]).Where(record => record.Any(IsHandle)).DistinctBy(Handle).ToDictionary(Handle);

        static bool IsHandle((string Code, string Value) pair) => pair.Code is "5" or "105";
        static string Handle((string Code, string Value)[] record) => record.First(IsHandle).Value;
    }

    public static int ForgetInstances(string from, string to)
    {
        var lines = File.ReadAllLines(from);
        var classes = false;
        var forgotten = 0;
        for (var i = 0; i + 1 < lines.Length; i += 2)
            switch (lines[i].Trim(), lines[i + 1].Trim())
            {
                case ("2", "CLASSES"): classes = true; break;
                case ("0", "ENDSEC"): classes = false; break;
                case ("91", not "0") when classes: (lines[i + 1], forgotten) = ("0", forgotten + 1); break;
            }
        File.WriteAllLines(to, lines);
        return forgotten;
    }

    public static string[] Within(this (string Code, string Value)[] record, string group) =>
        [.. record.SkipWhile(pair => pair != ("102", $"{{{group}")).Skip(1).TakeWhile(pair => pair.Code != "102").Select(pair => pair.Value)];
}
