import sys, time, json, hashlib, datetime
from pathlib import Path
here = Path(__file__).resolve().parent
root = here.parents[1]
sys.path.insert(0,str(root/'ml-python/src'))
from controller_jobs import JobManager
from controller_measurements import MeasurementRequest, MODES, profile_config, validated_holdout
from controller_data import ResearchData

def emit(**kw):
    line = json.dumps(dict(at=datetime.datetime.now().astimezone().isoformat(), **kw), ensure_ascii=False)
    with (here/'progress.jsonl').open('a', encoding='utf-8') as f:
        f.write(line+'\n')
    print(line, flush=True)

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

jobs=JobManager(root)
data=ResearchData(root)
safe = ['SilradProcessEvents','DemoSafe','IsolatedLabObserveOnly','QuietMonitoring','Research']
controlled = ['ControlledTerminationDemo','ControlledEncryptionDemo']
plan=[('safe_suite',safe[0]),('holdout_collection','DemoSafe'),('holdout_evaluation','DemoSafe'),
      ('controlled_termination',controlled[0]),('encryption_prevention',controlled[1]),
      ('advanced_simulation',safe[0]),('observation',safe[0]),('holdout_full','DemoSafe'),
      ('advanced_simulation',controlled[1]),('advanced_simulation',safe[2])]
plan += [('safe_suite',p) for p in safe[1:]]
plan += [('observation',p) for p in safe[1:]+controlled]
files = sorted((root/'ml-python/models').glob('*.*'))+sorted((root/'agent-csharp/RansomwareDefense.Agent').glob('appsettings*.json'))
fp = {str(f.relative_to(root)):sha(f) for f in files}
if not (here/'before.json').exists():
    (here/'before.json').write_text(json.dumps(fp,indent=2),encoding='utf-8')
else:
    assert fp == json.loads((here/'before.json').read_text(encoding='utf-8'))
plan += [('silrad_replay',safe[0])]*3
assert set(plan)=={(m['id'],p) for m in MODES for p in m['profiles'] if p in safe+controlled}
assert len(plan)==23
sequence=[25,26,27,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20]
try:
    for i in sequence:
        mode,p=plan[i-5 if i>=25 else i-1]
        if sys.argv[1:] and str(i) not in sys.argv[1:]:
            continue
        if (here/'stop-after-current').exists():
            break
        try:
            config=profile_config(root,p)
            assert config['Response']['AllowProcessTermination'] is False
            if p in controlled:
                assert config['MonitoringScope']['Mode']=='ProtectedPaths'
                assert config['Response']['AllowedTestProcessNames']==['RansomwareDefense.SafeWorker']
                assert set(config['SilradModel']['Aggregation']['AllowedProcessNames']) <= {'RansomwareDefense.SafeWorker','RansomwareDefense.SafeSimulator'}
            else:
                assert config['DryRun'] and config['Response']['DryRun']
            source=None
            kw={'replay_group':{26:'T001',27:'T003'}.get(i)} if i>=25 else {}
            if mode=='holdout_evaluation':
                history=[json.loads(line) for line in (here/'progress.jsonl').read_text(encoding='utf-8').splitlines()]
                last=next(r for r in reversed(history) if r['i'] in (2,8) and r.get('status')=='succeeded')
                item=next(it for it in data.runs() if it['path']==last['source'])
                source=data.run_directory(item['id'])
                validated_holdout(source)
                kw['holdout_source']=item['id']
            assert not jobs.port_busy(), 'Port 8000 occupied'
            request=MeasurementRequest(mode=mode,profile=p,confirm_enforcement=p in controlled,observation_seconds=30,**kw)
            row=jobs.start_measurement(request,source)
            job=row['id']
            emit(i=i,mode=mode,profile=p,job=job,status='running')
            while True:
                row=jobs.public(jobs.records[job])
                if row.get('finished_at'):
                    break
                time.sleep(1)
            emit(i=i,mode=mode,profile=p,job=job,status=row['status'],source=row.get('measurement_source'),quality=row.get('measurement_data_quality'),error=row['error'])
        except Exception as exc:
            emit(i=i,mode=mode,profile=p,status='error',error=repr(exc))
finally:
    jobs.close()
    (here/'after.json').write_text(json.dumps({str(f.relative_to(root)):sha(f) for f in files},indent=2),encoding='utf-8')
