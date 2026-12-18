from verify import *
from features import DEFAULT_TRAIN_FILE
import pandas as pd
fields=js(root/'ml-python/models/silrad_feature_columns.json')
train=pd.read_csv(DEFAULT_TRAIN_FILE,usecols=fields)
live=pd.DataFrame([e['payload']['features'] for e in rows(folder(11)/'events.jsonl') if e['eventType']=='SILRAD_ML_DECISION'])
assert len(live)==read(11,'silrad_ml_decision_report')['total_ml_decisions'] and set(fields)==set(live)
assert not live.isna().any().any()
audit={}
for key in fields:
    low,high=map(float,(train[key].min(),train[key].max()))
    series=live[key]
    audit[key]=dict(train_min=low,train_max=high,local_min=float(series.min()),local_max=float(series.max()),out_of_range=int(((series<low)|(series>high)).sum()))
result=dict(measurement_id=folder(11).name,model_sha256=read(11,'controller_measurement')['model_sha256'],training_file=DEFAULT_TRAIN_FILE.name,training_sha256=digest(DEFAULT_TRAIN_FILE),train=len(train),local=len(live),features=audit)
put(here/'distribution.json',result)
print(len(train),len(live),[k for k,x in audit.items() if x['out_of_range']==len(live)])
print(audit['ProcessId'])
