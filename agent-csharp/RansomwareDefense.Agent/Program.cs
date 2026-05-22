using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RansomwareDefense.Agent;

var host = Host.CreateDefaultBuilder(args)
    .ConfigureAppConfiguration((context, configuration) =>
    {
        configuration.AddJsonFile(
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
            optional: true,
            reloadOnChange: true);
        var builtConfiguration = configuration.Build();
        var profile = builtConfiguration["Profile"] ?? "DemoSafe";
        configuration.AddJsonFile(
            Path.Combine(AppContext.BaseDirectory, $"appsettings.{profile}.json"),
            optional: true,
            reloadOnChange: true);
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
        services.AddRansomwareDefenseAgentServices(context.Configuration);
    })
    .Build();

await host.RunAsync();
