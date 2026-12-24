using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class ExchangeTests
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    static string Line(string body) => $"{{\"jsonrpc\":\"2.0\",{body}}}\n";

    static readonly string Start = Line("""
        "id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}
        """.Trim()) + Line("\"method\":\"notifications/initialized\"");

    static async Task<JsonElement[]> Say(string text)
    {
        var said = new MemoryStream();
        var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        await Server.Serve(new Services(new Home(Path.GetTempPath()), new NoEngine()), input, said, Stop).WaitAsync(TimeSpan.FromSeconds(30), Stop);
        return [.. Encoding.UTF8.GetString(said.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonElement.Parse(l))];
    }

    [Fact]
    public async Task Every_request_is_answered_when_the_input_closes_at_once()
    {
        var calls = string.Concat(Enumerable.Range(2, 20).Select(i => Line($"\"id\":{i},\"method\":\"tools/call\",\"params\":{{\"name\":\"cad.query_entities\",\"arguments\":{{\"ir\":\"x\",\"sql\":\"select 1\"}}}}")));
        var said = await Say(Start + calls);
        Assert.Equal(Enumerable.Range(1, 21), said.Where(m => m.TryGetProperty("id", out _)).Select(m => m.GetProperty("id").GetInt32()).Order());
    }

    [Theory]
    [InlineData("\"요청 1\"")]
    [InlineData("\"a+b&c\"")]
    [InlineData("12")]
    public async Task The_server_ends_whatever_a_request_is_called(string id) =>
        Assert.Single(await Say(Start + Line($"\"id\":{id},\"method\":\"ping\"")), m => m.TryGetProperty("id", out var said) && JsonElement.DeepEquals(said, JsonElement.Parse(id)));

    [Theory]
    [InlineData("1.5")]
    [InlineData("null")]
    [InlineData("\"\\ud800\"")]
    public async Task An_id_no_answer_can_carry_does_not_hold_the_server_open(string id) =>
        Assert.Single(await Say(Start + Line($"\"id\":{id},\"method\":\"ping\"")), m => m.TryGetProperty("id", out _));

    [Fact]
    public async Task A_request_the_client_cancelled_does_not_hold_the_server_open()
    {
        var input = new Pipe();
        var never = new Exchange();
        var requests = never.Requests(input.Reader.AsStream());
        await input.Writer.WriteAsync(Encoding.UTF8.GetBytes(Line("\"id\":7,\"method\":\"tools/call\"")), Stop);
        var buffer = new byte[4096];
        Assert.NotEqual(0, await requests.ReadAsync(buffer, Stop));
        await input.Writer.WriteAsync(Encoding.UTF8.GetBytes(Line("\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":7}")), Stop);
        Assert.NotEqual(0, await requests.ReadAsync(buffer, Stop));
        await input.Writer.CompleteAsync();
        Assert.Equal(0, await requests.ReadAsync(buffer, Stop).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Stop));
    }

    [Fact]
    public async Task The_end_of_the_input_waits_for_the_last_answer()
    {
        var input = new MemoryStream(Encoding.UTF8.GetBytes(Line("\"id\":\"a\",\"method\":\"tools/call\"")));
        var exchange = new Exchange();
        var requests = exchange.Requests(input);
        var buffer = new byte[4096];
        Assert.NotEqual(0, await requests.ReadAsync(buffer, Stop));
        var end = requests.ReadAsync(buffer, Stop).AsTask();
        await Task.Delay(50, Stop);
        Assert.False(end.IsCompleted);
        await exchange.Answers(new MemoryStream()).WriteAsync(Encoding.UTF8.GetBytes(Line("\"id\":\"a\",\"result\":{}")), Stop);
        Assert.Equal(0, await end.WaitAsync(TimeSpan.FromSeconds(10), Stop));
    }
}
