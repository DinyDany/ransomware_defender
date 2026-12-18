from analyze import js, rows, csvrows, digest, dt, here, root
from controller_measurements import MODES, validated_holdout
from collections import Counter, defaultdict
from pathlib import Path
import csv, json, statistics, math, sys

def put(p,x):
    p.write_text(json.dumps(x,ensure_ascii=False,indent=2),encoding='utf-8')

runs = {r['i']:r for r in rows(here/'progress.jsonl') if r['status']=='succeeded'}
def folder(i):return root/runs[i]['source']
def read(i,name):return js(folder(i)/(name+'.json'))
def calculate():
    expected = {(m['id'],p) for m in MODES for p in m['profiles']}
    present = {(r['mode'],r['profile']) for r in runs.values()}
    assert present <= expected
    assert len(set(r['source'] for r in runs.values()))==len(runs)
    fp=js(here/'before.json')
    assert all(digest(root/k)==value for k,value in fp.items())
    print('pairs',len(present),'of',len(expected),'completed jobs',len(runs))
    model=js(here/'offline.json')
    replay=read(25,'silrad_replay_report')
    assert replay['model_sha256']==model['v2']['sha256']
    assert replay['source_sha256']==digest(root/'SILRAD-dataset-SILRAD-1.0'/replay['source_file'])
    for i in [25,26,27]:
        d=folder(i)
        r=read(i,'silrad_replay_report')
        assert r['offline_verified'] and r['dry_run'] and r['measurement_id']==d.name
        assert r['model_sha256']==replay['model_sha256']
        assert all(digest(d/x)==f['sha256'] for x,f in read(i,'export_manifest')['files'].items())
        assert len(csvrows(d/'replay_windows.csv'))==r['windows'] and len(csvrows(d/'predictions.csv'))==r['groups']
        for field,key in [('first_block','block_matrix'),('first_signal','signal_matrix')]:
            matrix=[[0,0],[0,0]]
            for z in r['results']:
                matrix[z['label']][int(z[field] is not None)]+=1
            assert matrix==r[key]
        if i!=25: assert len(r['results'])==1 and r['results'][0] in replay['results']
    assert model['v2']['warn']['confusion_matrix']==replay['signal_matrix']
    assert model['v2']['block']['confusion_matrix']==replay['block_matrix']
    current={a['i']:a for a in js(here/'checks.json')}
    skipped=[]
    for i,r in current.items():
        d=folder(i)
        assert r['source']==runs[i]['source']
        assert read(i,'controller_measurement')['measurement_id']==d.name
        m=read(i,'run_metadata')
        assert m['agent_stopped_by_script'] and m['repetitions']==1
        assert m['dry_run']==r['dry'] and m['status']=='completed'
        assert (d/'dashboard.html').exists() and (d/'thesis_measurement_summary.md').exists()
        assert not r['file_events'][1]
        if r['forced']:
            assert r['dry'] and js(d/'dry_run_override.json')['profile']==r['profile']
        if r['dry']: assert not r['actions']
        if r['issues'] or r['quality']!='complete' or r['ml']['unavailable']:
            print('attention',i,r['issues'],r['quality'],r['ml']['unavailable'])
        if r['excluded']:print('excluded',i,r['excluded'])
        r['actual_time']=m['duration_seconds']
        r['quiescent']=m['agent_stop_result']
        if 'files' in r:
            k=r['files']
            assert k['files_planned']==100
            if k['matches']!=k['files_encrypted'] or k['files_encrypted']!=k['files_restored'] or k['matches']!=k['metadata_files'] or not k['restore_successful']:
                print('recovery check',i,k)
            if r['immediate']:
                path='encryption_test' if r['mode']=='encryption_prevention' else 'advanced_ransomware_like'
                backup=js(next((d/path).glob('*.json')))
                first=min(dt(x['encrypted_at']) for x in backup['encrypted_files'])
                r['elapsed_ms']=round((dt(r['immediate'][0]['action_completed_at'])-first).total_seconds()*1000)
        if r['mode']=='safe_suite':
            check_suite(i,d,r)
        if i in (3,8):
            verify_holdout(i,d,r)
    if {2,3,8}<=set(current):
        assert current[2]['holdout']['sha256']==current[3]['holdout']['sha256']
        assert current[2]['holdout']['sha256']!=current[8]['holdout']['sha256']
        testsets=[{row['run_id'] for row in csvrows(folder(i)/'holdout/file_activity_holdout.csv')} for i in (3,8)]
        assert not testsets[0]&testsets[1]
    if '--final' in sys.argv:
        assert present==expected and set(current)==set(range(1,25)) and len(runs)==27
        assert js(here/'after.json')==fp
        assert {k for k,r in current.items() if r['forced']}=={21,22,23,24}
    put(here/'validated.json',list(current.values()))

def check_suite(i,d,r):
    procs=defaultdict(list)
    filedecisions=[]
    background=Counter()
    for e in rows(d/'events.jsonl'):
        p=e['payload']
        if e['eventType']=='sysmon_event':
            z=p['sysmon']
            if z['eventCode']==1 and z.get('image') and Path(z['image']).is_relative_to(root/r['runtime']/'simulator'):
                procs[z['processId']].append(z)
        if e['eventType']=='response_decision' and p.get('source')=='FILE_ACTIVITY_HEURISTIC':
            filedecisions.append(((p.get('attribution') or {}).get('best_candidate') or {},p['decision']))
    hits=defaultdict(Counter)
    for ca,decision in filedecisions:
        matched=[z for z in procs[ca.get('process_id')] if z['image']==ca.get('image_path') and z['commandLine']==ca.get('command_line')]
        if len(matched)!=1:
            hits['unknown'][decision]+=1
            continue
        z=matched[0]
        cmd=z['commandLine']
        name=(cmd.split('"')[-1].strip().split()[0] if cmd.startswith('"') else cmd.split()[1]).removesuffix('-worker')
        hits[name][decision]+=1
    r['file_per_scenario']=dict(hits)
    r['suite']={}
    for s in read(i,'test_evaluation_report')['scenario_results']:
        name=s['scenario']
        candidates=[x for x in s['blocked_events'] if x.get('image') and Path(x['image']).is_relative_to(root/r['runtime']/'simulator')]
        r['suite'][name]=dict(verdict=s['evaluation_status'],reported_block=s['block_count'],reported_warn=s['warn_count'],
            direct_block=len(candidates),ml=r['scenario_ml'].get(name,{}),
            aggregate_block=sum(n for k,n in r.get('agg_blocks',{}).items() if k.split(' / ')[0]==name),
            aggregate_warn=sum(n for k,n in r.get('agg_warnings',{}).items() if k.split(' / ')[0]==name),
            file_block=hits[name]['block'],file_warn=hits[name]['warn'])
    print('suite',i,r['scenario_counts'],len(r['suite']),'file events unmatched',hits.get('unknown',{}))

def verify_holdout(i,d,r):
    from evaluate_file_activity_holdout import evaluate_holdout
    path=d/'holdout/file_activity_holdout.csv'
    target=here/f'holdout_verified_{i}.json'
    if not target.exists():
        ref=csvrows(root/'logs/training/file_activity_training_windows.csv')
        ids=here/'reference_run_ids.csv'
        with ids.open('w',encoding='utf-8',newline='') as f:
            writer=csv.writer(f)
            writer.writerow(('run_id',))
            writer.writerows((line['run_id'],) for line in ref)
        evaluate_holdout(path,training_csv=ids,output_path=target)
    x=js(target)
    assert x['confusion_matrix']==r['holdout']['matrix'] and x['threshold']==.5
    assert x['train_holdout_run_id_overlap_count']==r['holdout']['overlap']
    data=csvrows(path)
    r['holdout']['heuristic']={str(label):dict(Counter(z['heuristic_decision'] for z in data if z['label']==str(label))) for label in (0,1)}
    print('holdout',i,r['holdout']['matrix'],r['holdout']['heuristic'],r['holdout']['archived'])

if __name__=='__main__': calculate()
