"""Actual measurement runner under default permissions; workspace-only Mock observation."""
import json
import os
from pathlib import Path
import subprocess
import sys

root = Path.cwd()
sys.path.insert(0, str(root / 'ml-python/src'))
from controller_measurements import MeasurementRequest, make_plan, prepare_runtime, profile_config, runner_parameters, write_json, measurement_lock
from controller_progress import progress_path, write_progress, read_progress

with measurement_lock(root):
    plan = make_plan(root, MeasurementRequest(mode='observation', profile='DemoSafe', observation_seconds=2, sysmon_check=False))
    runtime = prepare_runtime(root, plan)
    watch = runtime / 'benign-watch'
    watch.mkdir()
    config = profile_config(root, 'DemoSafe')
    config['Model']['Mode'] = 'Mock'
    config['Monitoring']['EnableSysmonEventMonitor'] = False
    config['WatchDirectories'] = [str(watch)]
    config['MonitoringScope']['ProtectedPaths'] = [str(watch)]
    config['MeasurementStopRequestPath'] = 'logs/measurement_stop.request'
    settings = runtime / 'agent-csharp/RansomwareDefense.Agent'
    write_json(settings / 'appsettings.json', config)
    write_json(settings / 'appsettings.DemoSafe.json', config)
    write_json(runtime / 'runner_parameters.json', runner_parameters(plan))
    write_progress(root, plan['id'], 'prepare', 'Elkülönített indítási próba')
    environment = dict(os.environ, PATH=str(Path(sys.executable).parent) + os.pathsep + os.environ.get('PATH', ''),
        DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER='1', MSBUILDDISABLENODEREUSE='1',
        RANSOMWARE_DEFENSE_PROGRESS_PATH=str(progress_path(root, plan['id'])), RANSOMWARE_DEFENSE_PROGRESS_ID=plan['id'])
    with (runtime / 'smoke.log').open('wb') as output:
        result = subprocess.run(['pwsh', '-NoProfile', '-File', str(runtime / 'scripts/run_controller_measurement.ps1'),
            '-ParametersFile', str(runtime / 'runner_parameters.json')], cwd=runtime, env=environment,
            stdout=output, stderr=subprocess.STDOUT, timeout=180)
    if result.returncode:
        raise RuntimeError('Measurement failed: ' + str(runtime / 'smoke.log'))
    metadata = json.loads((runtime / 'logs/run_metadata.json').read_text(encoding='utf-8-sig'))
    ack = json.loads((runtime / 'logs/measurement_shutdown.json').read_text(encoding='utf-8-sig'))
    assert metadata['status'] == 'completed', metadata
    assert metadata['agent_started_by_script'] is True, metadata
    assert metadata['agent_stop_result'] == 'drained', metadata
    assert ack['drain_completed'] is True, ack
    print(json.dumps({'runtime':str(runtime), 'status':metadata['status'], 'agent_stop_result':metadata['agent_stop_result'],
        'quality':metadata['data_quality'], 'last_progress':read_progress(root,plan['id'])['phase'],
        'scope':'workspace-only Mock observation; Sysmon disabled; no simulator'}, ensure_ascii=False))
