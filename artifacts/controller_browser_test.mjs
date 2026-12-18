import fs from 'node:fs/promises';
const pages=await(await fetch('http://127.0.0.1:9222/json/list')).json();
const target=pages.find(p=>p.type==='page' && p.url.startsWith('http://127.0.0.1:8765'));
if(!target)throw Error('Controller tab missing');
const ws=new WebSocket(target.webSocketDebuggerUrl);
await new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
let next=1;const pending=new Map(),errors=[];
ws.onmessage=event=>{const message=JSON.parse(event.data);if(message.id){const p=pending.get(message.id);if(p){clearTimeout(p.timer);pending.delete(message.id);message.error?p.no(Error(message.error.message)):p.ok(message.result);}}else if(message.method==='Runtime.exceptionThrown'){errors.push(message.params.exceptionDetails.text);}};
function send(method,params={}){return new Promise((ok,no)=>{const id=next++;const timer=setTimeout(()=>{pending.delete(id);no(Error('CDP timeout: '+method));},25000);pending.set(id,{ok,no,timer});ws.send(JSON.stringify({id,method,params}));});}
async function evaluate(expression){const r=await send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value;}
async function until(expression,timeout=15000){const start=Date.now();while(Date.now()-start<timeout){if(await evaluate(expression))return;await new Promise(r=>setTimeout(r,150));}throw Error('Condition timeout: '+expression);}
async function click(selector){await evaluate(`document.querySelector(${JSON.stringify(selector)}).click()`);}
async function screenshot(name){const {data}=await send('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});await fs.writeFile('artifacts/'+name,Buffer.from(data,'base64'));}
await send('Runtime.enable');await send('Page.enable');
await send('Emulation.setDeviceMetricsOverride',{width:1440,height:1080,deviceScaleFactor:1,mobile:false});
await send('Page.reload',{ignoreCache:true});
await until(`document.querySelector('#connection').textContent.includes('aktív')`);
console.log('Overview:',await evaluate(`JSON.stringify({datasets:document.querySelector('#datasetCount').textContent,features:document.querySelector('#featureCount').textContent})`));
await screenshot('controller-overview.png');
await click('.nav-item[data-view="models"]');
await until(`document.querySelector('#modelMetrics').textContent.includes('4,62')`);
console.log('Model metrics correct');await screenshot('controller-models.png');
await click('.nav-item[data-view="data"]');
await until(`document.querySelector('#rowCount').textContent.includes('196')`,25000);
const predictionId=await evaluate(`Array.from(document.querySelector('#tableFile').options).find(o=>o.textContent.includes('generalization_v3_predictions')).value`);
await evaluate(`{let el=document.querySelector('#tableFile');el.value=${JSON.stringify(predictionId)};el.dispatchEvent(new Event('change'));}`);
await until(`document.querySelector('#dataTable').textContent.includes('predicted')`);
await evaluate(`for (const [id,value] of [['partitionFilter','test'],['methodFilter','selected'],['outcomeFilter','fn']]){document.getElementById(id).value=value;}document.getElementById('outcomeFilter').dispatchEvent(new Event('change'));`);
await until(`document.querySelector('#rowCount').textContent.includes('/ 62')`);
console.log('Filtered FN rows:',await evaluate(`document.querySelector('#rowCount').textContent`));await screenshot('controller-data.png');
await click('#nextPage');await until(`document.querySelector('#rowCount').textContent.startsWith('51')`);
console.log('Pagination correct');
await click('.nav-item[data-view="reports"]');
await evaluate(`document.querySelector('#reportSearch').value='logs/dashboard.html';document.querySelector('#reportSearch').dispatchEvent(new Event('input'));`);
await click('#reportRows [data-file]');
await until(`document.querySelector('#fileDialog').open && document.querySelector('#fileContent iframe')?.getAttribute('sandbox')==='allow-scripts'`);
console.log('Legacy dashboard preview opened in sandbox');await screenshot('controller-report.png');await click('#closeFile');
await click('.nav-item[data-view="jobs"]');await click('#actions [data-action="python_tests"]');
await until(`document.querySelector('#jobRows').textContent.includes('Sikeres')`,25000);
await until(`document.querySelector('#jobLog').textContent.includes('Ran 33 tests')`,25000);
console.log('UI-launched Python suite succeeded');await screenshot('controller-jobs.png');
await send('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
await click('.nav-item[data-view="overview"]');
console.log('Mobile overflow:',await evaluate(`document.documentElement.scrollWidth > innerWidth`));await screenshot('controller-mobile.png');
console.log('Runtime errors:',JSON.stringify(errors));
if(errors.length)throw Error('Unexpected browser runtime errors');
ws.close();
