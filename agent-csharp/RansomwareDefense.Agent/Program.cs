using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RansomwareDefense.Agent;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Reporting;

if (args.Length > 0 && args[0] == "--silrad-replay")
{
    if (args.Length != 2) throw new ArgumentException("Expected a SILRAD replay input file.");
    await SilradReplay.RunAsync(args[1]);
    return;
}

if (args.Length == 3 && args[0] == "--rebuild-reports")
{
    await MeasurementReportReplay.RebuildAsync(args[1], args[2]);
    return;
}

var session = args.FirstOrDefault() == "--controller-session" ? ControllerSession.Parse(args) : null;
var host = Host.CreateDefaultBuilder(session is null ? args : [])
    .ConfigureAppConfiguration((context, configuration) =>
    {
        // A controller start has a fixed profile for the lifetime of this process.
        if (session is not null) configuration.Sources.Clear();
        configuration.AddJsonFile(
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
            optional: session is null,
            reloadOnChange: session is null);
        var profile = session?.Profile ?? configuration.Build()["Profile"] ?? "DemoSafe";
        configuration.AddJsonFile(
            Path.Combine(AppContext.BaseDirectory, $"appsettings.{profile}.json"),
            optional: session is null,
            reloadOnChange: session is null);
    })
    .ConfigureLogging(logging =>
    {
        logging.ClearProviders();
        logging.AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "HH:mm:ss ";
        });
        logging.AddDebug();
    })
    .ConfigureServices((context, services) =>
    {
        services.AddRansomwareDefenseAgentServices(context.Configuration, session);
    })
    .Build();

await host.RunAsync();
