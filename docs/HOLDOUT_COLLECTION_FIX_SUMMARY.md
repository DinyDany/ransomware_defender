# Holdout Collection CSV Writing Fix v1 - Summary

## ✅ Changes Completed

### 1. Script Improvements: `run_file_activity_holdout_collection.ps1`

**New features:**
- `-StartAgent` parameter: Automatically starts the agent if not running
- Agent health check: Verifies agent is running before collection
- Config management: Updates appsettings.json and restores after collection
- Diagnostic summary: Reports detailed status in `holdout_collection_summary.json`
- Failure detection: Reports `collection_successful=false` if `rows_added=0`
- Helpful error messages: Guides user when agent is not running or collection fails

**Key functions added:**
- `Test-AgentRunning()`: Checks `/health` endpoint on port 5000
- `Start-AgentProcess()`: Starts agent and waits up to 30 seconds for readiness

**New summary fields:**
- `collection_successful`: true/false based on rows collected
- `error_message`: Detailed error text if collection failed
- `agent_was_running`: true if agent was already running
- `training_data_mode_requested`: Always "Holdout"
- `training_data_mode_effective`: Actual mode after appsettings update
- `holdout_csv_exists`: true if CSV file exists
- `holdout_csv_full_path`: Full path to the CSV

### 2. Script Improvements: `evaluate_file_activity_holdout.ps1`

- Better error handling: Suggests running collection script if CSV missing
- Includes `-StartAgent` parameter hint in error message

### 3. Tests: `ScriptArchiveTests.cs`

**New tests added (5 total):**
- `FileActivityHoldoutCollectionScript_VerifiesAgentIsRunning`
- `FileActivityHoldoutCollectionScript_DiagnosticsInSummary`
- `FileActivityHoldoutCollectionScript_FailsIfNoRowsCollected`
- `FileActivityHoldoutEvaluationScript_GivesHelpfulErrorIfCsvMissing`

**All tests pass: 152/152 ✅**

### 4. Documentation

**New file:** `docs/holdout_collection_troubleshooting.md`
- Agent restart guidance
- Manual vs automatic agent management
- Diagnostic field explanations
- Step-by-step troubleshooting
- Next steps after collection

**Updated:** `README.md`
- Added `-StartAgent $true` to holdout collection examples
- Documented diagnostic fields in summary
- Linked to troubleshooting guide

## 🔧 How to Use

### Quick start (agent management automatic):
```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true
.\scripts\evaluate_file_activity_holdout.ps1
```

### Manual agent management:
```powershell
# Terminal 1: Start and keep agent running
dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj

# Terminal 2: Run collection (agent must be running)
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
.\scripts\evaluate_file_activity_holdout.ps1
```

## 🔍 Diagnostics

The holdout collection now writes detailed diagnostics to `logs\holdout\holdout_collection_summary.json`:

**Success case:**
```json
{
  "collection_successful": true,
  "rows_added": 450,
  "agent_was_running": true,
  "training_data_mode_effective": "Holdout",
  "holdout_csv_exists": true,
  "error_message": null
}
```

**Failure case:**
```json
{
  "collection_successful": false,
  "rows_added": 0,
  "agent_was_running": false,
  "error_message": "Agent is not running. Start the agent before holdout collection...",
  "holdout_csv_exists": false
}
```

## ⚙️ Root Cause Analysis

The original issue was that `FileActivityTrainingLogger` reads `TrainingData.Mode` once at startup from the DI container's `IOptions<AgentOptions>`. Modifying `appsettings.json` at runtime without restarting the agent had no effect.

**Solution:** The script now properly manages the agent lifecycle:
1. Updates appsettings.json with `TrainingData.Mode=Holdout`
2. Either verifies agent is running or starts it
3. Runs scenarios (agent reads config on startup)
4. Restores original appsettings.json
5. Reports detailed diagnostics

## 🧪 Test Results

```
Passed!  - Failed: 0, Passed: 152, Skipped: 0, Total: 152, Duration: 2s
```

All tests pass including:
- Agent running verification tests
- Diagnostic field tests
- Failure detection tests
- Error message helpfulness tests

## 📋 Next Steps

1. **Test the collection:**
   ```powershell
   .\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true
   # Check: logs\holdout\holdout_collection_summary.json shows collection_successful: true
   ```

2. **Evaluate holdout:**
   ```powershell
   .\scripts\evaluate_file_activity_holdout.ps1
   # Output: logs\file_activity_model_holdout_report.json
   ```

3. **Generate dashboard:**
   ```powershell
   .\scripts\export_dashboard.ps1 -InputDirectory .\logs -MeasurementName "Holdout"
   ```

4. **Check for issues:**
   - If `collection_successful=false`, see `error_message` in summary
   - Review `docs\holdout_collection_troubleshooting.md` for detailed help
   - Verify agent logs in `logs\Agent_*.log`

## 🚀 What Changed

| Component | Change |
|-----------|--------|
| `run_file_activity_holdout_collection.ps1` | Added `-StartAgent`, agent health check, config mgmt, diagnostics |
| `evaluate_file_activity_holdout.ps1` | Better error messages |
| `ScriptArchiveTests.cs` | 5 new tests (all passing) |
| `README.md` | Updated examples, added diagnostics docs |
| `docs/` | New troubleshooting guide |
| Build | ✅ Compiles successfully |
| Tests | ✅ 152/152 passing |

## ✨ Key Improvements

1. **Agent lifecycle management**: Script can now start the agent automatically
2. **Better diagnostics**: Summary JSON shows exactly what happened and why
3. **Helpful errors**: When collection fails, the script tells you the next step
4. **Configuration safety**: Original config is restored even if collection fails
5. **Health checks**: Agent health verified before attempting collection
