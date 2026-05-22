using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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
        IConfiguration configuration)
    {
        var options = configuration.Get<AgentOptions>() ?? new AgentOptions();
        var profileValidation = new ProfileValidator().Validate(options);
        services.AddSingleton<IOptions<AgentOptions>>(Options.Create(options));
        services.AddSingleton(profileValidation);

        services.AddSingleton<JsonEventLogger>();
        services.AddSingleton<CsvFeatureLogger>();
        services.AddSingleton<FileActivityTrainingLogger>();
        services.AddSingleton<SlidingWindowAggregator>();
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
        services.AddHostedService<ProcessMonitor>();
        if (options.EnableFileActivityMonitor)
        {
            services.AddHostedService<FileActivityMonitor>();
            services.AddHostedService<WindowEvaluationService>();
        }

        if (options.EnableSysmonEventMonitor && OperatingSystem.IsWindows())
        {
            services.AddHostedService<SysmonEventMonitor>();
        }

        return services;
    }
}
