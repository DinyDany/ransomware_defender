import fs from 'node:fs/promises';
import assert from 'node:assert/strict';
const base='http://127.0.0.1:8765', debug='http://127.0.0.1:9343';
function connection(url){
  const ws=new WebSocket(url),pending=new Map();let seq=0;const errors=[];
  const ready=new Promise((ok,no)=>{ws.onopen=ok;ws.onerror=no;});
  ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.id){const p=pending.get(m.id);if(p){clearTimeout(p.timer);pending.delete(m.id);m.error?p.no(Error(m.error.message)):p.ok(m.result);}}else if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.text);};
  return {ws,errors,async send(method,params={}){await ready;return new Promise((ok,no)=>{const id=++seq,timer=setTimeout(()=>no(Error('CDP timeout '+method)),15000);pending.set(id,{ok,no,timer});ws.send(JSON.stringify({id,method,params}));});}};
}
async function until(check){const start=Date.now();while(Date.now()-start<20000){const result=await check();if(result)return result;await new Promise(r=>setTimeout(r,100));}throw Error('Browser condition timed out');}
const browser=connection((await(await fetch(debug+'/json/version')).json()).webSocketDebuggerUrl);
const {targetId}=await browser.send('Target.createTarget',{url:base+'/#models'});
let page;
async function evaluate(expression){const r=await page.send('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(r.exceptionDetails)throw Error(r.exceptionDetails.exception?.description||r.exceptionDetails.text);return r.result.value;}
async function screenshot(name){await fs.writeFile('artifacts/'+name,Buffer.from((await page.send('Page.captureScreenshot',{format:'png'})).data,'base64'));}
try{
  const target=await until(async()=>(await(await fetch(debug+'/json/list')).json()).find(p=>p.id===targetId));
  page=connection(target.webSocketDebuggerUrl);await page.send('Runtime.enable');await page.send('Page.enable');
  await page.send('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
  await until(()=>evaluate('typeof state === "object" && state !== null'));
  await evaluate('stopped=true');
  await new Promise(r=>setTimeout(r,2800));
  await evaluate(`window.fixtureTask={id:'progress-browser-fixture',action:'run_measurement',title:'Biztonságos tesztcsomag · DemoSafe',kind:'task',status:'running',created_at:new Date(Date.now()-9000).toISOString(),started_at:new Date(Date.now()-9000).toISOString(),finished_at:null}; state.jobs=[window.fixtureTask]; state.busy=true`);
  const phases=['prepare','agent','measurement','drain','reports','export'];
  for(let i=0;i<phases.length;i++){
    await evaluate(`window.fixtureTask.progress={phase:${JSON.stringify(phases[i])},detail:${JSON.stringify(phases[i]==='measurement'?'benign-backup · 1/1. ismétlés':'Folyamatban: '+phases[i])},updated_at:new Date().toISOString(),current:2,total:6,unit:'teszteset'}; renderState()`);
    const result=await evaluate('({current:document.querySelector("#measurementSteps [aria-current]")?.textContent,completed:document.querySelectorAll("#measurementSteps .complete").length,visible:!$("measurementProgress").hidden,bar:$("measurementActivityBar").value,max:$("measurementActivityBar").max})');
    assert.equal(result.visible,true);assert.equal(result.completed,i);
    assert.equal(await evaluate('$("measurementResult").hidden'),true);
    if(phases[i]==='measurement'){
      assert.equal(result.bar,2);assert.equal(result.max,6);
      await screenshot('measurement-progress-desktop.png');
      await page.send('Emulation.setDeviceMetricsOverride',{width:390,height:900,deviceScaleFactor:1,mobile:false});
      assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth'),true);
      await screenshot('measurement-progress-mobile.png');
      for(const tab of ['overview','jobs','models','reports']){
        assert.equal(await evaluate(`view(${JSON.stringify(tab)}); !$("measurementProgress").hidden && $("measurementProgress").getBoundingClientRect().width > 0`),true);
      }
      await page.send('Emulation.setDeviceMetricsOverride',{width:1440,height:1100,deviceScaleFactor:1,mobile:false});
    }
  }
  await evaluate('view("models"); window.fixtureTask.progress={phase:"measurement",detail:"Események megfigyelése",duration_seconds:60,activity_started_at:new Date(Date.now()-10000).toISOString()}; renderState()');
  const before=await evaluate('$("measurementActivityBar").value');
  await new Promise(r=>setTimeout(r,1200));
  const after=await evaluate('({value:$("measurementActivityBar").value,text:$("measurementActivityValue").textContent})');
  assert.ok(after.value>before);assert.match(after.text,/Hátralévő megfigyelés/);
  await evaluate('window.fixtureTask.status="stopping"; renderState()');
  assert.equal(await evaluate('$("cancelMeasurement").disabled && $("measurementActivity").textContent.includes("Leállítás folyamatban")'),true);
  await evaluate('window.fixtureTask.status="failed"; window.fixtureTask.finished_at=new Date().toISOString(); window.fixtureTask.error="Agent indulási hiba"; measurementResult=window.fixtureTask; renderState(); renderMeasurementResult()');
  assert.equal(await evaluate('$("measurementProgress").hidden && $("measurementResultText").textContent === "Agent indulási hiba"'),true);
  await evaluate('state.jobs=[]; state.busy=false; renderState()');
  assert.equal(await evaluate('$("measurementProgress").hidden'),true);
  assert.deepEqual(page.errors,[]);
  console.log(JSON.stringify({phases:phases.length,countProgress:true,countdown:true,stopping:true,failure:true,mobileOverflow:false,errors:page.errors}));
}finally{await browser.send('Target.closeTarget',{targetId}).catch(()=>{});page?.ws.close();browser.ws.close();}
