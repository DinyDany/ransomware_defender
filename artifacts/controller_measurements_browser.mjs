import fs from 'node:fs/promises';
const debug='http://127.0.0.1:9339', base='http://127.0.0.1:8765';
function connection(url) {
  const ws=new WebSocket(url),pending=new Map(),events=[];let seq=0;
  const ready=new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
  ws.onmessage=e=>{const message=JSON.parse(e.data);if(message.id){const p=pending.get(message.id);if(p){clearTimeout(p.timer);pending.delete(message.id);message.error?p.no(Error(message.error.message)):p.ok(message.result);}}else for(const handle of events)handle(message);};
  return {ws,events,async send(method,params={}){await ready;return new Promise((ok,no)=>{const id=++seq,timer=setTimeout(()=>no(Error('CDP timeout '+method)),25000);pending.set(id,{ok,no,timer});ws.send(JSON.stringify({id,method,params}));});}};
}
const browser=connection((await(await fetch(debug+'/json/version')).json()).webSocketDebuggerUrl);
const {targetId}=await browser.send('Target.createTarget',{url:base+'/#models'});
let page;
async function until(check){const start=Date.now();while(Date.now()-start<25000){const result=await check();if(result)return result;await new Promise(r=>setTimeout(r,100));}throw Error('Browser condition timed out');}
async function evaluate(expression){const r=await page.send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value;}
async function select(id,value){await evaluate('document.getElementById('+JSON.stringify(id)+').value='+JSON.stringify(value)+';document.getElementById('+JSON.stringify(id)+').dispatchEvent(new Event("change"))');}
const errors=[],requests=[];
try {
  const target=await until(async()=>(await(await fetch(debug+'/json/list')).json()).find(p=>p.id===targetId));
  page=connection(target.webSocketDebuggerUrl);
  page.events.push(message=>{if(message.method==='Runtime.exceptionThrown')errors.push(message.params.exceptionDetails.text);});
  await page.send('Runtime.enable');await page.send('Page.enable');
  await page.send('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
  await until(()=>evaluate('typeof state!=="undefined" && state!==null && measurements.modes.length===8'));
  const modes=await evaluate('measurements.modes.map(m=>({id:m.id,profiles:m.profiles,fields:m.fields}))');
  const profiles=new Set();
  for(const mode of modes){
    await select('measurementMode',mode.id);
    const actual=await evaluate('Array.from(document.getElementById("measurementProfile").options,o=>o.value)');
    if(JSON.stringify(actual)!==JSON.stringify(mode.profiles))throw Error('Wrong profile list for '+mode.id);
    for(const profile of actual)profiles.add(profile);
    const visible=await evaluate('Array.from(document.querySelectorAll("[data-measure-field]")).filter(el=>!el.hidden).map(el=>el.dataset.measureField)');
    if(JSON.stringify(visible.sort())!==JSON.stringify([...mode.fields].sort()))throw Error('Wrong settings for '+mode.id);
  }
  if(profiles.size!==9)throw Error('Some existing profiles are missing');
  await select('measurementMode','holdout_evaluation');
  if(!await evaluate('document.getElementById("startMeasurement").disabled'))throw Error('Missing holdout source was accepted');
  await page.send('Fetch.enable',{patterns:[{urlPattern:base+'/api/measurements',requestStage:'Request'}]});
  page.events.push(async message=>{
    if(message.method!=='Fetch.requestPaused')return;
    const {requestId,request}=message.params;requests.push(JSON.parse(request.postData));
    await page.send('Fetch.fulfillRequest',{requestId,responseCode:202,responseHeaders:[{name:'Content-Type',value:'application/json'}],body:Buffer.from(JSON.stringify({id:'browser_fixture',status:'queued',action:'run_measurement'})).toString('base64')});
  });
  await select('measurementMode','advanced_simulation');await select('measurementProfile','SilradProcessEvents');
  await evaluate('document.getElementById("measurementDelay").value="12";document.getElementById("measurementFileCount").value="40";document.getElementById("measurementName").value="Böngészős próba";document.getElementById("measurementForm").requestSubmit()');
  await until(()=>requests.length===1);
  if(requests[0].profile!=='SilradProcessEvents'||requests[0].worker_delay_ms!==12||requests[0].file_count!==40||requests[0].mode!=='advanced_simulation')throw Error('Incorrect measurement payload');
  await until(()=>evaluate('!pending'));
  await evaluate('view("models")');
  await select('measurementMode','observation');await select('measurementProfile','SilradProcessEventsEnforced');
  await evaluate('document.getElementById("measurementSeconds").value="7";document.getElementById("measurementForm").requestSubmit()');
  await until(()=>evaluate('document.getElementById("confirmDialog").open'));
  await evaluate('document.querySelector("#confirmDialog button[value=cancel]").click()');
  await new Promise(r=>setTimeout(r,100));
  if(requests.length!==1)throw Error('Enforcement was submitted after cancelling confirmation');
  await evaluate('document.getElementById("measurementForm").requestSubmit()');
  await until(()=>evaluate('document.getElementById("confirmDialog").open'));
  await evaluate('document.querySelector("#confirmDialog button[value=confirm]").click()');
  await until(()=>requests.length===2);
  if(requests[1].confirm_enforcement!==true||requests[1].observation_seconds!==7||'file_count' in requests[1])throw Error('Incorrect enforcement/observation settings');
  await until(()=>evaluate('!pending'));await evaluate('view("models")');
  await select('measurementMode','advanced_simulation');await select('measurementProfile','SilradProcessEvents');
  await page.send('Page.bringToFront');
  await fs.writeFile('artifacts/controller-measurement-form.png',Buffer.from((await page.send('Page.captureScreenshot',{format:'png'})).data,'base64'));
  await page.send('Emulation.setDeviceMetricsOverride',{width:390,height:900,deviceScaleFactor:1,mobile:false});
  if(!await evaluate('document.documentElement.scrollWidth <= window.innerWidth'))throw Error('Horizontal overflow on mobile');
  await fs.writeFile('artifacts/controller-measurement-mobile.png',Buffer.from((await page.send('Page.captureScreenshot',{format:'png'})).data,'base64'));
  if(errors.length)throw Error(errors.join('\n'));
  console.log('PASS: 8 measurement modes, 9 profiles, conditional fields, validated holdout source, typed HTTP payload, enforcement confirmation and cancellation, mobile layout. Requests intercepted; no simulator or enforcement ran.');
} finally {
  await browser.send('Target.closeTarget',{targetId}).catch(()=>{});page?.ws.close();browser.ws.close();
}
