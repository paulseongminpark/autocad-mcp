using System.Text;
using AutocadMcp.Host;

Console.OutputEncoding = Console.InputEncoding = new UTF8Encoding(false);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var home = Home.Find();
var services = new Services(home, new Consoles(home));
try
{
    if (args is not ["serve"]) return await CommandLine.Run(args, services, Console.Out, Console.Error, stop.Token);
    await Server.Serve(services, Console.OpenStandardInput(), Console.OpenStandardOutput(), stop.Token);
    return 0;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
