using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Configuration;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Response;
using RansomwareDefense.Agent.Reporting;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ProcessEventModelTests
{
    private static AgentOptions OptionsFor(string mode = "MlAdvisory") => new()
    {
        Model = { Mode = "REST", InputRepresentation = ProcessEventSchema.Representation,
            RestEndpoint = "http://127.0.0.1:8000/predict-process-events" },
        SilradModel = { DecisionMode = mode }
    };

    private static SysmonEventRecord Event(int code, string guid = "guid-a", int pid = 1234) => new()
    {
        EventCode = code, ProcessGuid = guid, ProcessId = pid, Image = @"C:\Lab\worker.exe", UtcTime = DateTimeOffset.UtcNow
    };

    [Fact]
    public void Features_MatchSharedPythonGoldenFixture()
    {
        using var stream = typeof(ProcessEventModelTests).Assembly.GetManifestResourceStream("silrad_process_events_golden.json")!;
        using var fixture = JsonDocument.Parse(stream);
        Assert.Equal(fixture.RootElement.GetProperty("schema_hash").GetString(), ProcessEventSchema.Default.Hash);
        var codes = fixture.RootElement.GetProperty("events").EnumerateArray().Select(value => value.GetInt32()).ToArray();
        var actual = ProcessEventSchema.Default.BuildFeatures(codes);
        foreach (var feature in fixture.RootElement.GetProperty("features").EnumerateObject())
            Assert.Equal(feature.Value.GetDouble(), actual[feature.Name]);
        Assert.Equal(22, actual.Count);
    }

    [Fact]
    public void SequenceSchema_MatchesPythonAndKeepsLast128RawEvents()
    {
        using var stream = typeof(ProcessEventModelTests).Assembly.GetManifestResourceStream("silrad_process_sequence_golden.json")!;
        using var fixture = JsonDocument.Parse(stream);
        Assert.Equal(fixture.RootElement.GetProperty("schema_hash").GetString(), ProcessEventSchema.Sequence.Hash);
        Assert.Equal(188, ProcessEventSchema.Sequence.FeatureColumns.Count);
        var builder = new ProcessEventWindowBuilder(schema: ProcessEventSchema.Sequence);
        ProcessEventSnapshot? last = null;
        var codes = Enumerable.Repeat(11, 64).Concat(Enumerable.Repeat(23, 72)).ToArray();
        foreach (var code in codes)
            last = builder.Observe(Event(code), DateTimeOffset.UtcNow) ?? last;
        Assert.Equal(codes.TakeLast(128), last!.Events!);
        Assert.Empty(last.Features); // Python is the single feature extractor for v2.
    }

    [Fact]
    public async Task SequenceClient_TransmitsRawCodesAndRequiresTheReturnedFeatureContract()
    {
        var options = OptionsFor();
        options.Model.InputRepresentation = ProcessEventSchema.SequenceRepresentation;
        using var http = new HttpClient(new SequenceHandler());
        var client = new ProcessEventModelClient(Options.Create(options), http);
        var result = await client.PredictAsync(new Dictionary<string, double>(), CancellationToken.None,
            [1, 7, 7, 11, 11, 11, 23, 13]);
        Assert.True(result.Available, result.Error);
        Assert.Equal(188, result.Features!.Count);
    }

    [Fact]
    public void Windows_AreIsolatedByGuidEvenWhenPidIsReused()
    {
        var builder = new ProcessEventWindowBuilder();
        for (var i = 0; i < 7; i++) Assert.Null(builder.Observe(Event(11), DateTimeOffset.UtcNow));
        Assert.Null(builder.Observe(Event(23, "guid-b"), DateTimeOffset.UtcNow));
        var snapshot = builder.Observe(Event(11), DateTimeOffset.UtcNow)!;
        Assert.Equal(8, snapshot.Features["event_11_count"]);
        Assert.Equal(0, snapshot.Features["event_23_count"]);
    }

    [Fact]
    public void Windows_UseLast32EventsAndEvaluateEvery8Events()
    {
        var builder = new ProcessEventWindowBuilder();
        var snapshots = new List<ProcessEventSnapshot>();
        var codes = new[] { 1, 7, 7, 11, 11, 11, 23, 13 }.Concat(Enumerable.Repeat(11, 16)).Concat(Enumerable.Repeat(23, 16));
        foreach (var code in codes)
            if (builder.Observe(Event(code), DateTimeOffset.UtcNow) is { } snapshot) snapshots.Add(snapshot);
        Assert.Equal(5, snapshots.Count);
        Assert.Equal(32, snapshots[^1].Features["event_count"]);
        Assert.Equal(0, snapshots[^1].Features["event_1_count"]);
        Assert.Equal(16, snapshots[^1].Features["event_11_count"]);
        Assert.Equal(16, snapshots[^1].Features["event_23_count"]);
    }

    [Fact]
    public void Windows_ExpireAndHaveBoundedProcessState()
    {
        var builder = new ProcessEventWindowBuilder(1, TimeSpan.FromSeconds(10));
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 7; i++) builder.Observe(Event(11), now);
        Assert.Null(builder.Observe(Event(11), now.AddSeconds(11)));
        builder.Observe(Event(23, "guid-b"), now.AddSeconds(12));
        Assert.Equal(1, builder.TrackedProcessCount);
    }

    [Fact]
    public void ProcessProfile_RejectsLegacyRepresentation()
    {
        Assert.Throws<InvalidOperationException>(() => new ProfileValidator().Validate(new AgentOptions { Profile = "SilradProcessEvents" }));
    }

    [Fact]
    public void ProcessProfile_DisablesLegacyHeuristicsAndEnforcesObservationMode()
    {
        var options = OptionsFor();
        options.Profile = "SilradProcessEvents";
        options.DryRun = false;
        options.Response.DryRun = false;
        options.Response.AllowControlledTestTermination = true;
        options.MonitoringScope.Mode = "FullMachineLab";
        options.MonitoringScope.LabOnly = true;
        new ProfileValidator().Validate(options);
        Assert.True(options.DryRun);
        Assert.True(options.Response.DryRun);
        Assert.False(options.Response.AllowControlledTestTermination);
        Assert.False(options.EnableFileActivityMonitor);
        Assert.False(options.SilradModel.Aggregation.Enabled);
    }

    [Theory]
    [InlineData("2026-12-08 12:34:56.123")]
    [InlineData("2026-12-08T12:34:56.123Z")]
    public void SysmonTimestamp_IsUtcEvenWithoutAnExplicitOffset(string text)
    {
#pragma warning disable CA1416
        var result = SysmonEventMonitor.ParseUtcTimestamp(text)!.Value;
#pragma warning restore CA1416
        Assert.Equal(TimeSpan.Zero, result.Offset);
        Assert.Equal(12, result.Hour);
    }

    [Fact]
    public void IdentityCheck_RejectsReusedPidOrMissingProcessStart()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(ControlledProcessTerminator.MatchesProcessEventIdentity(1234, 1234, @"C:\Lab\a.exe", @"C:\Lab\a.exe", now, now));
        Assert.False(ControlledProcessTerminator.MatchesProcessEventIdentity(1234, 1234, @"C:\Lab\a.exe", @"C:\Lab\a.exe", now.AddMinutes(-1), now));
        Assert.False(ControlledProcessTerminator.MatchesProcessEventIdentity(1234, 1234, @"C:\Lab\a.exe", @"C:\Lab\b.exe", now, now));
        Assert.False(ControlledProcessTerminator.MatchesProcessEventIdentity(1234, 1234, @"C:\Lab\a.exe", @"C:\Lab\a.exe", null, now));
    }

    [Fact]
    public void Response_AlwaysDeniesTheAgentProcessItself()
    {
        var terminator = new ControlledProcessTerminator(Options.Create(OptionsFor("MlEnforced")),
            NullLogger<ControlledProcessTerminator>.Instance);
        var result = terminator.Evaluate(SilradProcessEventDetector.Source, Environment.ProcessId, @"C:\Lab\agent.exe");
        Assert.False(result.TerminationAllowed);
        Assert.Contains("own process", result.TerminationReason);
    }

    [Theory]
    [InlineData(true, 0.99, true)]
    [InlineData(false, 0.99, false)]
    [InlineData(true, 0.5, false)]
    public void LabResponse_RequiresSchemaAndCalibratedMlBlock(bool validSchema, double probability, bool allowed)
    {
        var options = OptionsFor("MlEnforced");
        options.Profile = "SilradProcessEventsEnforced";
        options.DryRun = false;
        options.Response.DryRun = false;
        options.Response.AllowControlledTestTermination = true;
        options.MonitoringScope.Mode = "FullMachineLab";
        options.MonitoringScope.LabOnly = true;
        var features = new Dictionary<string, object?>
        {
            ["schema_hash"] = validSchema ? ProcessEventSchema.Default.Hash : "wrong",
            ["ransomware_probability"] = probability, ["block_threshold"] = 0.98, ["event_count"] = 8.0
        };
        var terminator = new ControlledProcessTerminator(Options.Create(options), NullLogger<ControlledProcessTerminator>.Instance);
        var result = terminator.Evaluate(SilradProcessEventDetector.Source, 1234, @"C:\Lab\worker.exe", features);
        Assert.Equal(allowed, result.TerminationAllowed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Client_RequiresMatchingSchemaAndUsesServerThresholds(bool validSchema)
    {
        using var http = new HttpClient(new FixedHandler(validSchema));
        var client = new ProcessEventModelClient(Options.Create(OptionsFor()), http);
        var prediction = await client.PredictAsync(ProcessEventSchema.Default.BuildFeatures(Enumerable.Repeat(11, 8).ToArray()), CancellationToken.None);
        Assert.Equal(validSchema, prediction.Available);
        if (validSchema) Assert.Equal(0.98, prediction.BlockThreshold);
    }

    [Theory]
    [InlineData(true, "MlEnforced", 1, false)]
    [InlineData(false, "MlEnforced", 0, false)]
    [InlineData(true, "ReportingOnly", 0, false)]
    [InlineData(true, "MlEnforced", 1, true)]
    public async Task Detector_OnlyRequestsAResponseForAnAvailableBlockingPrediction(bool available, string mode, int expectedCalls, bool sequence)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"rd-process-model-{Guid.NewGuid():N}");
        try
        {
            var options = OptionsFor(mode);
            if (sequence) options.Model.InputRepresentation = ProcessEventSchema.SequenceRepresentation;
            options.JsonLogPath = Path.Combine(directory, "events.jsonl");
            options.AlertsLogPath = Path.Combine(directory, "alerts.jsonl");
            var configured = Options.Create(options);
            var engine = new RecordingEngine();
            var alerts = new RansomwareDefense.Agent.Alerts.AlertService(configured, [], engine,
                NullLogger<RansomwareDefense.Agent.Alerts.AlertService>.Instance);
            var detector = new SilradProcessEventDetector(configured, new ProcessEventWindowBuilder(schema: ProcessEventSchema.For(options.Model)),
                new FixedClient(available, sequence), new ResponsePolicy(configured), alerts, new JsonEventLogger(configured));
            for (var i = 0; i < 8; i++) await detector.ObserveAsync(Event(i == 0 ? 1 : 11), CancellationToken.None);
            Assert.Equal(expectedCalls, engine.Alerts.Count);
            if (expectedCalls > 0)
            {
                Assert.Equal(SilradProcessEventDetector.Source, engine.Alerts[0].Source);
                Assert.Equal(1234, engine.Alerts[0].ProcessId);
                Assert.Equal(ProcessEventSchema.For(options.Model).Hash, engine.Alerts[0].Features!["schema_hash"]);
                Assert.Equal(8.0, engine.Alerts[0].Features!["event_count"]);
            }
            var log = await File.ReadAllTextAsync(options.JsonLogPath);
            Assert.Contains(available ? "\"model_available\":true" : "\"final_decision\":\"unavailable\"", log);
            var report = await new DetectionReportService(configured, NullLogger<DetectionReportService>.Instance).BuildReportAsync();
            Assert.Equal(available ? 1 : 0, report.TotalDecisions);
            Assert.Equal(expectedCalls, report.BlockCount);
        }
        finally
        {
            var resolved = Path.GetFullPath(directory);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), resolved, StringComparison.OrdinalIgnoreCase);
            if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
        }
    }

    [Fact]
    public async Task ReplayUsesCausalWindowsWithIndependentGroupsAndInclusiveThresholds()
    {
        var client = new ReplayClient();
        using var output = new StringWriter();
        var input = Enumerable.Range(0, 139).Select(i => i % 3 == 0 ? 11 : 7).ToArray();
        await SilradReplay.ReplayGroupAsync("T001", input, "hash", client, output, CancellationToken.None);
        await SilradReplay.ReplayGroupAsync("T002", Enumerable.Repeat(1, 8).ToArray(), "hash",
            client, output, CancellationToken.None);
        var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Assert.Equal(18, rows.Length);
        Assert.Equal("warn", rows[0].GetProperty("decision").GetString());
        Assert.Equal("block", rows[1].GetProperty("decision").GetString());
        Assert.Equal("allow", rows[2].GetProperty("decision").GetString());
        Assert.Equal(input[..8], client.Inputs[0]);
        Assert.Equal(input[8..136], client.Inputs[16]);
        Assert.Equal(136, rows[16].GetProperty("position").GetInt32());
        Assert.Equal(8, rows[17].GetProperty("position").GetInt32());
        Assert.Equal("T002", rows[17].GetProperty("id").GetString());
        Assert.Equal(Enumerable.Repeat(1, 8), client.Inputs.Last());
    }

    [Fact]
    public async Task ReplayRejectsWrongModelAndUnavailablePredictions()
    {
        using var output = new StringWriter();
        foreach (var client in new IProcessEventModelClient[] { new ReplayClient(), new FixedClient(false) })
            await Assert.ThrowsAsync<InvalidDataException>(() => SilradReplay.ReplayGroupAsync("T001",
                Enumerable.Repeat(11, 8).ToArray(), "other", client, output, CancellationToken.None));
        Assert.Empty(output.ToString());
    }

    private sealed class ReplayClient : IProcessEventModelClient
    {
        public List<int[]> Inputs { get; } = [];
        public Task<ProcessEventPrediction> PredictAsync(IReadOnlyDictionary<string, double> features,
            CancellationToken cancellationToken, IReadOnlyList<int>? events = null)
        {
            Assert.Empty(features);
            Inputs.Add(events!.ToArray());
            double probability = Inputs.Count switch { 1 => .5, 2 => .8, _ => .1 };
            return Task.FromResult(new ProcessEventPrediction(true, probability, .5, .8, ModelHash: "hash"));
        }
    }

    private sealed class FixedClient(bool available, bool sequence = false) : IProcessEventModelClient
    {
        public Task<ProcessEventPrediction> PredictAsync(IReadOnlyDictionary<string, double> features, CancellationToken cancellationToken,
            IReadOnlyList<int>? events = null)
            => Task.FromResult(new ProcessEventPrediction(available, 0.99, 0.9, 0.98,
                Features: sequence ? ProcessEventSchema.Sequence.FeatureColumns.ToDictionary(name => name, _ => 0.0) : null));
    }

    private sealed class RecordingEngine : IResponseEngine
    {
        public List<RansomwareDefense.Agent.Alerts.AlertRecord> Alerts { get; } = [];
        public Task HandleAsync(RansomwareDefense.Agent.Alerts.AlertRecord alert, CancellationToken cancellationToken)
        { Alerts.Add(alert); return Task.CompletedTask; }
        public Task<ResponseActionRecord?> HandleAggregateBlockAsync(AggregateBlockDecision decision, CancellationToken cancellationToken)
            => Task.FromResult<ResponseActionRecord?>(null);
    }

    private sealed class FixedHandler(bool validSchema) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonSerializer.Serialize(new
            {
                schema_hash = validSchema ? ProcessEventSchema.Default.Hash : "wrong",
                input_representation = ProcessEventSchema.Representation, model_loaded = true, using_mock_model = false,
                feature_count = 22, ransomware_probability = 0.99, warn_threshold = 0.9, block_threshold = 0.98
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class SequenceHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.False(payload.RootElement.TryGetProperty("features", out _));
            Assert.Equal(8, payload.RootElement.GetProperty("events").GetArrayLength());
            Assert.Equal(ProcessEventSchema.Sequence.Hash, payload.RootElement.GetProperty("schema_hash").GetString());
            var body = JsonSerializer.Serialize(new
            {
                schema_hash = ProcessEventSchema.Sequence.Hash,
                input_representation = ProcessEventSchema.SequenceRepresentation,
                model_loaded = true, using_mock_model = false, feature_count = 188,
                ransomware_probability = 0.8, warn_threshold = 0.7, block_threshold = 0.77,
                features = ProcessEventSchema.Sequence.FeatureColumns.ToDictionary(name => name, _ => 0.0)
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
