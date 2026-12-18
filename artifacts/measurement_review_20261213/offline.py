from pathlib import Path
import sys, json
out = Path(__file__).resolve().parent
root = out.parents[1]
sys.path.insert(0,str(root/'ml-python/src'))
import numpy as np
import pandas as pd
from sklearn.model_selection import train_test_split
from features import DEFAULT_TRAIN_FILE, DEFAULT_TEST_FILE, DEFAULT_ALL_FILE
from process_event_features import read_processes, MODEL_PATH, METADATA_PATH
from process_event_inference import ProcessEventModelState
from compare_process_event_models import windows, confirmed_scores
from train_process_event_model import metrics, sha256

def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))

results = {}
legacy = pd.read_csv(out/'offline_legacy/silrad_model_verification_predictions.csv')
results['legacy']={str(t):metrics(legacy['class'],legacy.ransomware_probability,t) for t in (0.3,0.4,0.6)}
assert results['legacy']['0.3']['confusion_matrix']==load(out/'offline_legacy/silrad_model_verification_report.json')['confusion_matrix']
v1= root/'ml-python/reports/silrad_process_events_metrics.json'
for path,src in zip([DEFAULT_TRAIN_FILE,DEFAULT_TEST_FILE],load(v1)['data_sources']):
    assert sha256(path)==src['sha256']
train,_,guids=read_processes(DEFAULT_TRAIN_FILE)
test,_,_=read_processes(DEFAULT_TEST_FILE,excluded_guids=guids)
def inspect(tag,samples,model_path,metadata,mode,key):
    record=load(metadata)
    state=ProcessEventModelState(record['representation'])
    state.load(model_path,metadata)
    assert state.model_loaded,state.load_error
    x,y,g=windows(samples,mode)
    labels,scores=confirmed_scores(y,g,state.bundle['model'].predict_proba(x)[:,1],'max')
    assert list(labels)==[p[1] for p in samples]
    results[tag]={'sha256':state.model_sha256,'windows':len(x)}
    for level in ('block','warn'):
        t=state.bundle[level+'_threshold']
        m=metrics(labels,scores,t)
        assert m['confusion_matrix']==record[key+level]['confusion_matrix']
        results[tag][level]=m
    return scores,labels,state.bundle['block_threshold']
inspect('v1',test,MODEL_PATH.with_name('silrad_process_events_v1_baseline.joblib'),v1,'counts32','test_process_')
assert sha256(DEFAULT_ALL_FILE)==load(METADATA_PATH)['source_sha256']
data,_,_=read_processes(DEFAULT_ALL_FILE)
dev,held=train_test_split(np.arange(len(data)),test_size=.2,random_state=42,stratify=[p[1] for p in data])
fit,cal=train_test_split(dev,test_size=.25,random_state=42,stratify=[data[i][1] for i in dev])
testing=[data[i] for i in held]
scores,labels,block=inspect('v2',testing,MODEL_PATH,METADATA_PATH,'sequence128','test_')
for part,indices in [('fitting',fit),('fitting_or_calibration',dev)]:
    seen={tuple(data[i][2]) for i in indices}
    repeat=np.array([tuple(p[2]) in seen for p in testing])
    results['v2'][part]={'identical':metrics(labels[repeat],scores[repeat],block),
                         'distinct':metrics(labels[~repeat],scores[~repeat],block)}
(out/'offline.json').write_text(json.dumps(results,indent=2),encoding='utf-8')
for name in ['v1','v2']:
    print(name,results[name]['windows'],results[name]['block']['confusion_matrix'],results[name]['warn']['confusion_matrix'])
for name in ('fitting','fitting_or_calibration'):
    print(name,{k:r['confusion_matrix'] for k,r in results['v2'][name].items()})
print('legacy',{k:r['confusion_matrix'] for k,r in results['legacy'].items()})
