import fs from 'node:fs/promises';
import crypto from 'node:crypto';
import path from 'node:path';
const base='http://127.0.0.1:8765', debug='http://127.0.0.1:9341';
const measurement='20261212_190207_demosafe_biztons_gos_tesztcsomag_55f82840';
const corrected=(await fs.readFile('artifacts/corrected_measurement_path.txt','utf8')).trim();
const relative=path.relative(process.cwd(),corrected).split(path.sep).join('/')+'/dashboard.html';
const fileId=crypto.createHash('sha256').update(relative).digest('hex').slice(0,24);
function connection(url){
  const ws=new WebSocket(url),pending=new Map();let seq=0;const errors=[];
  const ready=new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
  ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);if(p){clearTimeout(p.timer);pending.delete(m.id);m.error?p.no(Error(m.error.message)):p.ok(m.result);}}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);};
  return {ws,errors,async send(method,params={}){await ready;return new Promise((ok,no)=>{const id=++seq,timer=setTimeout(()=>no(Error('CDP timeout '+method)),25000);pending.set(id,{ok,no,timer});ws.send(JSON.stringify({id,method,params}));});}};
}
const browser=connection((await(await fetch(debug+'/json/version')).json()).webSocketDebuggerUrl);
const {targetId}=await browser.send('Target.createTarget',{url:base+'/api/files/'+fileId+'/preview'});
let page;
async function until(check){const start=Date.now();while(Date.now()-start<20000){const result=await check();if(result)return result;await new Promise(r=>setTimeout(r,100));}throw Error('Browser condition timed out');}
async function evaluate(expression){const r=await page.send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value;}
async function screenshot(name){await fs.writeFile('artifacts/'+name,Buffer.from((await page.send('Page.captureScreenshot',{format:'png'})).data,'base64'));}
try{
  const target=await until(async()=>(await(await fetch(debug+'/json/list')).json()).find(p=>p.id===targetId));
  page=connection(target.webSocketDebuggerUrl);await page.send('Runtime.enable');await page.send('Page.enable');
  await page.send('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
  await until(()=>evaluate('document.readyState === "complete" && document.body.innerText.includes('+JSON.stringify(measurement)+')'));
  await page.send('Page.bringToFront');await screenshot('measurement-20261212-dashboard-top.png');
  await evaluate('Array.from(document.querySelectorAll("section")).find(s=>s.querySelector("h2")?.textContent === "Test Summary").scrollIntoView()');
  await screenshot('measurement-20261212-dashboard-tests.png');
  const metrics=await evaluate('({width:innerWidth,scrollWidth:document.documentElement.scrollWidth,sections:Array.from(document.querySelectorAll("section h2"),h=>h.textContent),header:document.querySelector("header").innerText})');
  await page.send('Emulation.setDeviceMetricsOverride',{width:390,height:900,deviceScaleFactor:1,mobile:false});
  const mobile=await evaluate('({width:innerWidth,scrollWidth:document.documentElement.scrollWidth})');
  if(mobile.scrollWidth>mobile.width)throw Error('Mobile body overflows');
  if(!await evaluate('document.body.innerText.includes("inconclusive") && document.body.innerText.includes("Hiányos")'))throw Error('Missing integrity/no-data labels');
  console.log(JSON.stringify({desktop:metrics,mobile,errors:page.errors},null,2));
}finally{await browser.send('Target.closeTarget',{targetId}).catch(()=>{});page?.ws.close();browser.ws.close();}
