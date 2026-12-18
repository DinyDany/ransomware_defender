import fs from 'node:fs/promises';
const pages=await(await fetch('http://127.0.0.1:9339/json/list')).json();
const target=pages.find(p=>p.type==='page' && p.url.startsWith('http://127.0.0.1:8765'));
if(!target)throw Error('Missing controller page');
const ws=new WebSocket(target.webSocketDebuggerUrl);
await new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
let sequence=1;const pending=new Map(),errors=[];
ws.onmessage=event=>{const message=JSON.parse(event.data);if(message.id){const p=pending.get(message.id);if(p){clearTimeout(p.timer);pending.delete(message.id);message.error?p.no(Error(message.error.message)):p.ok(message.result);}}else if(message.method==='Runtime.exceptionThrown'){errors.push(message.params.exceptionDetails.exception?.description || message.params.exceptionDetails.text);}};
function send(method,params={}){return new Promise((ok,no)=>{const id=sequence++;const timer=setTimeout(()=>no(Error('CDP timeout: '+method)),25000);pending.set(id,{ok,no,timer});ws.send(JSON.stringify({id,method,params}));});}
async function evaluate(expression){const r=await send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value;}
async function until(expression,timeout=20000){const start=Date.now();while(Date.now()-start<timeout){if(await evaluate(expression))return;await new Promise(r=>setTimeout(r,150));}throw Error('Condition timeout: '+expression);}
async function click(selector){await evaluate(`document.querySelector(${JSON.stringify(selector)}).click()`);}
async function shot(name){const {data}=await send('Page.captureScreenshot',{format:'png'});await fs.writeFile('artifacts/'+name,Buffer.from(data,'base64'));}
await send('Runtime.enable');await send('Page.enable');await send('Page.bringToFront');
await send('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
await send('Page.reload',{ignoreCache:true});
await until(`typeof state!=='undefined' && state!==null && document.getElementById('activeModel').textContent.includes('188')`);
if(await evaluate(`!!document.querySelector('.dot,.brand-mark,.avatar,.eyebrow,.quick-card')`))throw Error('Decorative elements remain');
if(await evaluate(`/szakdolgoz|Minden mérés egy helyen/.test(document.body.innerText)`))throw Error('Unwanted copy remains');
console.log('Plain UI and model summary loaded');await shot('controller-clean-overview.png');
await click('.nav-item[data-view="models"]');
if(!await evaluate(`document.querySelector('#modelMetrics').textContent.includes('4,62') && document.querySelector('.comparison-table').textContent.includes('7,69')`))throw Error('Metrics mismatch');
await shot('controller-clean-models.png');
await click('.nav-item[data-view="jobs"]');
if(!await evaluate(`document.querySelectorAll('.action-row').length===8`))throw Error('Missing actions');
await shot('controller-clean-jobs.png');
await click('.nav-item[data-view="data"]');
await until(`document.querySelector('#dataTable table')`);
const predictionId=await evaluate(`Array.from(document.querySelector('#tableFile').options).find(o=>o.textContent.includes('generalization_v3_predictions')).value`);
await evaluate(`{let el=document.querySelector('#tableFile');el.value=${JSON.stringify(predictionId)};el.dispatchEvent(new Event('change'));}`);
await until(`document.querySelector('#dataTable').textContent.includes('predicted')`);
await evaluate(`for(const [id,value] of [['partitionFilter','test'],['methodFilter','selected'],['outcomeFilter','fn']])document.getElementById(id).value=value;document.querySelector('#outcomeFilter').dispatchEvent(new Event('change'));`);
await until(`document.querySelector('#rowCount').textContent.includes('/ 62')`);
await click('#nextPage');await until(`document.querySelector('#rowCount').textContent.startsWith('51')`);
console.log('Metrics, actions, CSV filters and pagination work');
await shot('controller-clean-data.png');
await click('.nav-item[data-view="reports"]');
await evaluate(`document.querySelector('#reportSearch').value='logs/dashboard.html';document.querySelector('#reportSearch').dispatchEvent(new Event('input'));`);
await click('#reportRows [data-file]');
await until(`document.querySelector('#fileDialog').open && document.querySelector('#fileContent iframe')?.getAttribute('sandbox')==='allow-scripts'`);
await click('#closeFile');console.log('Report preview works');
await click('.nav-item[data-view="jobs"]');
await click('#actions [data-action="python_tests"]');
await until(`state?.jobs.find(j=>j.id===selectedLog)?.status==='succeeded'`,25000);
await until(`document.querySelector('#jobLog').textContent.includes('Ran 39 tests')`,25000);
console.log('Test action and log view work');
await send('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
for(const name of ['overview','jobs','models','data','reports']){
 await click(`.nav-item[data-view="${name}"]`);
 if(await evaluate(`document.documentElement.scrollWidth>innerWidth`))throw Error('Mobile overflow: '+name);
}
await click('.nav-item[data-view="overview"]');await shot('controller-clean-mobile.png');
console.log('All five views fit the mobile viewport');
if(errors.length)throw Error(JSON.stringify(errors));console.log('No JavaScript runtime errors');
await send('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
ws.close();
