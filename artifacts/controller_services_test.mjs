import fs from 'node:fs/promises';
const pages=await(await fetch('http://127.0.0.1:9222/json/list')).json();
const target=pages.find(p=>p.type==='page' && p.url.startsWith('http://127.0.0.1:8765'));
const ws=new WebSocket(target.webSocketDebuggerUrl);await new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
let id=1;const pending=new Map();ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);if(p){clearTimeout(p.timer);pending.delete(m.id);m.error?p.no(Error(m.error.message)):p.ok(m.result);}}};
const send=(method,params={})=>new Promise((ok,no)=>{const n=id++;const timer=setTimeout(()=>no(Error('CDP timeout')),20000);pending.set(n,{ok,no,timer});ws.send(JSON.stringify({id:n,method,params}));});
async function evaluate(expression){const r=await send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value;}
async function until(expression,timeout=20000){const t=Date.now();while(Date.now()-t<timeout){if(await evaluate(expression))return;await new Promise(r=>setTimeout(r,200));}throw Error('Timeout: '+expression);}
const click=selector=>evaluate(`document.querySelector(${JSON.stringify(selector)}).click()`);
await send('Runtime.enable');await send('Page.enable');await send('Emulation.setDeviceMetricsOverride',{width:1440,height:1080,deviceScaleFactor:1,mobile:false});await send('Page.reload',{ignoreCache:true});
await until(`document.querySelector('#connection').textContent.includes('aktív')`);
await click('.nav-item[data-view="overview"]');await click('#startApi');
await until(`document.querySelector('#apiBadge').textContent==='Modell betöltve'`,30000);
console.log('API started through UI');
await click('#startAgent');
await until(`document.querySelector('#agentBadge').textContent==='Folyamat fut' || document.querySelector('#recentJobs').textContent.includes('Hibás')`,45000);
const snapshot=await evaluate(`JSON.stringify(state)`);
const s=JSON.parse(snapshot);if(!s.agent){const failed=s.jobs.find(j=>j.status==='failed');console.log('Build or launch error:',failed?.error);console.log(await evaluate(`fetch('/api/jobs/${failed?.id}/log').then(r=>r.json()).then(r=>r.text)`));throw Error('Agent failed to start');}
console.log('Agent started through UI; PID:',s.agent.pid);
if(!await evaluate(`document.querySelector('#stopApi').disabled`))throw Error('API dependency guard missing');
const screenshot=await send('Page.captureScreenshot',{format:'png'});await fs.writeFile('artifacts/controller-running.png',Buffer.from(screenshot.data,'base64'));
await click('#stopAgent');await until(`document.querySelector('#agentBadge').textContent==='Nincs elindítva'`);
console.log('Agent stopped; API remains ready:',await evaluate(`document.querySelector('#apiBadge').textContent==='Modell betöltve'`));
await click('#stopApi');await until(`document.querySelector('#apiBadge').textContent==='Nincs elindítva'`);
console.log('API stopped through UI');ws.close();
