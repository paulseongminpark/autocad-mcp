using System.Text;
using AutocadMcp.Host;

Console.OutputEncoding = Console.InputEncoding = new UTF8Encoding(false);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var home = Home.Find();
var services = new Services(home, new Consoles(home));
if (args is ["serve"])
{
    await Server.Serve(services, Console.OpenStandardInput(), Console.OpenStandardOutput(), stop.Token);
    return 0;
}
if (args is ["router", .. var rest]) return await Router.Run(rest, services, Console.Out, Console.Error, stop.Token);
return await CommandLine.Run(args, services, Console.Out, Console.Error, stop.Token);
