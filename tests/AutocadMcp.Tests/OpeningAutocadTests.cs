using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class OpeningAutocadTests(OpeningAutocadTests.Drawings drawings) : IClassFixture<OpeningAutocadTests.Drawings>
{
    [Theory]
    [MemberData(nameof(ReadingAutocadTests.Fixtures), MemberType = typeof(ReadingAutocadTests))]
    public async Task A_drawing_read_from_its_file_is_the_drawing_autocad_opens(string fixture) => Assert.Null(await drawings.Difference(fixture));

    public sealed class Drawings
    {
        const string WrittenOnOpening = "ACAD_CIP_PREVIOUS_PRODUCT_INFO";
        static readonly DateTime DayInSavedFields = new(2026, 12, 23, 12, 0, 0);
        readonly LiveEngine live = new(Math.Clamp(Environment.ProcessorCount / 4, 1, 6));
        readonly Dictionary<string, Task<string?>> compared;

        public Drawings()
        {
            foreach (var fixture in Directory.GetFiles(Repository.At("tests", "fixtures"), "*.dwg"))
            {
                var copy = Path.Combine(live.Folder, Path.GetFileName(fixture));
                FileCopy.ByReading(fixture, copy);
                File.SetLastWriteTime(copy, DayInSavedFields);
            }
            compared = ReadingAutocadTests.Fixtures.Select(row => row.Data).ToDictionary(fixture => fixture, Compare);
        }

        public Task<string?> Difference(string fixture) => compared[fixture];

        async Task<string?> Compare(string fixture)
        {
            var drawing = Path.Combine(live.Folder, fixture + ".dwg");
            return Trees.Difference(await Read(drawing, asDocument: true), await Read(drawing, asDocument: false));
        }

        async Task<JsonObject> Read(string drawing, bool asDocument)
        {
            var read = await live.Run(new Order(drawing, [LiveEngine.Make("inspect.database.graph")]) { AsDocument = asDocument });
            Assert.True(read["steps"]?[0]?["result"] is JsonObject, read.ToJsonString());
            var graph = read["steps"]![0]!["result"]!.AsObject();
            graph["database"]!.AsObject().Remove("extents_stored");
            graph.Remove("coverage");
            graph["xrecords"]!.AsArray().RemoveAll(record => (string?)record!["key"] == WrittenOnOpening);
            foreach (var dictionary in graph["dictionaries"]!.AsArray()) dictionary!["entries"]!.AsArray().RemoveAll(entry => (string?)entry!["key"] == WrittenOnOpening);
            return graph;
        }
    }
}
