# Holdout Collection Troubleshooting

## Problem: No rows collected (rows_added = 0)

When `run_file_activity_holdout_collection.ps1` completes but the summary shows `rows_added: 0`, the issue is likely that the agent either:
1. Was not running, or
2. Did not reload the configuration

### Solution 1: Use -StartAgent parameter (recommended)

The script can start the agent automatically with `-StartAgent $true`:

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true
```

This will:
1. Check if the agent is running
2. If not running, start it in the background
3. Wait up to 30 seconds for it to be ready
4. Run the holdout scenarios
5. Stop the agent at the end
6. Restore the original appsettings.json

### Solution 2: Manual agent restart

If you want to manage the agent yourself:

1. **Stop the running agent** (if any):
   ```powershell
   Stop-Process -Name dotnet -Force
   ```

2. **Start the agent**:
   ```powershell
   dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
   ```

3. **Wait for it to be ready** (the console should show startup messages)

4. **Run holdout collection** (in another terminal):
   ```powershell
   .\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
   ```

5. **Inspect the summary**:
   ```json
   // logs/holdout/holdout_collection_summary.json
   {
     "collection_successful": true,
     "agent_was_running": true,
     "training_data_mode_effective": "Holdout",
     "holdout_csv_exists": true,
     "rows_added": 450
   }
   ```

### Diagnostics in the summary

The summary JSON now includes diagnostic fields:

- **collection_successful**: `true` if `rows_added > 0`, `false` otherwise
- **error_message**: If collection failed, contains debugging hints
- **agent_was_running**: `true` if the agent was already running when the script started
- **training_data_mode_requested**: Always "Holdout" for this script
- **training_data_mode_effective**: "Holdout" if the script successfully updated appsettings.json
- **holdout_csv_exists**: `true` if the CSV file exists after collection
- **holdout_csv_full_path**: Full path to the holdout CSV

### What if collection still fails?

1. **Check agent health**:
   ```powershell
   Invoke-RestMethod -Uri "http://127.0.0.1:5000/health" -Method Get
   ```
   
   If this fails, the agent is not running or not accessible.

2. **Check file monitoring**:
   - Verify that `FileActivityMonitor` is enabled in the agent configuration
   - The agent must be actively watching `C:\RansomwareDefenseTest`

3. **Check logs**:
   - Look in `logs\Agent_*.log` for errors
   - Search for "FileActivityTrainingLogger" to see if CSV writes were attempted

4. **Check CSV paths**:
   - Verify `logs\holdout\` directory exists and is writable
   - The script creates it automatically, but permissions issues can occur

5. **Verify DryRun is enabled**:
   ```powershell
   # In agent-csharp/RansomwareDefense.Agent/appsettings.json
   "DryRun": true,
   "Response": { "DryRun": true }
   ```

## Problem: evaluate_file_activity_holdout.ps1 fails

If evaluation fails with "Holdout CSV not found":

```powershell
# First, collect holdout data
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true

# Then evaluate
.\scripts\evaluate_file_activity_holdout.ps1
```

## Problem: agent restart is slow

If `-StartAgent $true` is timing out (waiting 30+ seconds), you can increase the timeout by manually starting the agent first:

```powershell
# Terminal 1: Start the agent and leave it running
dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj

# Terminal 2: Run collection with -StartAgent $false (or omit it, default is false)
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
```

## Next steps

1. Run the evaluation script:
   ```powershell
   .\scripts\evaluate_file_activity_holdout.ps1
   ```

2. Generate the dashboard:
   ```powershell
   .\scripts\export_dashboard.ps1 -InputDirectory .\logs -MeasurementName "Holdout validation"
   ```

3. Check `logs/file_activity_model_holdout_report.json` for:
   - Model accuracy on holdout data
   - Confusion matrix
   - False positive / false negative counts
   - train/holdout overlap detection
