from pathlib import Path
from datetime import datetime
from collections import Counter,defaultdict
import csv,hashlib,json,sys
here=Path(__file__).resolve().parent
root=here.parents[1]
sys.path.insert(0,str(root/'ml-python/src'))
from controller_measurements import validated_holdout
def js(f):
    return json.loads(f.read_text(encoding='utf-8-sig'))
def rows(f):
    if f.exists():
        with f.open(encoding='utf-8-sig') as stream:
            for line in stream:
                if line.strip():
                    yield json.loads(line)
def digest(f):
    with f.open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()
def csvrows(f):
    with f.open(encoding='utf-8-sig',newline='') as stream:
        return list(csv.DictReader(stream))
def dt(v):
    return datetime.fromisoformat(v.replace('Z','+00:00'))
def summary(items):
    counts=Counter(p['ml_decision'] for p in items)
    return dict(n=len(items),warn=counts['warn'],block=counts['block'],allow=counts['allow'],unavailable=counts['unavailable'],
                maximum=max((p['ransomware_probability'] for p in items if p.get('ransomware_probability') is not None),default=None))
def analyze(line):
    d=root/line['source']
    read=lambda name:js(d/(name+'.json')) if (d/(name+'.json')).exists() else {}
    c=read('controller_measurement')
    m=read('run_metadata')
    manifest=read('export_manifest')
    health=read('measurement_shutdown')
    rdy=read('sysmon_silrad_readiness_report')
    s=read('sysmon_event_coverage_report')
    ml=read('silrad_ml_decision_report')
    a=read('silrad_process_window_report')
    t=read('test_evaluation_report')
    rr=read('response_report')
    runtime=Path(m['target_directory']).parent
    expectedroot=root/'artifacts/lab13b' if line.get('forced_dry') else root
    assert runtime.resolve().parent==expectedroot/'artifacts/controller_measurements'
    assert runtime.name.endswith(d.name[-8:])
    assert (d/'dashboard.html').exists() and d.name in (d/'dashboard.html').read_text(encoding='utf-8-sig')
    assert all(report.get('measurement_id')==d.name for report in [c,m,manifest,s,ml,t,health,rr])
    assert m['status']=='completed' and m['active_profile']==line['profile']==c['profile']==ml['active_profile']
    assert c['mode']==line['mode'] and not c['model_training_performed']
    assert rdy['sysmon_log_available'] and not rdy['log_error']
    v2=ml['feature_count']==188
    model='silrad_process_events.joblib' if v2 else 'silrad_random_forest.joblib'
    assert digest(root/'ml-python/models'/model)==c['model_sha256']==digest(runtime/'ml-python/models'/model)
    assert ml['silrad_using_mock_model']==False and ml['silrad_model_loaded']
    included={k:v for k,v in manifest['files'].items() if v['status']=='included'}
    assert all(digest(d/k)==v['sha256'] for k,v in included.items())
    excluded={k:v.get('reason') for k,v in manifest['files'].items() if v['status']!='included'}
    sources=health['collection_health']['sources']
    issues=[]
    if not health['drain_completed'] or health['logging_write_failures'] or health['collection_health']['failures']:
        issues.append('drain or logging failure')
    for k,data in sources.items():
        if data['received']!=data['processed'] or any(data[field] for field in ('dropped','native_overflows','pending')):
            issues.append(k+' data loss')
    out=dict(i=line['i'],profile=c['profile'],mode=c['mode'],title=m['measurement_type'],source=line['source'],
          dry=m['dry_run'],forced=line.get('forced_dry',False),start=m['started_at'],end=m['finished_at'],
          sysmon_seen=s['total_sysmon_events_seen'],sysmon_checked=rdy['total_events_checked'],readiness=rdy['readiness_status'],
          sample_limited=rdy['sample_limit_reached'],sysmon_255=rdy['event_code_counts'].get('255',0),
          quality=m['data_quality'],sources=sources,issues=issues,verified_files=len(included),excluded=excluded,
          n_features=ml['feature_count'],warn_cut=ml.get('warn_threshold'),block_cut=ml.get('block_threshold'),
          scenario_counts=[t.get(k+'_scenarios',0) for k in ('passed','partial','failed','inconclusive')],
          tests={r['scenario']:r['evaluation_status'] for r in t.get('scenario_results',[])},
          report_terminations=rr['successful_test_terminations'],runtime=str(runtime.relative_to(root).as_posix()),
          model_sha256=c['model_sha256'])
    testdir=runtime/'test-files'
    worker='RansomwareDefense.SafeWorker.exe'
    simulator='RansomwareDefense.SafeSimulator.exe'
    sims=[js(f) for f in (d/'simulator_runs').glob('*.json')]
    assert set(m['scenario_run_ids'])=={p['run_id'] for p in sims}
    assert all(p['measurement_id']==d.name for p in sims)
    names={p['scenario'] for p in sims}
    pred=[]
    scen={}
    windows={}
    idents={}
    direct=[]
    observers=[]
    otherfiles=0
    localfiles=0
    heuristic=Counter()
    pattern=Counter()
    pidcodes=defaultdict(list)
    count=0
    for e in rows(d/'events.jsonl'):
        kind=e['eventType']
        p=e['payload']
        if kind=='watch_directory_started':
            observers.append('local' if Path(p['directory'])==testdir else 'default' if p['directory']==r'C:\RansomwareDefenseTest' else 'other')
        if kind=='file_activity':
            if Path(p['path']).is_relative_to(testdir): localfiles+=1
            else: otherfiles+=1
        if kind=='response_decision' and p.get('source')=='FILE_ACTIVITY_HEURISTIC':
            heuristic[p['decision']+' '+p['heuristic_category']]+=1
        if kind=='sysmon_event':
            count+=1
            z=p['sysmon']
            if v2:
                pidcodes[z.get('processGuid')].append(z['eventCode'])
            if z['eventCode']==1 and z.get('image') and Path(z['image']).name in [worker,simulator]:
                assert Path(z['image']).is_relative_to(runtime/'simulator')
                cmd=z['commandLine']
                token=cmd.split('"')[-1].strip().split()[0] if cmd.startswith('"') else cmd.split()[1]
                match=next((x for x in sims if x['worker_process_id']==z['processId'] or x['run_id'] in cmd or x['scenario']==token),None)
                scen[z['processGuid']]=match['scenario'] if match else token
                idents[z['processGuid']]=(z['processId'],Path(z['image']).name)
        if kind in ('SILRAD_ML_DECISION','SILRAD_PROCESS_EVENT_DECISION'):
            if v2 and p['model_available']:
                assert p['model_sha256']==c['model_sha256']
                assert len(pidcodes[p['process_guid']])==p['observed_process_events']
                if p['ml_decision'] in ('warn','block'):
                    last=pidcodes[p['process_guid']][-128:]
                    pattern[(p['ml_decision'],','.join(map(str,sorted(set(last)))) )]+=1
            if p.get('image') and Path(p['image']).name in [worker,simulator]:
                assert Path(p['image']).is_relative_to(runtime/'simulator')
            pred.append({k:p.get(k) for k in ('ml_decision','ransomware_probability','process_guid','process_id','image')})
        if kind=='SILRAD_PROCESS_WINDOW_DECISION' and p.get('measurement_id') in (None,'',d.name):
            key=tuple(p.get(k) for k in ('process_id','process_guid','image','window_start','window_end'))
            windows[key]=p
        if kind=='SILRAD_IMMEDIATE_ENFORCEMENT_ACTION' and p.get('action_successful'):
            direct.append({k:p.get(k) for k in ('process_id','first_aggregate_block_at','action_started_at','action_completed_at')})
    out['ml']=summary(pred)
    out['watchers']=observers
    out['file_events']=[localfiles,otherfiles]
    out['file_heuristic']=dict(heuristic)
    out['v2_codes']={kind+' '+codes:n for (kind,codes),n in pattern.items()}
    assert count==s['total_sysmon_events_seen'],(line['i'],count,s['total_sysmon_events_seen'])
    assert out['ml']['n']==ml['total_ml_decisions']+ml.get('unavailable_predictions',0)
    assert all(out['ml'][k]==ml['ml_'+k+'_count'] for k in ('allow','warn','block'))
    by=defaultdict(list)
    byscenario=defaultdict(list)
    for p in pred:
        name=Path(p['image'] or 'unknown').name
        if name in (worker,simulator):
            guid=p['process_guid']
            if idents.get(guid)!=(p['process_id'],name):
                issues.append('Missing Sysmon ID 1 for '+str(p['process_id']))
            byscenario[scen.get(guid,'unknown')].append(p)
        if p['process_id']==m['agent_process_id']:
            name='agent'
        by[name].append(p)
    out['worker']=summary(by[worker])
    out['simulator']=summary(by[simulator])
    out['background']={n:summary(g) for n,g in by.items() if n not in (worker,simulator) and any(p['ml_decision']!='allow' for p in g)}
    out['scenario_ml']={n:summary(g) for n,g in byscenario.items()}
    if a:
        win=Counter(p['aggregate_decision'] for p in windows.values())
        out['agg']={k:a[k+'_windows'] for k in ('total','warn','block')}
        if any(win[k]!=a[k+'_windows'] for k in ('allow','warn','block')):
            issues.append('window counts differ '+str(win))
        out['agg_blocks']=dict(Counter(scen.get(x['process_guid'],x['process_name'])+' / '+x['process_name'] for x in windows.values() if x['aggregate_decision']=='block'))
        out['agg_warnings']=dict(Counter(scen.get(x['process_guid'],x['process_name'])+' / '+x['process_name'] for x in windows.values() if x['aggregate_decision']=='warn'))
    else:
        out['agg']=None
    out['actions']=[]
    out['immediate']=direct
    for act in rows(runtime/'logs/response_actions.jsonl'):
        if act.get('attempted_real_action'):
            assert act['target_process_name']=='RansomwareDefense.SafeWorker'
            assert act['measurement_id'] in [d.name]+m['scenario_run_ids']
            assert dt(m['started_at'])<=dt(act['timestamp'])<=dt(m['finished_at'])
            assert any(pid==act['target_process_id'] and n==worker for pid,n in idents.values())
            out['actions'].append({k:act.get(k) for k in ('timestamp','source','real_action_result','target_process_id','measurement_id')})
    out['terminated']=sum(x['real_action_result']=='controlled_test_process_terminated' for x in out['actions'])
    if out['dry']: assert not out['actions']
    if out['mode']=='controlled_termination':
        assert read('controlled_termination_report')['controlled_termination_successful']==sims[0]['worker_was_terminated']==bool(out['terminated'])
    if out['mode'] in ('advanced_simulation','encryption_prevention'):
        adv=out['mode']=='advanced_simulation'
        file_report=read('advanced_ransomware_like_report' if adv else 'controlled_encryption_prevention_report')
        f=next((d/('advanced_ransomware_like' if adv else 'encryption_test')).glob('*.json'))
        meta=js(f)
        assert meta['run_id'] in m['scenario_run_ids']
        matches=0
        for item in meta['encrypted_files']:
            original,backup=map(Path,[item['original_path'],item['backup_path']])
            assert all(p.resolve().is_relative_to(testdir.resolve()) for p in [original,backup])
            if original.exists() and backup.exists() and digest(original)==digest(backup):
                matches+=1
        out['files']={k:file_report.get(k) for k in ('files_planned','files_encrypted','files_restored','restore_successful','files_encrypted_before_first_aggregate_block','prevention_target_met')}
        out['files']['matches']=matches
        out['files']['metadata_files']=len(meta['encrypted_files'])
    holdout=d/'holdout/file_activity_holdout.csv'
    if holdout.exists():
        if c['holdout_source']:
            source=Path(c['holdout_source'])
            assert digest(holdout)==c['holdout_sha256']==digest(source/'holdout/file_activity_holdout.csv')
        else:
            source=d
        validated_holdout(source)
        hdata=csvrows(holdout)
        ref=csvrows(root/'logs/training/file_activity_training_windows.csv')
        out['holdout']=dict(rows=len(hdata),groups=len({item['run_id'] for item in hdata}),
            sha256=digest(holdout),summary_rows=js(source/'holdout/holdout_collection_summary.json')['rows_after'],
            overlap=len({item['run_id'] for item in hdata}&{item['run_id'] for item in ref}))
        if out['mode'] in ('holdout_evaluation','holdout_full'):
            hreport=js(runtime/'logs/file_activity_model_holdout_report.json')
            assert hreport['measurement_id']==d.name and hreport['rows']==len(hdata)
            assert digest(Path(hreport['holdout_file']))==digest(holdout)
            assert digest(Path(hreport['model_path']))==digest(root/'ml-python/models/file_activity_window_model.joblib')
            out['holdout'].update(matrix=hreport['confusion_matrix'],by_scenario={r['scenario']:r['confusion_matrix'] for r in hreport['scenario_breakdown']},
                        archived=(d/'file_activity_model_holdout_report.json').is_file())
    out['issues']=list(set(issues))
    return out

if __name__=='__main__':
    result=[]
    for row in {x['i']:x for x in rows(here/'progress.jsonl') if x['status']=='succeeded'}.values():
        if row['status']!='succeeded' or row['mode']=='silrad_replay': continue
        fp=here/('run_'+str(row['i'])+'.json')
        if fp.exists() and js(fp)['source']==row['source'] and '--refresh' not in sys.argv:
            a=js(fp)
        else:
            a=analyze(row)
            fp.write_text(json.dumps(a,ensure_ascii=False,indent=2),encoding='utf-8')
        if a['issues'] or '--print' in sys.argv:
            print(a['i'],a['quality'],a['scenario_counts'],[a['ml'][k] for k in ('n','warn','block')],a.get('agg_blocks'),a['terminated'],a.get('files',{}).get('matches'),a['issues'])
        result.append(a)
    print(len(result),'runs',sum(a['verified_files'] for a in result),'hashes')
    (here/'checks.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
