"""Actual PowerShell runner + actual agent, with benign workspace-only activity."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import time

root=Path.cwd()
sys.path.insert(0,str(root/'ml-python/src'))
from controller_measurements import MeasurementRequest, make_plan, prepare_runtime, profile_config, runner_parameters, write_json

plan=make_plan(root,MeasurementRequest(mode='observation',profile='DemoSafe',observation_seconds=4,sysmon_check=False))
runtime=prepare_runtime(root,plan)
watch=runtime/'benign-watch'
watch.mkdir()
config=profile_config(root,'DemoSafe')
config['Model']['Mode']='Mock'
config['Monitoring']['EnableSysmonEventMonitor']=False
config['WatchDirectories']=[str(watch)]
config['MonitoringScope']['ProtectedPaths']=[str(watch)]
config['MeasurementStopRequestPath']='logs/measurement_stop.request'
settings=runtime/'agent-csharp/RansomwareDefense.Agent'
write_json(settings/'appsettings.json',config)
write_json(settings/'appsettings.DemoSafe.json',config)
parameters=runner_parameters(plan)
write_json(runtime/'runner_parameters.json',parameters)
environment=dict(os.environ,PATH=str(Path(sys.executable).parent)+os.pathsep+os.environ.get('PATH',''),DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER='1',MSBUILDDISABLENODEREUSE='1')
with (runtime/'smoke.log').open('wb') as output:
 process=subprocess.Popen(['pwsh','-NoProfile','-File',str(runtime/'scripts/run_controller_measurement.ps1'),'-ParametersFile',str(runtime/'runner_parameters.json')],cwd=runtime,env=environment,stdout=output,stderr=subprocess.STDOUT)
 try:
  deadline=time.monotonic()+120
  while time.monotonic()<deadline and process.poll() is None:
   events=runtime/'logs/events.jsonl'
   if events.exists() and 'watch_directory_started' in events.read_text(encoding='utf-8-sig',errors='replace'):
    for index in range(500): (watch/('benign-'+str(index)+'.txt')).write_text('plain benign test data',encoding='utf-8')
    break
   time.sleep(.1)
  code=process.wait(timeout=150)
  if code: raise RuntimeError('Smoke runner failed: '+str(runtime/'smoke.log'))
 finally:
  if process.poll() is None:
   subprocess.run(['taskkill','/PID',str(process.pid),'/T','/F'],capture_output=True,check=False)
paths=list((runtime/'logs/runs').glob('*/export_manifest.json'))
assert len(paths)==1,paths
manifest=json.loads(paths[0].read_text(encoding='utf-8-sig'))
archive=paths[0].parent
mismatches=[name for name,entry in manifest['files'].items() if entry['status']=='included' and hashlib.sha256((archive/name).read_bytes()).hexdigest()!=entry['sha256']]
assert not mismatches,mismatches
metadata=json.loads((archive/'run_metadata.json').read_text(encoding='utf-8-sig'))
ack=json.loads((archive/'measurement_shutdown.json').read_text(encoding='utf-8-sig'))
assert ack['drain_completed'] and metadata['data_quality']=='complete',(ack,metadata)
assert manifest['data_quality']['status']=='complete',manifest['data_quality']
print(json.dumps({'runtime':str(runtime),'metadata_quality':metadata['data_quality'],'stop_result':metadata['agent_stop_result'],'all_export_hashes_match':not mismatches,'model_mode':'Mock','filesystem_activity':'500 benign workspace files; no simulator'},ensure_ascii=False))
