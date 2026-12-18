from pathlib import Path
import sys, time, json, shutil, datetime, hashlib
here=Path(__file__).resolve().parent
root=here.parents[1]
lab=root/'artifacts/lab13b'
sys.path.insert(0,str(root/'ml-python/src'))
from controller_jobs import JobManager
from controller_measurements import read_json,write_json,profile_config,MeasurementRequest,measurement_lock,MODES

profiles=['IsolatedLabEnforced','SilradProcessEventsEnforced']
jobs_list=[(mode,p) for mode in ('advanced_simulation','observation') for p in profiles]
assert set(jobs_list)=={(m['id'],p) for m in MODES for p in m['profiles'] if p in profiles}
def stage():
    lab.mkdir()
    ignore=shutil.ignore_patterns('bin','obj','__pycache__','.venv','*.pyc')
    for sub in ('scripts','agent-csharp/RansomwareDefense.Agent','simulator/RansomwareDefense.SafeSimulator',
                'simulator/RansomwareDefense.SafeWorker','config','ml-python/src','ml-python/models'):
        shutil.copytree(root/sub,lab/sub,ignore=ignore)
    for rel in ('ml-python/run_inference_api.py','NuGet.config'):
        shutil.copyfile(root/rel,lab/rel)
    for p in profiles:
        path=lab/'agent-csharp/RansomwareDefense.Agent'/f'appsettings.{p}.json'
        config=read_json(path)
        config['DryRun']=True
        config['Response'].update(DryRun=True,AllowProcessTermination=False,AllowControlledTestTermination=False)
        write_json(path,config)
def emit(**kw):
    line=json.dumps(dict(at=datetime.datetime.now().astimezone().isoformat(),**kw),ensure_ascii=False)
    with (here/'progress.jsonl').open('a', encoding='utf-8') as f:
        f.write(line+'\n')
    print(line,flush=True)

if not lab.exists():
    stage()
jobs=JobManager(lab)
with measurement_lock(root):
    try:
        for i,(mode,p) in enumerate(jobs_list,21):
            if sys.argv[1:] and str(i) not in sys.argv[1:]:
                continue
            config=profile_config(lab,p)
            assert config['DryRun'] is True and config['Response']['DryRun'] is True
            assert config['Response']['AllowControlledTestTermination'] is False
            assert config['Response']['AllowProcessTermination'] is False
            base=profile_config(root,p)
            base['DryRun']=True
            base['Response'].update(DryRun=True,AllowControlledTestTermination=False)
            assert config==base
            assert not jobs.port_busy()
            name='DryRun '+ ('Haladó szimuláció' if mode=='advanced_simulation' else 'Megfigyelés')
            request=MeasurementRequest(mode=mode,profile=p,observation_seconds=30,name=name)
            job=jobs.start_measurement(request)['id']
            emit(i=i,mode=mode,profile=p,job=job,status='running',forced_dry=True)
            while True:
                row=jobs.public(jobs.records[job])
                if row.get('finished_at'):
                    break
                time.sleep(1)
            source=row.get('measurement_source')
            if row['status']=='succeeded':
                d=lab/source
                assert d.resolve().parent==lab/'logs/runs'
                assert read_json(d/'run_metadata.json')['dry_run'] is True
                assert read_json(d/'health_status.json')['dry_run'] is True
                assert read_json(d/'response_report.json')['attempted_real_actions']==0
                assert not (root/source).exists()
                write_json(d/'dry_run_override.json',dict(measurement_id=d.name,profile=p,
                    overrides={'DryRun':True,'Response.DryRun':True,'Response.AllowControlledTestTermination':False},
                    note='Külön mérési másolat. A modell és a küszöbök változatlanok. Tényleges beavatkozás letiltva.'))
                shutil.copytree(d,root/source)
            emit(i=i,mode=mode,profile=p,job=job,status=row['status'],source=source,
                 quality=row.get('measurement_data_quality'),error=row['error'],forced_dry=True)
    finally:
        jobs.close()
