import fs from 'node:fs/promises';
const base='http://127.0.0.1:8765';
const debug='http://127.0.0.1:9339';
function connection(url) {
  const ws=new WebSocket(url), pending=new Map(); let seq=0;
  const ready=new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
  ws.onmessage=e=>{const message=JSON.parse(e.data);const p=pending.get(message.id);if(p){clearTimeout(p.timer);pending.delete(message.id);message.error?p.no(Error(message.error.message)):p.ok(message.result);}};
  return {ws, async send(method,params={}) {await ready;return new Promise((ok,no)=>{const id=++seq;const timer=setTimeout(()=>no(Error('CDP timeout '+method)),20000);pending.set(id,{ok,no,timer});ws.send(JSON.stringify({id,method,params}));});}};
}
const version=await(await fetch(debug+'/json/version')).json();
const browser=connection(version.webSocketDebuggerUrl);
const owned=[]; let page,popup;
async function evaluate(client,expression) {
  const r=await client.send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});
  if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);
  return r.result.value;
}
async function until(check) {const start=Date.now();while(Date.now()-start<25000){const result=await check();if(result)return result;await new Promise(r=>setTimeout(r,150));}throw Error('Timed out waiting for browser state');}
try {
  const created=await browser.send('Target.createTarget',{url:base});owned.push(created.targetId);
  const target=await until(async()=>(await(await fetch(debug+'/json/list')).json()).find(p=>p.id===created.targetId));
  page=connection(target.webSocketDebuggerUrl);
  await page.send('Page.enable');await page.send('Runtime.enable');
  await page.send('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
  await until(()=>evaluate(page,'typeof files !== "undefined" && files.length > 0 && state !== null'));
  await evaluate(page,'document.querySelector("[data-view=reports]").click(); document.getElementById("reportSearch").value="20261209_005947_c4201b6c/dashboard.html"; document.getElementById("reportSearch").dispatchEvent(new Event("input"))');
  const button=await until(()=>evaluate(page,'(()=>{const b=document.querySelector("#reportRows [data-file]");if(!b)return null;const r=b.getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2,id:b.dataset.file};})()'));
  await page.send('Input.dispatchMouseEvent',{type:'mousePressed',x:button.x,y:button.y,button:'left',clickCount:1});
  await page.send('Input.dispatchMouseEvent',{type:'mouseReleased',x:button.x,y:button.y,button:'left',clickCount:1});
  const newTarget=await until(async()=>(await(await fetch(debug+'/json/list')).json()).find(p=>p.type==='page' && p.id!==created.targetId && p.url===base+'/api/files/'+button.id+'/preview'));
  owned.push(newTarget.id);popup=connection(newTarget.webSocketDebuggerUrl);
  await until(()=>evaluate(popup,'document.readyState === "complete"'));
  if(!await evaluate(popup,'window.opener === null'))throw Error('Report kept access to opener');
  if(!await evaluate(page,'!document.getElementById("fileDialog").open && !document.querySelector("#fileContent iframe")'))throw Error('Report still opened in modal iframe');
  const content=await evaluate(popup,'document.body.innerText');
  if(!content.includes('Immediate aggregate enforcement validation 20ms'))throw Error('Wrong measurement opened');
  if(/Benign Baseline Summary|Deprecated Local Experiment: File Activity ML|SILRAD Process Window Aggregation/.test(content))throw Error('Excluded report sections remain');
  const response=await fetch(base+'/api/files/'+button.id+'/preview');
  const csp=response.headers.get('content-security-policy');
  if(!csp.includes('sandbox allow-scripts') || csp.includes('allow-same-origin'))throw Error('Report lost opaque-origin sandbox');
  const screenshot=await popup.send('Page.captureScreenshot',{format:'png'});
  await fs.writeFile('artifacts/export_scope_check/repaired_dashboard.png',Buffer.from(screenshot.data,'base64'));
  console.log('PASS: real report button opens a separate tab; opener=null; modal remains closed; measurement sections scoped; CSP sandbox preserved.');
} finally {
  for(const id of owned.reverse())await browser.send('Target.closeTarget',{targetId:id}).catch(()=>{});
  page?.ws.close();popup?.ws.close();browser.ws.close();
}
