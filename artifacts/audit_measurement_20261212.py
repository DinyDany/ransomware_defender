import collections
from datetime import datetime
import hashlib
from html.parser import HTMLParser
import json
from pathlib import Path

root = Path.cwd()
name = '20261212_190207_demosafe_biztons_gos_tesztcsomag_55f82840'
source = root / 'logs/runs' / name
runtime = root / 'artifacts/controller_measurements/20261212_180206_55f82840'
events = [json.loads(line) for line in (source / 'events.jsonl').read_text(encoding='utf-8-sig').splitlines() if line.strip()]
def dt(value):
    return datetime.fromisoformat(value.replace('Z','+00:00'))
types = collections.defaultdict(list)
for event in events:
    types[event['eventType']].append(event)
print('EVENT TYPES / TIMESPANS')
for key, rows in sorted(types.items()):
    print(json.dumps({'type':key,'count':len(rows),'first':min(e['timestamp'] for e in rows),'last':max(e['timestamp'] for e in rows)},ensure_ascii=False))
print('SCENARIOS / EVENT COUNTS')
for path in sorted((runtime / 'logs/simulator_runs').glob('*.json')):
    run = json.loads(path.read_text(encoding='utf-8-sig'))
    start,end=dt(run['started_at']),dt(run['finished_at'])
    selected=[e for e in events if start<=dt(e['timestamp'])<=end]
    top={k:v for k,v in run.items() if not isinstance(v,(dict,list))}
    print(json.dumps({'file':path.name,'summary':top,'event_types_in_interval':dict(collections.Counter(e['eventType'] for e in selected))},ensure_ascii=False))
print('MANIFEST HASH CHECK')
manifest=json.loads((source/'export_manifest.json').read_text(encoding='utf-8-sig'))
print(json.dumps({filename:hashlib.sha256((source/filename).read_bytes()).hexdigest()==entry.get('sha256') for filename,entry in manifest['files'].items() if entry['status']=='included'}))
print('ERROR / WARNING EVENTS')
for event in events:
    if any(part in event['eventType'].lower() for part in ('error','failed','warning','unavailable','stop','dropped')):
        print(json.dumps(event,ensure_ascii=False)[:2200])
class Sections(HTMLParser):
    def __init__(self):
        super().__init__();self.sections=[];self.current=None;self.ignore=0
    def handle_starttag(self,tag,attrs):
        if tag in ('style','script'): self.ignore+=1
        if tag=='section': self.current=[];self.sections.append(self.current)
    def handle_data(self,value):
        if self.current is not None and not self.ignore and value.strip(): self.current.append(value.strip())
    def handle_endtag(self,tag):
        if tag in ('style','script'):self.ignore-=1
        if tag=='section':self.current=None
html=Sections();html.feed((source/'dashboard.html').read_text(encoding='utf-8-sig'))
(root/'artifacts/measurement_20261212_html_text.json').write_text(json.dumps(html.sections,ensure_ascii=False,indent=2),encoding='utf-8')
