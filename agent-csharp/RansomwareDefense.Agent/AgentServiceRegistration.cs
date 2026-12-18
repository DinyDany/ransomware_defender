using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Configuration;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Health;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Reporting;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent;

public static class AgentServiceRegistration
{
    public static IServiceCollection AddRansomwareDefenseAgentServices(
        this IServiceCollection services,
        IConfiguration configuration,
        ControllerSession? session = null)
    {
        var options = configuration.Get<AgentOptions>() ?? new AgentOptions();
        // The configuration binder appends to initialized lists. An explicit directory
        // list must replace the C# defaults, especially for isolated measurements.
        options.WatchDirectories = configuration.GetSection("WatchDirectories").Get<List<string>>()
            ?? options.WatchDirectories;
        options.MonitoringScope.ProtectedPaths = configuration.GetSection("MonitoringScope:ProtectedPaths").Get<List<string>>()
            ?? options.MonitoringScope.ProtectedPaths;
        var profileValidation = new ProfileValidator().Validate(options);
        if (session is not null)
        {
            session.Validate(options);
            services.AddSingleton(session);
            services.AddHostedService<ControllerStatusWriter>();
        }
        services.AddSingleton<IOptions<AgentOptions>>(Options.Create(options));
        services.AddSingleton(profileValidation);

        services.AddSingleton<JsonEventLogger>();
        services.AddSingleton<MonitoringRuntimeStatus>();
        services.AddSingleton<CsvFeatureLogger>();
        services.AddSingleton<FileActivityTrainingLogger>();
        services.AddSingleton<SlidingWindowAggregator>();
        services.AddSingleton(new ProcessEventWindowBuilder(schema: ProcessEventSchema.For(options.Model)));
        services.AddSingleton<ProcessEventMonitoringStatus>();
        services.AddSingleton<IProcessEventModelClient, ProcessEventModelClient>();
        services.AddSingleton<SilradProcessEventDetector>();
        services.AddSingleton<IAggregateEnforcementDispatcher, ImmediateAggregateEnforcementDispatcher>();
        services.AddSingleton<SilradProcessWindowAggregator>();
        services.AddSingleton<ProcessAttributionService>();
        services.AddSingleton<FeatureColumnProvider>();
        services.AddSingleton<SysmonFeatureMapper>();
        services.AddSingleton<SysmonEventFilter>();
        services.AddSingleton<MockModelScorer>();
        services.AddSingleton<FileActivityHeuristicScorer>();
        services.AddSingleton<FileActivityModelClient>();
        services.AddSingleton<ModelScorerStartupLogger>();
        services.AddSingleton<DetectionReportService>();
        services.AddSingleton<IHealthDependencyProbe, DefaultHealthDependencyProbe>();
        services.AddSingleton<HealthCheckService>();
        services.AddSingleton<ControlledProcessTerminator>();
        services.AddSingleton<IResponseEngine, DryRunResponseEngine>();
        services.AddSingleton<Alerts.AlertService>();
        if (options.Notifications.EnableConsoleNotifications)
        {
            services.AddSingleton<Alerts.IUserNotifier, Alerts.ConsoleUserNotifier>();
        }

        if (options.Notifications.EnableWindowsToastNotifications)
        {
            services.AddSingleton<Alerts.IUserNotifier, Alerts.WindowsToastNotifier>();
        }

        if (string.Equals(options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IModelScorer, RestModelScorer>();
        }
        else
        {
            services.AddSingleton<IModelScorer>(provider => provider.GetRequiredService<MockModelScorer>());
        }

        services.AddSingleton<ResponsePolicy>();
        services.AddSingleton<AlertService>();

        services.AddHostedService(provider => provider.GetRequiredService<ModelScorerStartupLogger>());
        services.AddHostedService(provider => provider.GetRequiredService<HealthCheckService>());
        services.AddHostedService(provider => provider.GetRequiredService<DetectionReportService>());
        services.Configure<HostOptions>(settings => settings.ShutdownTimeout = TimeSpan.FromSeconds(120));
        services.AddSingleton<ProcessMonitor>();
        services.AddHostedService(provider => provider.GetRequiredService<ProcessMonitor>());
        if (options.EnableFileActivityMonitor)
        {
            services.AddSingleton<WindowEvaluationService>();
            services.AddSingleton<FileActivityMonitor>();
            services.AddHostedService(provider => provider.GetRequiredService<WindowEvaluationService>());
            services.AddHostedService(provider => provider.GetRequiredService<FileActivityMonitor>());
        }

        if (options.EnableSysmonEventMonitor && OperatingSystem.IsWindows())
        {
            services.AddSingleton<SysmonEventMonitor>();
            services.AddHostedService(provider => OperatingSystem.IsWindows() ? provider.GetRequiredService<SysmonEventMonitor>() : throw new PlatformNotSupportedException());
        }

        services.AddHostedService<MeasurementShutdownService>();

        return services;
    }
}
