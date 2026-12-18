"use strict";
const $ = id => document.getElementById(id);
const esc = value => String(value ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
const number = value => Number(value ?? 0).toLocaleString("hu-HU");
const percent = value => `${(100 * Number(value ?? 0)).toLocaleString("hu-HU", {minimumFractionDigits:2, maximumFractionDigits:2})}%`;
const date = (value, seconds = false) => value ? new Date(typeof value === "number" ? value * 1000 : value).toLocaleString("hu-HU", {timeZone:"Europe/Budapest", month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",second:seconds ? "2-digit" : undefined}) : "—";
const names = {overview:"Áttekintés",jobs:"Műveletek",models:"Mérések",data:"Adatok",reports:"Riportok"};
const statuses = {queued:["Várakozik","warning"],running:["Fut","good"],stopping:["Leállítás…","warning"],succeeded:["Sikeres","good"],failed:["Hibás","bad"],cancelled:["Leállítva","neutral"],interrupted:["Megszakadt","warning"]};
let token = "", files = [], reportFiles = [], experiments = [], actions = [], runs = [], state = null, activeTaskId = null, offset = 0, tableResult = null;
let stopped = false, pending = false, reportLimit = 50, tableSequence = 0, failureShown = false, toastTimer;
let currentView = "overview";
let measurements = {modes:[],profiles:[]}, measurementResult = null;
let replayLoading = false, replayError = "";
const measurementPhases = [["prepare","Előkészítés"],["agent","Agent indítása"],["measurement","Mérés"],["drain","Feldolgozás lezárása"],["reports","Kiértékelés"],["export","Export"]];
const comparisonModes = ["model_comparison", "cluster_model_comparison"];
const offlineModes = ["silrad_replay", "holdout_evaluation", ...comparisonModes];
let progressTask = null, stateSequence = 0;

async function api(path, body) {
  const options = {headers:{}};
  if (body !== undefined) {
    options.method = "POST";
    options.headers = {"Content-Type":"application/json", "X-Controller-Token":token};
    options.body = JSON.stringify(body);
  }
  const response = await fetch(path, options);
  const data = await response.json();
  if (!response.ok) throw new Error(typeof data.detail === "string" ? data.detail : "A kérés nem teljesíthető. Ellenőrizd a kiválasztott műveletet.");
  return data;
}
function toast(text) { clearTimeout(toastTimer); $("toast").textContent = text; $("toast").hidden = false; toastTimer = setTimeout(() => $("toast").hidden = true, 7000); }
function view(name, updateHash = true) {
  if (!(name in names)) name = "overview";
  currentView = name;
  document.querySelectorAll(".view").forEach(el => el.classList.toggle("active", el.id === name));
  document.querySelectorAll(".nav-item").forEach(el => {el.classList.toggle("active", el.dataset.view === name); if(el.dataset.view === name) el.setAttribute("aria-current","page"); else el.removeAttribute("aria-current");});
  $("pageLabel").textContent = names[name];
  document.title = `${names[name]} – Ransomware Defender`;
  if (updateHash) history.replaceState(null,"",`#${name}`);
  if (name === "data" && !tableResult) loadTable();
}
function confirmAction(title, text, accept = "Folytatás") {
  $("confirmTitle").textContent = title; $("confirmText").textContent = text;
  $("confirmDialog").querySelector('[value="confirm"]').textContent = accept;
  const dialog = $("confirmDialog"); dialog.returnValue = "cancel"; dialog.showModal();
  return new Promise(resolve => dialog.addEventListener("close", () => resolve(dialog.returnValue === "confirm"), {once:true}));
}
function metric(label, value, caption) { return `<div><div class="metric-label">${esc(label)}</div><div class="metric-number">${esc(value)}</div><div class="metric-caption">${esc(caption)}</div></div>`; }
function jobTitle(job) { return actions.find(action => action.id === job.action)?.title || job.title; }

function renderCatalog() {
  reportFiles = orderReports(files);
  const priorHoldout = $("measurementHoldout").value;
  $("measurementHoldout").innerHTML = '<option value="">Válassz mérést</option>' + runs.filter(run=>run.has_holdout).map(run=>`<option value="${run.id}">${esc(run.name)}</option>`).join("");
  if(runs.some(run=>run.id===priorHoldout && run.has_holdout)) $("measurementHoldout").value=priorHoldout;
  const previousSource = $("exportSource").value;
  $("exportSource").innerHTML = runs.map(run => `<option value="${run.id}">${esc(run.name)}${run.event_bytes ? ` · ${(run.event_bytes/1e6).toFixed(1)} MB eseménynapló` : ""}</option>`).join("");
  if(runs.some(r=>r.id===previousSource)) $("exportSource").value=previousSource;
  renderSourceNote();
  const previous = $("tableFile").value;
  const csv = files.filter(f => f.suffix === ".csv" && (f.kind === "dataset" || f.path.startsWith("ml-python/reports/") || f.name === "predictions.csv"));
  $("tableFile").innerHTML = csv.map(f => `<option value="${f.id}">${esc(f.kind === "dataset" ? "SILRAD · " : "Predikció / riport · ")}${esc(f.name)}${f.path.startsWith("artifacts/") || f.path.startsWith("logs/runs/") ? ` · ${esc(f.path.split("/").at(-2))}` : ""}</option>`).join("");
  if (csv.some(f => f.id === previous)) $("tableFile").value = previous;
  else { const all = csv.find(f => f.name === "fasttext-all-nofamily.csv"); if(all) $("tableFile").value = all.id; }
  renderExperimentOptions();
  renderReports();
}
async function refreshCatalog() {
  const data = await api("/api/catalog"); files = data.files; experiments = data.experiments; runs = data.runs; renderCatalog();
}
function renderActions() {
  const groups = [...new Set(actions.map(action => action.group))];
  $("actions").innerHTML = groups.map(group => `<section class="action-group"><h2>${esc(group)}</h2>${actions.filter(a => a.group === group).map(action => `<div class="action-row"><h3>${esc(action.title)}</h3><p>${esc(action.description)}</p><button class="button secondary" data-action="${esc(action.id)}">${action.id.startsWith("export_") ? "Forrásválasztás" : "Indítás"}</button></div>`).join("")}</section>`).join("");
}
let displayedDetections = "";
function renderDetections(live) {
  const detections = Array.isArray(live.recent_detections) ? live.recent_detections.slice(0, 10)
    : live.last_detection ? [live.last_detection] : [];
  const key = JSON.stringify([live.session, detections]);
  if (key === displayedDetections) return;
  const list = $("recentDetections");
  $("noDetections").hidden = detections.length > 0;
  list.hidden = !detections.length;
  list.innerHTML = detections.map(event => {
    const block = event.decision === "block";
    return `<li>
      <time class="muted" datetime="${esc(event.at)}">${date(event.at, true)}</time>
      <span class="detection-name">${esc(event.name || "Ismeretlen folyamat")}</span>
      <span class="muted">PID ${esc(event.pid)}</span>
      <span class="badge ${block ? "bad" : "warning"}">${block ? "Blokkolási javaslat" : "Figyelmeztetés"}</span>
      <span class="detection-score"><span class="sr-only">Modellpontszám </span>${percent(event.probability)}</span>
    </li>`;
  }).join("");
  displayedDetections = key;
}
function renderLive(live, startedAt) {
  $("liveAgent").hidden = !live;
  if (!live) return;
  $("liveSince").textContent = "Indítás · " + date(startedAt);
  for (const key of ["received","scored","warnings","blocks","terminated"]) {
    $("live" + key[0].toUpperCase() + key.slice(1)).textContent = number(live[key]);
  }
  const issues = [];
  if (live.unavailable) issues.push("Sikertelen kiértékelések · " + number(live.unavailable));
  if (live.unconfirmed) issues.push("Elutasított vagy nem igazolt leállítások · " + number(live.unconfirmed));
  $("liveExceptions").hidden = !issues.length;
  $("liveExceptions").textContent = issues.join(" / ");
  renderDetections(live);
  const last = live.last_termination;
  $("terminationRow").hidden = !last;
  $("lastTermination").textContent = last ? [date(last.at, true),last.name || "Ismeretlen folyamat","PID " + last.pid].join(" · ") : "";
}

function renderAgent(agent, build, ready) {
  const choice = $("enforceAgent"), current = agent || build, live = agent?.live;
  const external = ready && !state.api.owned;
  const canEnforce = ready && !external && !state.api.restart_needed && state.api.model_id==="random_forest";
  if (current || !canEnforce) choice.checked = false;
  choice.disabled = pending || !!current || !canEnforce;
  $("enforcementChoice").hidden = !!current;
  const enforce = current ? current.enforce : choice.checked;
  const stopping = current?.status === "stopping";
  let issue = "", description = "", status = "Leállítva", style = "neutral";
  if (!current) {
    description = !ready ? "Az indításhoz a modell API szükséges."
      : external ? "Külső API-val csak megfigyelés érhető el."
      : state.api.model_id!=="random_forest" ? "Ezzel a modellel csak megfigyelés érhető el."
      : enforce ? "Csak elkülönített tesztgépen." : "Megfigyelő mód";
  } else {
    description = enforce ? "Automatikus folyamatleállítás · labor" : "Megfigyelő mód";
    style = "warning";
    if (stopping) status = "Leállítás…";
    else if (build && !agent) status = "Fordítás…";
    else if (!live && !agent.status_missing) status = "Indul…";
    else {
      if (!live) issue = "Nincs friss állapotjelentés. Az agent működése nem ellenőrizhető.";
      else if (!live.sysmon && live.processing_error) issue = "A Sysmon-figyelés leállt. Ellenőrizd a napló elérhetőségét és az olvasási jogosultságot.";
      else if (live.processing_error) issue = "Eseményfeldolgozási hiba. Az adatok hiányosak lehetnek." +
        (enforce ? " A folyamatleállítás az agent újraindításáig szünetel." : "");
      else if (!ready || live.model_error) issue = "A modell kiértékelése nem érhető el. Ellenőrizd az API-t.";
      if (issue) { status = "Hiba"; style = "bad"; }
      else if (!live.sysmon) status = "Indul…";
      else { status = "Figyel"; style = "good"; }
    }
  }
  $("agentBadge").className = "badge " + style;
  $("agentBadge").textContent = status;
  $("agentDescription").textContent = description;
  $("agentIssue").hidden = !issue;
  $("agentIssue").textContent = issue;
  $("startAgent").disabled = pending || !ready || !!current || state.busy;
  $("stopAgent").disabled = pending || !current || stopping;
  renderLive(!stopping && live && (live.sysmon || live.received) ? live : null, agent?.started_at);
}

function renderState() {
  if (!state) return;
  const service = state.api, agent = state.agent;
  const apiJob = state.jobs.find(j => j.service === "api" && ["queued","running","stopping"].includes(j.status));
  const agentBuild = state.jobs.find(j => j.action === "build_agent" && ["queued","running","stopping"].includes(j.status));
  const ready = service.healthy && service.representation === "silrad_process_events_v2";
  $("apiBadge").className = `badge ${ready ? "good" : apiJob || service.running ? "warning" : "neutral"}`;
  $("apiBadge").textContent = ready ? "Fut" : apiJob ? "Indul…" : service.running ? "Modellhiba" : "Leállítva";
  $("apiDescription").textContent = service.error || (service.running && !service.owned ? "Az API-t külső program indította." : "");
  $("apiDescription").hidden = !$("apiDescription").textContent;
  $("apiMeta").textContent = "127.0.0.1:8000";
  if(service.running && service.model_id)$("apiModel").value=service.model_id;
  $("apiModel").disabled = pending || state.busy || service.running || !!apiJob;
  $("startApi").disabled = $("apiModel").disabled || !$("apiModel").value;
  $("stopApi").disabled = pending || !service.owned || !!agent || !!agentBuild || state.jobs.some(j=>j.action==="run_measurement" && ["queued","running","stopping"].includes(j.status));
  renderAgent(agent,agentBuild,ready);
  $("restartNotice").hidden = !service.restart_needed;
  const representation = state.model.representation?.replace("silrad_process_events_v", "SILRAD v");
  $("activeModel").textContent = representation ? [representation,service.running && measurements.models.find(m=>m.id===service.model_id)?.title,number(state.model.feature_count)+" jellemző"].filter(Boolean).join(" · ") : "Nincs modellfájl";
  $("navRunning").hidden = !state.busy;
  document.querySelectorAll("[data-action]").forEach(button => button.disabled = pending || state.busy || (["train_v2","train_variants"].includes(button.dataset.action) && (service.running || !!apiJob || !!agent)));
  const task = state.jobs.find(job => job.kind === "task" && ["queued","running","stopping"].includes(job.status));
  $("currentTask").hidden = !task || task.action === "run_measurement";
  if (task) {
    const anchor = task.action.startsWith("export_") ? document.querySelector(".export-buttons") : $("actions");
    if ($("currentTask").previousElementSibling !== anchor) anchor.after($("currentTask"));
    activeTaskId = task.id;
    $("currentTaskName").textContent = jobTitle(task);
    const [label, style] = statuses[task.status];
    $("currentTaskStatus").textContent = label;
    $("currentTaskStatus").className = `badge ${style}`;
    $("cancelTask").dataset.jobId = task.id;
    $("cancelTask").disabled = pending || task.status === "stopping";
  }
  renderMeasurementProgress(task?.action === "run_measurement" ? task : null);
  renderMeasurementResult();
  $("connection").hidden = true;
  renderMeasurementState();
}

function renderMeasurementProgress(task) {
  progressTask = task;
  $("measurementProgress").hidden = !task;
  updateEvaluationVisibility();
  if(!task)return;
  const phases = task.measurement_mode==="holdout_evaluation" ? [["prepare","Adatok"],["measurement","Kiértékelés"],["export","Export"]] :
    task.measurement_mode==="cluster_model_comparison" ? [["prepare","Felosztás"],["agent","Ablakok"],["measurement","Tanítás és kalibráció"],["drain","Pontozás"],["reports","Ellenőrzés"],["export","Export"]] :
    task.measurement_mode==="model_comparison" ? [["prepare","Adatok"],["agent","Ablakok"],["measurement","Pontozás"],["drain","Ellenőrzés"],["reports","Kiértékelés"],["export","Export"]] : measurementPhases;
  const phase = phases.findIndex(([id])=>id===task.progress?.phase);
  const current = Math.max(0,phase);
  $("measurementProgressTitle").textContent=jobTitle(task);
  const steps=phases.map(([,label],i)=>`<li class="${i<current ? "complete" : i===current ? "current" : ""}"${i===current ? ' aria-current="step"' : ""} aria-label="${esc(label)}: ${i<current ? "kész" : i===current ? "folyamatban" : "hátravan"}">${i<current ? "✓" : i+1} ${esc(label)}</li>`).join("");
  if($("measurementSteps").innerHTML !== steps)$("measurementSteps").innerHTML=steps;
  const detail=task.progress?.detail || (task.status === "queued" ? "Indításra vár" : "Mérés előkészítése");
  const activity=task.status === "stopping" ? `Leállítás folyamatban · ${detail}` : detail;
  if($("measurementActivity").textContent !== activity)$("measurementActivity").textContent=activity;
  $("cancelMeasurement").dataset.jobId=task.id;
  $("cancelMeasurement").disabled=pending || task.status === "stopping";
  renderMeasurementClock();
}
function duration(seconds) {
  seconds=Math.max(0,Math.floor(seconds));
  return `${Math.floor(seconds/60)}:${String(seconds%60).padStart(2,"0")}`;
}
function renderMeasurementClock() {
  if(!progressTask)return;
  const elapsed=(Date.now()-new Date(progressTask.started_at || progressTask.created_at).getTime())/1000;
  $("measurementElapsed").textContent=Number.isFinite(elapsed) ? `Eltelt: ${duration(elapsed)}` : "";
  const p=progressTask.progress || {}, total=Number(p.total), current=Number(p.current), seconds=Number(p.duration_seconds);
  const hasCount=Number.isFinite(total) && total>0 && Number.isFinite(current) && current>=0;
  const activityElapsed=(Date.now()-new Date(p.activity_started_at).getTime())/1000;
  const hasTimer=seconds>0 && Number.isFinite(activityElapsed);
  $("measurementActivityCount").hidden=!(hasCount || hasTimer);
  if(hasTimer) {
    $("measurementActivityBar").max=seconds;
    $("measurementActivityBar").value=Math.min(seconds,Math.max(0,activityElapsed));
    $("measurementActivityValue").textContent=`Hátralévő megfigyelés: ${duration(seconds-activityElapsed)}`;
  } else if(hasCount) {
    $("measurementActivityBar").max=total;
    $("measurementActivityBar").value=Math.min(current,total);
    $("measurementActivityValue").textContent=`${number(current)} / ${number(total)} ${p.unit || "feladat"} kész`;
  }
}
setInterval(renderMeasurementClock,1000);
async function refreshState() {
  const sequence = ++stateSequence;
  const prior = state;
  const finished = new Set((prior?.jobs || []).filter(j=>j.finished_at).map(j=>j.id));
  const next = await api("/api/state");
  if (sequence !== stateSequence) return;
  state = next;
  if(state.jobs.some(j=>["train_v2","train_variants"].includes(j.action) && j.finished_at && !finished.has(j.id)) && prior){
    measurements=await api("/api/measurements/options");
    renderModelOptions();
    delete $("measurementReplay").dataset.ready;
    if($("measurementMode").value==="silrad_replay")loadReplayGroups();
  }
  const completed = state.jobs.find(job => job.id === activeTaskId && job.finished_at);
  if (completed) {
    activeTaskId = null;
    if (completed.action.startsWith("export_") && completed.status === "succeeded") {
      // A measurement link filters by its source directory, but exports live in a separate directory.
      const source = runs.find(run => run.id === $("exportSource").value);
      if (source?.path.startsWith("logs/runs/") && $("reportSearch").value === source.path) $("reportSearch").value = "";
    }
    const result = completed.status === "failed" ? "Nem sikerült." : completed.status === "cancelled" ? "Leállítva." : "Elkészült.";
    toast(completed.action === "build_agent" && completed.error ? completed.error : `${jobTitle(completed)}: ${result}`);
    if(completed.action === "run_measurement") {measurementResult=completed; renderMeasurementResult();}
  }
  if (prior && state.jobs.some(j => j.service === "agent" && j.status === "failed" && !finished.has(j.id))) {
    toast("Az agent hibával leállt. Ellenőrizd a profil és a Sysmon beállításait.");
  }
  if(!prior) {
    measurementResult=state.jobs.find(job=>job.action==="run_measurement" && job.finished_at) || null;
    if(["silrad_replay",...comparisonModes].includes(measurementResult?.measurement_mode)){
      $("measurementMode").value=measurementResult.measurement_mode;
      if(measurementResult.measurement_model)$("measurementModel").value=measurementResult.measurement_model;
      selectMeasurementMode();
    }
    renderMeasurementResult();
  }
  renderState(); failureShown = false;
  if (prior && state.jobs.some(j=>j.finished_at && !finished.has(j.id))) {
    await refreshCatalog();
    if (completed?.status==="succeeded" && comparisonModes.includes(completed.measurement_mode) &&
        $("measurementMode").value===completed.measurement_mode) {
      renderExperimentOptions(completed.measurement_source);
    }
  }
}

function renderModelOptions(){
  for(const id of ["apiModel","measurementModel"]){
    const select=$(id), previous=select.value;
    select.innerHTML=measurements.models.map(m=>`<option value="${esc(m.id)}" ${m.available?"":"disabled"}>${esc(m.title)}${m.available?"":" (hiányzik)"}</option>`).join("");
    if(measurements.models.some(m=>m.id===previous && m.available))select.value=previous;
  }
}
function renderMeasurementOptions() {
  renderModelOptions();
  $("measurementMode").innerHTML=measurements.modes.map(mode=>`<option value="${mode.id}">${esc(mode.title)}</option>`).join("");
  selectMeasurementMode();
}
async function loadReplayGroups() {
  const select=$("measurementReplay");
  if(replayLoading || select.dataset.ready)return;
  replayLoading=true; replayError="";
  select.replaceChildren(new Option("Tesztcsoportok betöltése…",""));
  try {
    const groups=await api("/api/measurements/replay-groups");
    const positives=groups.filter(g=>g.label===1).length;
    select.replaceChildren(new Option(`Teljes teszthalmaz (${groups.length} csoport)`,""),
      ...groups.map(g=>new Option(`${g.id} · ${g.label===1 ? "Rosszindulatú" : "Jóindulatú"} · ${number(g.events)} esemény`,g.id)));
    select.dataset.ready="true";
    select.dataset.summary=`${positives} rosszindulatú és ${groups.length-positives} jóindulatú csoport`;
    if(measurementResult?.replay?.selected_group && groups.some(g=>g.id===measurementResult.replay.selected_group))
      select.value=measurementResult.replay.selected_group;
  } catch(error) {
    replayError=error.message;
    select.replaceChildren(new Option("Nem elérhető",""));
  } finally {replayLoading=false;renderMeasurementState();}
}
function selectMeasurementMode() {
  const mode=measurements.modes.find(m=>m.id===$("measurementMode").value);
  if(!mode)return;
  const previous=$("measurementProfile").value;
  $("measurementProfile").innerHTML=mode.profiles.map(id=>`<option value="${id}">${esc(id)}</option>`).join("");
  if(mode.profiles.includes(previous))$("measurementProfile").value=previous;
  else if(mode.id === "observation")$("measurementProfile").value="SilradProcessEvents";
  document.querySelectorAll("[data-measure-field]").forEach(field=>{
    field.hidden=!mode.fields.includes(field.dataset.measureField);
    field.querySelectorAll("input,select").forEach(input=>input.disabled=field.hidden);
  });
  const offline=offlineModes.includes(mode.id);
  $("measurementMode").closest(".measurement-grid").classList.toggle("comparison-mode",comparisonModes.includes(mode.id));
  renderExperimentOptions(measurementResult?.measurement_source);
  $("measurementChecks").hidden=offline;
  $("measurementSettings").hidden=offline;
  $("measurementTimeout").disabled=offline;
  if(mode.id==="silrad_replay" && mode.available)loadReplayGroups();
  renderMeasurementResult();
  renderMeasurementState();
}
function renderMeasurementState() {
  const mode=measurements.modes.find(m=>m.id===$("measurementMode").value);
  const profile=measurements.profiles.find(p=>p.id===$("measurementProfile").value);
  let error=mode?.error || profile?.error || "";
  if(mode?.id === "holdout_evaluation" && !$("measurementHoldout").value)error=error || "Válassz mentett holdout-mérést.";
  const replay=mode?.id==="silrad_replay";
  const compare=comparisonModes.includes(mode?.id);
  const saved=mode?.id==="holdout_evaluation";
  const chooseModel=!compare && profile?.id==="SilradProcessEvents";
  $("measurementModelField").hidden=!chooseModel;
  $("measurementProfile").parentElement.hidden=compare || saved;
  if(chooseModel && state?.api.running && state.api.model_id)$("measurementModel").value=state.api.model_id;
  $("measurementModel").disabled=!chooseModel || !!state?.api.running;
  if(chooseModel && !$("measurementModel").value)error=error || "Nincs elérhető modell.";
  if(!compare && profile?.id==="SilradProcessEventsEnforced" && state?.api.running && state.api.model_id!=="random_forest")error="Ehhez a profilhoz a Random Forest modellt indítsd el.";
  if(replay)error=error || replayError;
  else if(!compare && !saved && state?.agent)error="Mérés előtt állítsd le az agentet.";
  const protocol=mode?.id.startsWith("holdout_") ? "Korábbi File Activity modell · szimulátoros holdout" : profile?.representation === "silrad_process_events_v2" ? "SILRAD folyamatmodell v2" : "Korábbi 36 mezős modell";
  const scope=profile?.scope === "FullMachineLab" ? "teljes gép" : "mérésenként külön tesztkönyvtár";
  $("measurementProfileNote").textContent=profile ? `${protocol} · ${scope} · ${profile.dry_run ? "DryRun" : "Folyamatleállítás engedélyezett"}` : "";
  if(replay){
    const select=$("measurementReplay");
    select.disabled=replayLoading || !!error;
    const summary=select.value ? "" : select.dataset.summary;
    $("measurementProfileNote").textContent=["SILRAD v2",summary,"Csak visszajátszás, beavatkozás nélkül"].filter(Boolean).join(" · ");
  }
  if(compare)$("measurementProfileNote").textContent=mode.id==="cluster_model_comparison"
    ? "Három modell újratanítása elkülönített eseménysorokon. Az API modelljei változatlanok."
    : "Random Forest · Extra Trees · HistGradientBoosting · GUID-felosztás, mentett modellek";
  if(saved)$("measurementProfileNote").textContent="Mentett File Activity adatok · offline";
  $("measurementError").textContent=error; $("measurementError").hidden=!error;
  $("startMeasurement").disabled=pending || !state || state.busy || !mode || !profile || !!error || !mode.available || !profile.available || (replay && replayLoading);
}
function replayResultText(result) {
  const replay=result.replay;
  if(replay.selected_group){
    const position=n=>n===null ? "nincs" : `${number(n)}. esemény`;
    return `${replay.selected_group} · ${replay.label===1 ? "Rosszindulatú" : "Jóindulatú"} · Első jelzés ${position(replay.first_signal)} · Első blokkolási javaslat ${position(replay.first_block)}`;
  }
  const [[tn,fp],[fn,tp]]=replay.block_matrix;
  return `${number(replay.groups)} csoport · Legalább figyelmeztetés ${replay.signal_matrix[1][1]}/${fn+tp} · Blokkolási javaslat ${tp}/${fn+tp} · Téves blokkolási javaslat ${fp}/${tn+fp}`;
}
function renderMeasurementResult() {
  const result=measurementResult;
  $("measurementResult").hidden=!result || !!progressTask;
  if(!result || progressTask)return;
  $("measurementResultText").textContent=result.status === "succeeded" ? (result.replay ? replayResultText(result) : `${result.title} elkészült.`) : result.status === "cancelled" ? "A mérés leállítva." : result.error || "A mérés hibával állt le.";
  if(result.status === "succeeded" && result.measurement_data_quality !== "complete") $("measurementResultText").textContent += result.measurement_data_quality === "incomplete" ? " Az adatgyűjtés hiányos." : " Az adatgyűjtés teljessége nem igazolt.";
  $("measurementDashboard").hidden=!result.dashboard_id;
  $("measurementDashboard").onclick=()=>window.open(`/api/files/${result.dashboard_id}/preview`,"_blank","noopener,noreferrer");
  $("measurementReports").hidden=!result.measurement_source;
  $("measurementReports").onclick=()=>{view("reports");const run=runs.find(r=>r.path===result.measurement_source);if(run)$("exportSource").value=run.id;renderSourceNote();$("reportSearch").value=result.measurement_source;$("reportSearch").dispatchEvent(new Event("input"));};
}
$("measurementMode").onchange=()=>{measurementResult=null;selectMeasurementMode();};
for (const id of ["measurementProfile","measurementHoldout","measurementReplay","measurementModel"]) {
  $(id).onchange=()=>{measurementResult=null;renderMeasurementResult();renderMeasurementState();};
}
$("measurementForm").onsubmit=async event=>{
  event.preventDefault(); if(pending || state?.busy)return;
  const profile=measurements.profiles.find(p=>p.id===$("measurementProfile").value);
  const body={mode:$("measurementMode").value,profile:profile.id,name:$("measurementName").value,
    agent_timeout_seconds:Number($("measurementTimeout").value),sysmon_check:$("measurementSysmon").checked,
    export_package:$("measurementPackage").checked};
  const mode=measurements.modes.find(m=>m.id===body.mode);
  if(!$("measurementModelField").hidden)body.model_id=$("measurementModel").value;
  for(const [field,id] of [["repetitions","measurementRepetitions"],["worker_delay_ms","measurementDelay"],["file_count","measurementFileCount"],["observation_seconds","measurementSeconds"]]) {
    if(mode.fields.includes(field))body[field]=Number($(id).value);
  }
  if(body.mode === "holdout_evaluation")body.holdout_source=$("measurementHoldout").value;
  if(offlineModes.includes(body.mode)) {
    if(body.mode === "silrad_replay"){
      if(replayLoading || replayError)return;
      body.replay_group=$("measurementReplay").value || null;
    }
    body.sysmon_check=false; body.export_package=true;
    delete body.agent_timeout_seconds;
  }
  if(!profile.dry_run) {
    if(!await confirmAction("Mérés indítása",`${profile.id}: a profil valódi folyamatleállítást engedélyez. Indítod a mérést?`))return;
    body.confirm_enforcement=true;
  }
  pending=true; renderState();
  try {const result=await api("/api/measurements",body);activeTaskId=result.id;measurementResult=null;renderMeasurementResult();renderMeasurementProgress(result);await refreshState();$("measurementProgress").scrollIntoView({block:"start"});}
  catch(error) {toast(error.message);}
  finally {pending=false;renderState();}
};
async function execute(actionId) {
  if (pending) return;
  if(actionId.startsWith("export_") && currentView!=="reports") {view("reports");return;}
  const action = actions.find(item => item.id === actionId);
  if (action?.confirm && !await confirmAction(action.title, action.confirm)) return;
  pending = true; renderState();
  try {
    const body = {action:actionId};
    const exporting = actionId.startsWith("export_");
    if (exporting) body.source = $("exportSource").value;
    const result = await api("/api/actions", body);
    activeTaskId = result.id;
    if (!exporting) view("jobs");
    await refreshState();
    if (!$("currentTask").hidden) $("currentTask").scrollIntoView({block:"nearest"});
  }
  catch(error) {toast(error.message);} finally {pending = false; renderState();}
}
async function controlService(service, operation) {
  if (pending) return;
  const request = {};
  if(service==="api" && operation==="start")request.model_id=$("apiModel").value;
  if (service === "agent" && operation === "start" && $("enforceAgent").checked) {
    const confirmed = await confirmAction("Automatikus folyamatleállítás",
      "Csak elkülönített tesztgépen használd. A SILRAD téves jelzése miatt egy jóindulatú program is leállhat, és a mentetlen munka elveszhet. Az engedély erre az indításra szól.",
      "Indítás leállítási engedéllyel");
    $("enforceAgent").checked = false;
    if (!confirmed) { renderState(); return; }
    request.enforce = true;
    request.confirm_enforcement = true;
  }
  pending = true; renderState();
  try {
    const result = await api(`/api/services/${service}/${operation}`, request);
    if(result.kind === "task") activeTaskId = result.id;
    await refreshState();
  }
  catch(error) {toast(error.message);} finally {pending = false; renderState();}
}
function updateEvaluationVisibility() {
  const mode = $("measurementMode").value;
  $("offlineEvaluations").hidden = comparisonModes.includes(mode)
    ? progressTask?.measurement_mode === mode || !$("experimentSelect").options.length
    : offlineModes.includes(mode);
}
function renderExperimentOptions(source) {
  const mode = $("measurementMode").value;
  const compare = comparisonModes.includes(mode);
  const options = compare ? experiments.filter(e => e.mode === mode) : experiments;
  const select = $("experimentSelect");
  const preferred = options.find(e => source && e.source === source + "/model_comparison_report.json")
    || options.find(e => e.id === select.value);
  select.replaceChildren(...options.map(e => new Option(e.title + " · " + date(e.modified), e.id)));
  if (preferred) select.value = preferred.id;
  updateEvaluationVisibility();
  document.querySelector("#offlineEvaluations [data-action=compare_generalization]").hidden = compare;
  renderExperiment();
}
function renderExperiment() {
  const experiment = experiments.find(e => e.id === $("experimentSelect").value);
  const models = experiment?.models;
  const picker = $("experimentModel");
  picker.parentElement.hidden = !models;
  $("experimentLevel").parentElement.hidden = !models;
  $("promotionBadge").hidden = !!models;
  if (!experiment) {$("experimentTitle").textContent = "Nem található értékelési riport."; return;}
  if (models && picker.dataset.source !== experiment.id) {
    const previous = picker.value;
    picker.replaceChildren(...models.map(model => new Option(model.name, model.id)));
    if (models.some(model => model.id === previous)) picker.value = previous;
    picker.dataset.source = experiment.id;
  }
  const level = $("experimentLevel").value;
  const selected = models?.find(model => model.id === picker.value);
  const m = selected ? selected[level] : experiment.metrics;
  const matrix = m.confusion_matrix, positives = matrix[1][0] + matrix[1][1], negatives = matrix[0][0] + matrix[0][1];
  $("experimentTitle").textContent = selected ? selected.name : experiment.title;
  $("experimentProtocol").textContent = experiment.protocol;
  $("experimentNote").textContent = experiment.notes;
  $("promotionBadge").className = `badge ${experiment.approved === false ? "warning" : "neutral"}`;
  $("promotionBadge").textContent = experiment.approved === false ? "Elutasítva" : experiment.approved === true ? "Elfogadható" : "Archív mérés";
  $("modelMetrics").innerHTML = metric("Felismerés (recall)",percent(m.recall),`${number(matrix[1][1])} / ${number(positives)} rosszindulatú`)
    +metric("Téves jelzés",percent(m.false_positive_rate),`${number(matrix[0][1])} / ${number(negatives)} jóindulatú`)
    +metric("Precizitás",matrix[1][1]+matrix[0][1] ? percent(m.precision) : "–",`${number(matrix[1][1])} / ${number(matrix[1][1]+matrix[0][1])} jelzés`)
    +metric("Tesztcsoportok",number(m.samples),`Küszöb: ${Number(m.threshold).toFixed(4)}`);
  const headings = !models ? ["Jóindulatúnak jelzett", "Rosszindulatúnak jelzett"]
    : level === "block" ? ["Blokkolási küszöb alatt", "Blokkolási javaslat"] : ["Nincs jelzés", "Legalább figyelmeztetés"];
  $("confusion").innerHTML = `<table class="matrix"><thead><tr><th></th><th>${headings[0]}</th><th>${headings[1]}</th></tr></thead><tbody><tr><th class="axis">Valóban jóindulatú</th><td class="correct"><strong>${number(matrix[0][0])}</strong><span>TN · Helyes elfogadás</span></td><td class="incorrect"><strong>${number(matrix[0][1])}</strong><span>FP · Téves jelzés</span></td></tr><tr><th class="axis">Valóban rosszindulatú</th><td class="incorrect"><strong>${number(matrix[1][0])}</strong><span>FN · Elmulasztott</span></td><td class="correct"><strong>${number(matrix[1][1])}</strong><span>TP · Helyes találat</span></td></tr></tbody></table>`;
  const comparisons = models ? models.map(model => [model.name, model[level]]) :
    experiment.baseline ? [["Referencia",experiment.baseline],["Jelölt",m]] : [["Modell",m]];
  $("comparison").innerHTML = `<div class="table-scroll"><table class="comparison-table"><thead><tr><th>Módszer</th><th>Találat</th><th>Téves jelzés</th><th>Recall</th></tr></thead><tbody>${comparisons.map(([name, result]) => `<tr aria-selected="${!!models && result === m}"><td>${esc(name)}</td><td>${number(result.true_positives)}</td><td>${number(result.confusion_matrix[0][1])}</td><td>${percent(result.recall)}</td></tr>`).join("")}</tbody></table></div>`;
  const audit = experiment.audit;
  $("audit").hidden = !Object.keys(audit).length;
  $("audit").innerHTML = [["Bemeneti eseménysor",audit.input_rows],["Megtartott csoport",audit.retained_groups],["Ellentmondásos, kizárt csoport",audit.ambiguous_removed_groups],["Rövid, kizárt csoport",audit.short_removed_groups]].map(([label,value]) => `<div class="audit-item"><strong>${value === undefined ? "—" : number(value)}</strong><span>${label}</span></div>`).join("");
  $("experimentSource").textContent = experiment.source;
}
async function loadTable() {
  const file = $("tableFile").value;
  if (!file) return;
  const request = ++tableSequence;
  $("dataTable").innerHTML = '<div class="empty">Sorok betöltése…</div>';
  const params = new URLSearchParams({offset:String(offset),limit:"50",label:$("labelFilter").value,event:$("eventFilter").value,outcome:$("outcomeFilter").value,search:$("tableSearch").value,partition:$("partitionFilter").value,method:$("methodFilter").value});
  $("tableDownload").href = `/api/files/${file}/download`;
  try {
    const data = await api(`/api/tables/${file}?${params}`);
    if (request !== tableSequence) return;
    tableResult = data;
    $("tableNote").textContent = data.note;
    $("dataTable").innerHTML = data.rows.length ? `<table><thead><tr>${data.columns.map(col => `<th>${esc(col)}</th>`).join("")}</tr></thead><tbody>${data.rows.map(row => `<tr>${data.columns.map(col => `<td>${esc(row[col])}</td>`).join("")}</tr>`).join("")}</tbody></table>` : '<div class="empty">Nincs a szűrőknek megfelelő sor.</div>';
    $("rowCount").textContent = `${number(data.filtered ? offset+1 : 0)}–${number(Math.min(offset+50,data.filtered))} / ${number(data.filtered)} szűrt sor · összesen ${number(data.total)}`;
    $("prevPage").disabled = offset === 0; $("nextPage").disabled = offset+50 >= data.filtered;
    $("eventFilter").disabled = !data.columns.includes("event.code");
    $("outcomeFilter").disabled = !data.columns.includes("predicted");
    $("partitionFilter").disabled = !data.columns.includes("partition");
    $("methodFilter").disabled = !data.columns.includes("method");
  } catch(error) { if(request === tableSequence) {$("dataTable").innerHTML = `<div class="empty">${esc(error.message)}</div>`; toast(error.message);} }
}
function orderReports(catalog) {
  // An export is one result. Show the dashboard and summary before its attachments.
  const groups = new Map();
  const priority = new Map([["dashboard.html", 0], ["measurement_summary.md", 1], ["thesis_measurement_summary.md", 1]]);
  for (const file of catalog) {
    const isExport = file.path.startsWith("logs/controller/exports/");
    const key = isExport ? file.path.slice(0, file.path.lastIndexOf("/")) : file.path;
    if (!groups.has(key)) groups.set(key, {modified:file.modified, files:[]});
    const group = groups.get(key);
    group.modified = Math.max(group.modified, file.modified);
    group.files.push(file);
  }
  return [...groups.values()].sort((a,b) => b.modified - a.modified)
    .flatMap(group => group.files.sort((a,b) => (priority.get(a.name) ?? 2) - (priority.get(b.name) ?? 2) || b.modified - a.modified));
}
function renderReports() {
  const search = $("reportSearch").value.toLocaleLowerCase(), type = $("reportType").value;
  const selected = reportFiles.filter(f => f.suffix !== ".log" && !f.path.startsWith("logs/controller/jobs/") && (!type || f.suffix === type) && f.path.toLocaleLowerCase().includes(search));
  $("reportRows").innerHTML = selected.slice(0,reportLimit).map(f => `<tr><td><span class="row-title">${esc(f.name)}</span><span class="row-path" title="${esc(f.path)}">${esc(f.path)}</span></td><td><span class="file-type">${esc(f.suffix.slice(1).toUpperCase())}</span></td><td>${date(f.modified)}</td><td>${f.size > 1e6 ? `${(f.size/1e6).toFixed(1)} MB` : `${Math.max(1,Math.round(f.size/1000))} kB`}</td><td><div class="report-actions"><button class="text-button" data-file="${f.id}">Megnyitás</button><a href="/api/files/${f.id}/download" aria-label="${esc(f.name)} letöltése">Letöltés</a></div></td></tr>`).join("") || '<tr><td colspan="5" class="empty">Nincs ilyen fájl.</td></tr>';
  $("reportCount").textContent = `${number(Math.min(reportLimit,selected.length))} / ${number(selected.length)} fájl`;
  $("moreReports").hidden = reportLimit >= selected.length;
}
async function openFile(id) {
  const file = files.find(f => f.id === id); if(!file) return;
  if(file.suffix === ".csv") {
    if(!Array.from($("tableFile").options).some(o => o.value === id)) $("tableFile").add(new Option(file.name,id));
    $("tableFile").value = id; resetFilters(); view("data"); loadTable(); return;
  }
    if(file.suffix === ".html") {
      window.open(`/api/files/${id}/preview`, "_blank", "noopener,noreferrer"); return;
    }
  $("fileTitle").textContent = file.name; $("filePath").textContent = file.path;
  $("fileContent").replaceChildren();
    {
    const pre = document.createElement("pre"); pre.textContent = "Betöltés…"; $("fileContent").appendChild(pre);
    try {const data = await api(`/api/files/${id}/content`); let text = data.text; if(file.suffix === ".json") {try{text=JSON.stringify(JSON.parse(text),null,2);}catch{}} pre.textContent = text + (data.truncated ? "\n\n[A nézet csonkolt; a teljes fájl letölthető.]" : "");}
    catch(error) {pre.textContent = error.message;}
  }
  $("fileDialog").showModal();
}
function resetFilters() {offset = 0; tableResult = null; ["labelFilter","outcomeFilter","eventFilter","partitionFilter","methodFilter","tableSearch"].forEach(id => $(id).value = "");}
function renderSourceNote() {const source=runs.find(r=>r.id===$("exportSource").value);$("exportSourceNote").textContent=source ? source.path : "Nincs exportálható mérés.";}

document.addEventListener("click", async event => {
  const target = event.target.closest("[data-view],[data-action],[data-file]");
  if(!target || target.disabled) return;
  if(target.dataset.view) view(target.dataset.view);
  else if(target.dataset.action) execute(target.dataset.action);
  else if(target.dataset.file) openFile(target.dataset.file);
});
$("startApi").onclick = () => controlService("api","start"); $("stopApi").onclick = () => controlService("api","stop");
$("startAgent").onclick = () => controlService("agent","start"); $("stopAgent").onclick = () => controlService("agent","stop");
$("enforceAgent").onchange = renderState;
$("experimentSelect").onchange = renderExperiment;
$("experimentModel").onchange = renderExperiment;
$("experimentLevel").onchange = renderExperiment;
$("exportSource").onchange = renderSourceNote;
$("rawExperiment").onclick = () => openFile($("experimentSelect").value);
for(const id of ["cancelTask","cancelMeasurement"])$(id).onclick = async () => {try{await api(`/api/jobs/${$(id).dataset.jobId}/cancel`,{});await refreshState();}catch(error){toast(error.message);}};
$("refreshCatalog").onclick = () => refreshCatalog().catch(e=>toast(e.message));
$("closeFile").onclick = () => {$("fileDialog").close(); $("fileContent").replaceChildren();};
$("tableFile").onchange = () => {resetFilters(); loadTable();};
["labelFilter","outcomeFilter","eventFilter","partitionFilter","methodFilter"].forEach(id => $(id).onchange = () => {offset=0;loadTable();});
let searchTimer; $("tableSearch").oninput = () => {clearTimeout(searchTimer); searchTimer=setTimeout(()=>{offset=0;loadTable();},350);};
$("prevPage").onclick = () => {offset=Math.max(0,offset-50);loadTable();}; $("nextPage").onclick = () => {offset+=50;loadTable();};
["reportSearch","reportType"].forEach(id=>$(id).addEventListener(id === "reportSearch" ? "input" : "change",()=>{reportLimit=50;renderReports();}));
$("moreReports").onclick = () => {reportLimit+=100;renderReports();};
async function shutdownController() {
  if(!await confirmAction("Vezérlő leállítása", "A futó feladatok és szolgáltatások is leállnak.")) return;
  try {await api("/api/shutdown",{}); stopped=true; $("offlineOverlay").hidden=false;} catch(error) {toast(error.message);}
}
$("shutdown").onclick = shutdownController;
$("shutdownMobile").onclick = shutdownController;
window.addEventListener("hashchange",()=>view(location.hash.slice(1),false));
async function poll() {
  if(stopped) return;
  if(!document.hidden) {try{await refreshState();}catch(error){
    $("connection").hidden=false; $("connection").textContent="Nincs kapcsolat";
    $("liveAgent").hidden=true; $("agentBadge").textContent="Ismeretlen"; $("agentBadge").className="badge warning";
    $("enforceAgent").checked=false; $("enforceAgent").disabled=true; $("startAgent").disabled=true;
    if(!failureShown){toast("A vezérlő nem érhető el.");failureShown=true;}
  }}
  setTimeout(poll,progressTask ? 1000 : 2500);
}
async function boot() {
  try {const data = await api("/api/bootstrap"); token=data.token; files=data.files; experiments=data.experiments; actions=data.actions; runs=data.runs; measurements=data.measurements || measurements; renderMeasurementOptions();renderActions();renderCatalog();view(location.hash.slice(1)||"overview",false);poll();}
  catch(error) {toast(error.message); $("connection").hidden=false;$("connection").textContent="Nincs kapcsolat";}
}
boot();
