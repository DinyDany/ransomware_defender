using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class FileActivityTrainingLoggerTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        $"rd-training-logger-{Guid.NewGuid():N}");

    [Fact]
    public async Task WriteAsync_UsesUnknownContext_WhenScenarioContextIsMissing()
    {
        var trainingPath = Path.Combine(_tempDirectory, "training.csv");
        var logger = CreateLogger(trainingPath, null, Path.Combine(_tempDirectory, "missing-context.json"));

        await logger.WriteAsync(
            new FeatureVector { total_events = 3, changed_count = 3, estimated_write_intensity = 0.6 },
            new ModelScore(0.1, "File activity remains within benign heuristic thresholds.", "allow", "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Allow, true, "Allow"));

        var lines = await File.ReadAllLinesAsync(trainingPath);

        Assert.Equal(2, lines.Length);
        Assert.Contains(",unknown,unknown,unknown,,unknown,", lines[1]);
    }

    [Fact]
    public async Task WriteAsync_LabelsBenignScenarioFromContext()
    {
        var trainingPath = Path.Combine(_tempDirectory, "training.csv");
        var contextPath = Path.Combine(_tempDirectory, "current_scenario_context.json");
        Directory.CreateDirectory(_tempDirectory);
        await File.WriteAllTextAsync(
            contextPath,
            """
            {
              "run_id": "run-benign",
              "scenario": "benign-project-build",
              "scenario_type": "benign",
              "label": 0,
              "expected_result": "allow_or_warn",
              "started_at": "2026-05-08T00:00:00Z",
              "target_directory": "C:\\RansomwareDefenseTest"
            }
            """);
        var logger = CreateLogger(trainingPath, null, contextPath);

        await logger.WriteAsync(
            new FeatureVector
            {
                window_start = DateTimeOffset.Parse("2026-05-08T00:00:00Z"),
                window_end = DateTimeOffset.Parse("2026-05-08T00:00:05Z"),
                created_count = 5,
                changed_count = 10,
                total_events = 15,
                unique_extension_count = 2,
                unique_directory_count = 3,
                estimated_write_intensity = 3,
                process_count_started = 1
            },
            new ModelScore(0.65, "Elevated file activity volume or write intensity; review recommended.", "warn", "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Warn, true, "Warn"));

        var csv = await File.ReadAllTextAsync(trainingPath);

        Assert.Contains("run-benign,benign-project-build,benign,0,allow_or_warn", csv);
        Assert.Contains(",5,10,0,0,15,2,3,3,1,warn,", csv);
    }

    [Fact]
    public async Task WriteAsync_LabelsSuspiciousScenarioFromContext()
    {
        var trainingPath = Path.Combine(_tempDirectory, "training.csv");
        var contextPath = Path.Combine(_tempDirectory, "current_scenario_context.json");
        Directory.CreateDirectory(_tempDirectory);
        await File.WriteAllTextAsync(
            contextPath,
            """
            {
              "run_id": "run-suspicious",
              "scenario": "suspicious-rename",
              "scenario_type": "suspicious",
              "label": 1,
              "expected_result": "warn_or_block",
              "started_at": "2026-05-08T00:00:00Z",
              "target_directory": "C:\\RansomwareDefenseTest"
            }
            """);
        var logger = CreateLogger(trainingPath, null, contextPath);

        await logger.WriteAsync(
            new FeatureVector
            {
                window_start = DateTimeOffset.Parse("2026-05-08T00:00:00Z"),
                window_end = DateTimeOffset.Parse("2026-05-08T00:00:05Z"),
                renamed_count = 80,
                total_events = 160,
                estimated_write_intensity = 32
            },
            new ModelScore(0.95, "Mass rename activity crossed the block threshold.", "block", "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Block, true, "DryRun"));

        var csv = await File.ReadAllTextAsync(trainingPath);

        Assert.Contains("run-suspicious,suspicious-rename,suspicious,1,warn_or_block", csv);
        Assert.Contains("mass_rename", csv);
    }

    [Fact]
    public async Task WriteAsync_LabelsControlledEncryptionScenarioWithEncryptionFeatures()
    {
        var trainingPath = Path.Combine(_tempDirectory, "training.csv");
        var contextPath = Path.Combine(_tempDirectory, "current_scenario_context.json");
        Directory.CreateDirectory(_tempDirectory);
        await File.WriteAllTextAsync(
            contextPath,
            """
            {
              "run_id": "run-encryption",
              "scenario": "controlled-real-encryption",
              "scenario_type": "suspicious",
              "label": 1,
              "expected_result": "warn_or_block",
              "started_at": "2026-05-08T00:00:00Z",
              "target_directory": "C:\\RansomwareDefenseTest"
            }
            """);
        var logger = CreateLogger(trainingPath, null, contextPath);

        await logger.WriteAsync(
            new FeatureVector
            {
                window_start = DateTimeOffset.Parse("2026-05-08T00:00:00Z"),
                window_end = DateTimeOffset.Parse("2026-05-08T00:00:05Z"),
                renamed_count = 80,
                total_events = 160,
                estimated_write_intensity = 32,
                ContextAnalysis = new FileActivityContextAnalysis
                {
                    EncryptedExtensionCount = 80,
                    ExtensionChangeCount = 80,
                    CreatedEncryptedFileCount = 0,
                    OriginalToEncryptedRenameCount = 80,
                    HighEntropyWriteIndicator = 1
                }
            },
            new ModelScore(0.97, "Controlled encryption-like file activity crossed the block threshold.", "block", "FILE_ACTIVITY_HEURISTIC", HeuristicCategory: "encryption_like_activity"),
            new ResponsePolicyResult(ResponseDecision.Block, true, "Would block controlled encryption-like activity."));

        var csv = await File.ReadAllTextAsync(trainingPath);

        Assert.Contains("run-encryption,controlled-real-encryption,suspicious,1,warn_or_block", csv);
        Assert.Contains(",DemoSafe,true,80,80,0,80,1", csv);
    }


    [Fact]
    public async Task WriteAsync_WritesHoldoutCsv_WhenModeIsHoldout()
    {
        var trainingPath = Path.Combine(_tempDirectory, "training.csv");
        var holdoutPath = Path.Combine(_tempDirectory, "holdout.csv");
        var logger = CreateLogger(trainingPath, holdoutPath, Path.Combine(_tempDirectory, "missing-context.json"), "Holdout");

        await logger.WriteAsync(
            new FeatureVector { total_events = 3, changed_count = 3, estimated_write_intensity = 0.6 },
            new ModelScore(0.1, "File activity remains within benign heuristic thresholds.", "allow", "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Allow, true, "Allow"));

        Assert.False(File.Exists(trainingPath));
        Assert.True(File.Exists(holdoutPath));
    }

    [Fact]
    public async Task WriteAsync_SkipsWrites_WhenModeIsDisabled()
    {
        var trainingPath = Path.Combine(_tempDirectory, "training.csv");
        var holdoutPath = Path.Combine(_tempDirectory, "holdout.csv");
        var logger = CreateLogger(trainingPath, holdoutPath, Path.Combine(_tempDirectory, "missing-context.json"), "Disabled");

        await logger.WriteAsync(
            new FeatureVector { total_events = 3, changed_count = 3, estimated_write_intensity = 0.6 },
            new ModelScore(0.1, "File activity remains within benign heuristic thresholds.", "allow", "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Allow, true, "Allow"));

        Assert.False(File.Exists(trainingPath));
        Assert.False(File.Exists(holdoutPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static FileActivityTrainingLogger CreateLogger(
        string trainingPath,
        string? holdoutPath,
        string contextPath,
        string mode = "Training")
    {
        return new FileActivityTrainingLogger(Options.Create(new AgentOptions
        {
            TrainingData = new TrainingDataOptions
            {
                Mode = mode,
                TrainingCsvPath = trainingPath,
                HoldoutCsvPath = holdoutPath ?? trainingPath
            },
            ScenarioContextPath = contextPath,
            Profile = "DemoSafe"
        }));
    }
}
