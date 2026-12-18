# Biztonságos tesztforgatókönyvek

Ez az útmutató a zsarolóvírusok elleni prototípus helyi tesztjeit mutatja be. A `DryRun` alaptesztek során a szimulátor csak egyszerű szöveges tesztfájlokat ír a `C:\RansomwareDefenseTest` mappába. Nem titkosít vagy semmisít meg fájlokat, nem tölt le és nem futtat kártevőt, és folyamatokat sem állít le. Az ellenőrzött folyamatleállítást és a valódi titkosítást külön fejezetek ismertetik.

## 1. A modell előrejelzéseit kiszolgáló Python API indítása

A projekt gyökérmappájából indítsd el az API-t.

```powershell
cd ml-python
.\.venv\Scripts\Activate.ps1
python -m uvicorn src.inference_api:app --reload --host 127.0.0.1 --port 8000
```

Ellenőrizd az API állapotát.

```text
http://127.0.0.1:8000/health
```

## 2. A C#-agent indítása

Nyiss egy másik terminált, és futtasd a következő parancsokat.

```powershell
cd agent-csharp
dotnet run --project .\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
```

A `DryRun` értékét hagyd `true` állásban. A Sysmon-figyelést az `agent-csharp\RansomwareDefense.Agent\appsettings.json` fájlban szabályozhatod.

A biztonságos tesztekhez a `DemoSafe` profilt használd.

```json
"Profile": "DemoSafe"
```

A `DemoSafe` profil szakdolgozati bemutatókhoz készült. Aktív benne a próbafuttatás (DryRun), a Sysmon- és a FileActivity-figyelés, a modell REST API-n keresztüli pontozása, a konzolos értesítés és a válaszműveletek szimulációja. A folyamatok leállítása le van tiltva.

További profilok

- `Research` – Akkor használd, ha az elemzéshez részletesebb naplókra és a kihagyott Sysmon-eseményekre is szükséged van.
- `QuietMonitoring` – Háttérben futó megfigyelés konzolos értesítések nélkül.
- `ControlledTerminationDemo` – Kizárólag az ártalmatlan `RansomwareDefense.SafeWorker` folyamat ellenőrzött leállításának bemutatására szolgál.

Módosítsd a `Profile` értékét az `appsettings.json` fájlban, majd indítsd újra az agentet. Ismeretlen profilnév esetén az agent a `DemoSafe` profilt használja.

Induláskor az agent az alábbi fájlba menti az állapotjelentést.

```text
logs\health_status.json
```

Az állapotellenőrzés kiterjed a Python API `/health` végpontjára, a Sysmon-napló elérhetőségére, a SILRAD jellemzőoszlopaira, a naplómappa írhatóságára, a DryRun módra és a válaszműveletek biztonsági beállításaira.

Az állapotjelző lehetséges értékei

- `healthy` – A beállított fő összetevők elérhetők.
- `degraded` – A rendszer tovább működhet, de valamelyik összetevőt ellenőrizni kell. Ilyen például, ha a Python API nem érhető el, vagy hiányzik a Sysmon-napló.
- `unhealthy` – Kritikus probléma lépett fel, például a naplómappa nem írható, vagy a biztonsági beállítások érvénytelenek.

Kézi hibaelhárításkor ellenőrizd a Python API-t a `http://127.0.0.1:8000/health` címen. Ha engedélyezve van a Sysmon-figyelés, győződj meg arról is, hogy létezik a `Microsoft-Windows-Sysmon/Operational` Windows-eseménynapló.

## 3. A SafeSimulator futtatása

A forgatókönyveket a projekt gyökérmappájából futtasd.

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-small
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-backup
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-editor
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-document-editing
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-photo-import
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-project-build
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-log-rotation
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-backup-large
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- suspicious-mass-write
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- suspicious-rename
```

A teljes automatizált biztonságos tesztsorozatot egyben is elindíthatod.

```powershell
.\scripts\run_safe_tests.ps1 -CleanLogs $true
```

Igény szerint szünetet iktathatsz a forgatókönyvek közé.

```powershell
.\scripts\run_safe_tests.ps1 -CleanLogs $false -DelayBetweenScenariosSeconds 5
```

Ha csak az ártalmatlan tevékenységek alapmérését és a téves riasztások vizsgálatát szeretnéd futtatni, használd az alábbi parancsot.

```powershell
.\scripts\run_benign_baseline_tests.ps1
```

Az eredmény ebbe a fájlba kerül.

```text
logs\benign_baseline_report.json
```

A jelentésből megállapíthatod, hogy a rendszer milyen gyakran jelez tévesen normál használat közben. A `false_positive_blocks` azoknak az ártalmatlan forgatókönyveknek a számát mutatja, amelyekben legalább egy blokkolási döntés született. A `false_positive_warnings` a figyelmeztetést kiváltó ártalmatlan forgatókönyveket számolja. Az `allow_or_warn` esetekben elfogadható a figyelmeztetés, de az ártalmatlan alapmérés során minden blokkolási döntést ki kell vizsgálni.

Igény szerint tanítóadatokat gyűjthetsz a fájlműveleteket elemző modellhez.

```powershell
.\scripts\run_training_data_collection.ps1
.\scripts\train_file_activity_model.ps1
```

A gyűjtés folyamatosan hozzáfűzi a címkézett, öt másodperces FileActivity-időablakokat az alábbi fájlhoz.

```text
logs\training\file_activity_training_windows.csv
```

A tanítóadatok gyűjtése csak a SafeSimulator ártalmatlan és gyanúsnak tűnő forgatókönyveit használja. A `controlled-termination-demo` kimarad, kártevő nem fut, és a jelenlegi biztonsági heurisztika érvényben marad. Az így tanított modell a `/predict-file-activity` végponton érhető el. Az első verzióban az eredmények csak a jelentésekbe kerülnek.

Szakdolgozati mérésekhez célszerű az automatikusan készülő archívumot használni. Minden teljes futáskor létrejön az alábbi mappa.

```text
logs\runs\<timestamp>_<profile>\
```

A futás archívumának tartalma

- `run_metadata.json`
- `events.jsonl`
- `alerts.jsonl`
- `response_actions.jsonl`
- `detection_report.json`
- `test_evaluation_report.json`
- `alert_report.json`
- `response_report.json`
- `health_status.json`
- `simulator_runs\`
- `test_evaluation_summary.md`
- `test_evaluation_summary.csv`
- `dashboard.html`

A gyökérben lévő `logs\` mappába mindig az aktuális eredmények kerülnek. A későbbi összehasonlításhoz az időbélyeggel ellátott `logs\runs\...` mappát őrizd meg.
Az irányítópult az automatizált mérés eredményeit szemlélteti. Az ugyanabban az archív mappában található JSON-jelentésekből készül.

Minden futáskor megjelenik a forgatókönyv neve, a célmappa, a fájlok tervezett száma és egy biztonsági tájékoztató. A futás összesítése a következő fájlba kerül.

```text
logs\simulator_runs\<timestamp>_<scenario>.json
```

A szimulátor a futás elejét és végét is jelzi a `logs\events.jsonl` naplóban.

- `simulator_scenario_start`
- `simulator_scenario_end`

Mindkét jelölőesemény tartalmaz egy `run_id` azonosítót, például `<timestamp>_<scenario>` formában. A jelentéskészítő szolgáltatás a két jelölő közé eső időbélyegek alapján rendeli a `response_decision` eseményeket a megfelelő forgatókönyvhöz.

## A forgatókönyvek és a várt eredmények

- `benign-small` – Rövid szünetekkel létrehoz 10 `.txt` fájlt, majd 5-öt módosít közülük. A várt döntés általában `allow`.
- `benign-backup` – Létrehoz 100 fájlt, és a `Backup` almappába másolja őket. A várt döntés `allow` vagy enyhe figyelmeztetés (`warn`).
- `benign-editor` – Létrehoz 20 dokumentumhoz hasonló fájlt, és többször kisebb módosításokat végez rajtuk. A várt döntés általában `allow`.
- `benign-document-editing` – Több rövid szöveges dokumentumot hoz létre, majd lassan, kis csoportokban szerkeszti őket. A várt döntés `allow`.
- `benign-photo-import` – Több albummappában képfájlokra utaló nevű tesztfájlokat hoz létre, így utánozza a fényképek importálását. A várt döntés `allow` vagy enyhe figyelmeztetés (`warn`).
- `benign-project-build` – A projekt fordításakor és gyorsítótárazásakor keletkező ideiglenes fájlokat utánozza. Az `obj`, `bin`, `.cache` és más generált mappákban fájlokat hoz létre és frissít. A várt döntés `allow` vagy `warn`.
- `benign-log-rotation` – Naplófájlokat hoz létre, szokásos naplóbejegyzéseket fűz hozzájuk, majd átnevez néhány régebbi naplót. A várt döntés `allow` vagy `warn`.
- `benign-backup-large` – Nagyobb fájlkészletet hoz létre, majd több mappába készít róla másolatokat. A művelet nem jár zsarolóvírusra jellemző tömeges átnevezéssel vagy törléssel. A várt döntés `allow` vagy `warn`.
- `suspicious-mass-write` – Létrehoz 100 fájlt, majd gyors egymásutánban ártalmatlan szöveget fűz mindegyikhez. A várt döntés `warn` vagy `block`.
- `suspicious-rename` – Létrehoz 100 fájlt, a kiterjesztésüket `.lockedtest` értékre változtatja, majd visszaállítja az eredeti neveket. A várt döntés `warn` vagy `block`.

A fenti két gyanúsnak tűnő forgatókönyv kizárólag az észlelési mintákat teszteli. Egyik sem titkosít fájlokat, és nem végez adatvesztést okozó műveletet.

## Az észlelés módjai

A prototípus két külön eljárással hoz döntést.

- A Sysmon-eseményeket a SILRAD-kompatibilis jellemzőleképező és a Pythonban, FastAPI-n keresztül elérhető modell értékeli ki. A naplóban ezeket a döntéseket a `source = REST_SYSMON` jelöli.
- A FileActivity-időablakokat a szabályalapú `FileActivityHeuristicScorer` értékeli ki. Ezeket a döntéseket a `source = FILE_ACTIVITY_HEURISTIC` jelöli.

Az elkülönítés oka, hogy a SILRAD Sysmon-eseményekből álló adathalmaz. A FileActivity-figyelő ezzel szemben időablakonként összesíti a jellemzőket, például a létrehozások (`created_count`), módosítások (`changed_count`) és átnevezések (`renamed_count`) számát, valamint az írás becsült intenzitását (`estimated_write_intensity`). A FileActivity szabályalapú értékelése csökkenti a téves riasztások számát az intenzív, de ártalmatlan műveleteknél, például szerkesztés vagy biztonsági mentés során.

A FileActivity heurisztikája külön kezeli a biztonsági mentésre hasonlító tevékenységet. Ha nincs tömeges átnevezés vagy törlés, és a műveletek csak kevés fájlkiterjesztést és mappát érintenek, a sok létrehozás vagy másolás önmagában kevés a `block` döntéshez. Ilyenkor a rendszer `warn` szintű figyelmeztetést ad. A tömeges átnevezés és törlés továbbra is erősen gyanús jel. Ha sok módosítás többféle kiterjesztést is érint, továbbra is `warn` vagy `block` döntés várható.

## Az eredmények értelmezése

A részletes eseménynaplót itt találod.

```text
logs\events.jsonl
```

Az észlelések összesítése ebbe a fájlba kerül.

```text
logs\detection_report.json
```

A szakdolgozati kiértékeléshez készült mérési összesítés itt érhető el.

```text
logs\test_evaluation_report.json
```

A felhasználó számára látható DryRun-riasztásokat ezek a fájlok tartalmazzák.

```text
logs\alerts.jsonl
logs\alert_report.json
```

A DryRun módban tervezett válaszműveleteket itt találod.

```text
logs\response_actions.jsonl
logs\response_report.json
```

A `detection_report.json` fájlban áttekintheted a döntéseket, a zsarolóvírus jelenlétére adott legnagyobb és átlagos valószínűséget, a leggyanúsabb folyamatokat, továbbá a blokkolási és figyelmeztetési események részleteit (`blocked_events` és `warn_events`).

A forgatókönyvenkénti méréshez a `test_evaluation_report.json` fájlt használd. A fájl legfelső szintjén a következő mezők találhatók.

- `generated_at`
- `total_scenarios`
- `passed_scenarios`
- `failed_scenarios`
- `scenario_results`

A `scenario_results` minden eleme tartalmazza a forgatókönyv nevét, a `run_id` azonosítót, a kezdés és befejezés időbélyegét, az engedélyezések, figyelmeztetések és blokkolási döntések számát, a legnagyobb és az átlagos valószínűséget, a blokkolási eseményeket, a várt eredményt és a `test_passed` mezőt.

A forgatókönyvenként várt eredmények

- `benign-small`: `allow`
- `benign-editor`: `allow`
- `benign-backup`: `allow_or_warn`
- `benign-document-editing`: `allow`
- `benign-photo-import`: `allow_or_warn`
- `benign-project-build`: `allow_or_warn`
- `benign-log-rotation`: `allow_or_warn`
- `benign-backup-large`: `allow_or_warn`
- `suspicious-mass-write`: `warn_or_block`
- `suspicious-rename`: `warn_or_block`
- `controlled-termination-demo`: `controlled_termination`

A `test_passed` mező értékét a következő feltételek határozzák meg.

- `allow` – A teszt sikeres, ha `block_count = 0`.
- `allow_or_warn` – A teszt sikeres, ha `block_count = 0`.
- `warn_or_block` – A teszt sikeres, ha `warn_count > 0` vagy `block_count > 0`.
- `controlled_termination` – A sikerhez elegendő, ha blokkolási döntés született, a rendszer legalább egy ellenőrzött SafeWorker-leállítást rögzített, vagy a szimulátor összesítésében `worker_was_terminated=true` szerepel.

A döntések jelentése

- `allow` – A megfigyelt tevékenység az aktuális észlelési küszöbértékek alatt maradt.
- `warn` – A tevékenységet érdemes felülvizsgálni. DryRun módban nincs tényleges beavatkozás.
- `block` – Egy későbbi, beavatkozásra képes verzió blokkolná a tevékenységet. DryRun módban a prototípus csak naplózza a döntést.

A `passed_scenarios` azt mutatja, hány forgatókönyv eredménye felelt meg a várakozásoknak. A `failed_scenarios` azokat az eseteket számolja, amikor a rendszer ártalmatlan tevékenységre blokkolást javasolt, vagy gyanús viselkedésre még figyelmeztetést sem adott.

## Riasztási naplók

Az `alerts.jsonl` csak a `warn` és `block` döntéseket tartalmazza. Az `allow` döntések `response_decision` bejegyzésként megmaradnak az `events.jsonl` naplóban, de nem váltanak ki riasztást.

A riasztások súlyossági szintjei

- `medium` – Közepes szintű figyelmeztetés. A tevékenységet érdemes felülvizsgálni.
- `high` – Magas szintű riasztás. A gyanús viselkedést egy későbbi, beavatkozásra képes verzió blokkolná. DryRun módban a rendszer csak naplózza és kiírja a konzolra.

Az `alert_report.json` mindkét döntési forrás riasztásait összesíti.

- `REST_SYSMON`
- `FILE_ACTIVITY_HEURISTIC`

A jelentés tartalmazza a riasztások teljes számát, a közepes és a magas szintű riasztások számát, a legutóbbi riasztásokat és a legtöbbször riasztó forrásokat. A SafeSimulator `benign-small` tesztje várhatóan nem vált ki riasztást. A `benign-editor` és a `benign-backup` esetében közepes szintű riasztás előfordulhat, magas szintű nem várható. A gyanús forgatókönyveknek legalább egy közepes vagy magas szintű riasztást kell kiváltaniuk.

## A fájlműveletek folyamatokhoz rendelése (v1)

Az első verzióban a folyamatokhoz rendelés kísérleti jelentéskészítési funkció. Megpróbálja azonosítani, melyik folyamat végezhette az összesített `FILE_ACTIVITY_HEURISTIC` időablakban észlelt műveleteket. Ez nem engedélyezi tetszőleges folyamatok leállítását.

A hozzárendelés adatforrásai

- A `ControlledTerminationDemo` alatt a `controlled_worker_state.json` fájl
- A `ProcessMonitor` által észlelt legutóbbi folyamatindítások
- A `SysmonEventMonitor` által gyűjtött Sysmon-folyamatindítási események

A hozzárendelés eredménye az alábbi helyeken jelenik meg.

- `events.jsonl` – A válaszműveletről hozott döntések `attribution` mezőjében
- `detection_report.json` – A blokkolási és figyelmeztetési eseményeknél
- `alert_report.json` – A legutóbbi riasztásoknál és a hozzárendelést összesítő mezőkben
- `response_actions.jsonl` – A válaszműveletek bejegyzéseiben
- `dashboard.html` – Az `Attribution Summary` szakaszban
- `thesis_measurement_summary.md` – A `Folyamat-hozzarendeles elokeszitese` szakaszban

Ez a heurisztikus funkció a szakdolgozati méréseket és a későbbi fejlesztést segíti. A `ControlledTerminationDemo` továbbra is külön, kizárólag a SafeWorkerre vonatkozó biztonsági ellenőrzést használ. A hozzárendelési adatok alapján tilos tetszőleges folyamatot leállítani.

## Felhasználói értesítések

A konzolos értesítéseket az `agent-csharp\RansomwareDefense.Agent\appsettings.json` fájlban állíthatod be.

```json
"Notifications": {
  "EnableConsoleNotifications": true,
  "EnableWindowsToastNotifications": false,
  "MinSeverity": "medium",
  "CooldownSeconds": 10
}
```

A `MinSeverity` határozza meg, mely riasztások jelennek meg a felhasználónak.

- `medium` – A közepes és magas szintű riasztások jelennek meg.
- `high` – Csak a magas szintű riasztások jelennek meg.
- `none` – A felhasználó nem kap értesítést.

A `CooldownSeconds` által megadott időtartamon belül a rendszer elrejti az azonos forrású (`source`) és súlyosságú (`severity`) ismétlődő értesítéseket. Így nagy terhelésű teszteknél kevesebb értesítés jelenik meg. A korlátozás csak a megjelenítésre vonatkozik. Az `alerts.jsonl` fájlba minden figyelmeztetés és blokkolási javaslat bekerül.

A Windows felugró értesítései alapértelmezés szerint ki vannak kapcsolva. A jelenlegi megvalósítás csak próbafuttatásra szolgál, és nem igényel további csomagokat. Az értesítések kizárólag megjelenítik vagy naplózzák a riasztásokat. Nem állítanak le folyamatot, és nem módosítanak fájlokat.

## A válaszműveletek kezelése

A válaszmodul rögzíti, hogy a prototípus milyen műveletet tervez egy `high` súlyosságú, `block` döntéshez kapcsolódó riasztás után. A bemutatott beállításokkal nem történik tényleges beavatkozás.

A modul beállításai

```json
"Response": {
  "DryRun": true,
  "EnableResponseEngine": true,
  "AllowProcessTermination": false
}
```

A `DryRun=true` beállítás mellett a rendszer csak tervezett műveletként rögzíti a válaszokat. Az `AllowProcessTermination=false` további biztonsági korlát. A folyamatleállítás a DryRun későbbi kikapcsolása esetén is tiltva marad, amíg egy beavatkozásra képes verzióban ezt a beállítást külön nem módosítják.

A válaszműveletek kimeneti fájljai

- `logs\response_actions.jsonl` – Minden magas szintű, blokkolási döntéshez kapcsolódó tervezett válasz külön JSONL-bejegyzést kap.
- `logs\response_report.json` – Tartalmazza a válaszműveletek teljes számát, a szimulált és tényleges műveletek számát, a legutóbbi műveleteket, valamint a műveletek forrás szerinti bontását.

Az alapértelmezett `DemoSafe` profil csak leírja a tervezett műveleteket.

- `REST_SYSMON` – Tényleges beavatkozás esetén elkülönítené vagy leállítaná a gyanús folyamatot.
- `FILE_ACTIVITY_HEURISTIC` – Tényleges beavatkozás esetén felfüggesztené vagy blokkolná a gyanús fájlműveleteket.

## Az ellenőrzött folyamatleállítás bemutatása

A folyamatleállítás bemutatója külön fut az alapértelmezett biztonságos tesztsorozattól. A bemutató nem használ kártevőt. Kizárólag a projekt saját, ártalmatlan tesztfolyamatával dolgozik.

```text
simulator\RansomwareDefense.SafeWorker
```

A tesztfolyamat ebben a bemutatóban kizárólag a `C:\RansomwareDefenseTest` mappában lévő egyszerű szöveges tesztfájlokat módosítja. Nem titkosít vagy semmisít meg fájlokat, nem tölt le kártevőt, és nem érint felhasználói vagy rendszerfájlokat.

A bemutató indításának lépései

1. Módosítsd az `agent-csharp\RansomwareDefense.Agent\appsettings.json` fájlban a profilt.

```json
"Profile": "ControlledTerminationDemo"
```

2. Fordítsd le a teljes megoldást.
3. Indítsd el a Python API-t.
4. Indítsd el a C#-agentet.
5. Futtasd az alábbi parancsot.

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-termination-demo
```

Az agent csak akkor kísérelheti meg a folyamat tényleges leállítását, ha minden biztonsági feltétel teljesül.

- `Response:DryRun = false`
- `AllowControlledTestTermination = true`
- A célfolyamat neve `RansomwareDefense.SafeWorker`.
- A célfolyamat futtatható fájlja és annak elérési útja alapján egyértelműen azonosítható a SafeWorker.

Minden más folyamat leállítását megtagadja és naplózza a rendszer. A prototípus soha nem állíthat le böngészőt, szerkesztőt, terminált, rendszerfolyamatot vagy ismeretlen folyamatot. A bemutató után válts vissza az alábbi profilra.

```json
"Profile": "DemoSafe"
```

A `controlled-termination-demo` forgatókönyv SafeSimulator-összesítése a következő mezőket tartalmazza.

- `worker_process_id`
- `worker_process_name`
- `worker_process_start_time`
- `worker_executable_path`
- `worker_started_at`
- `worker_exit_code`
- `worker_was_terminated`
- `controlled_worker_state_path`

A `logs\test_evaluation_report.json` fájlban ennél a forgatókönyvnél az `expected_result: controlled_termination` érték szerepel. A bemutató sikeres, ha blokkolási szintű válasz született, vagy a válaszmodul rögzítette a SafeWorker ellenőrzött leállítását, esetleg mindkettő megtörtént. A kiértékelés tartalmazhatja a `worker_process_id`, `worker_process_name`, `worker_was_terminated` és `successful_test_terminations` mezőket is.

Az ellenőrzött folyamatleállítás külön mérés, ezért a `scripts\run_safe_tests.ps1` szokásos automatizált DemoSafe-tesztsorozata kihagyja. A bemutatót csak a `ControlledTerminationDemo` profilra váltás után futtasd. Profilváltáskor újra kell indítani az agentet.

A bemutató saját jelentését az alábbi paranccsal exportálhatod.

```powershell
.\scripts\export_controlled_termination_report.ps1
```

Az eredmény ebbe a fájlba kerül.

```text
logs\controlled_termination_report.json
```

A jelentés a `response_report.json`, `response_actions.jsonl`, `test_evaluation_report.json` és `controlled_worker_state.json` fájlok adatait, valamint a legutóbbi `simulator_runs\*controlled-termination-demo.json` összesítést egyesíti. A siker feltétele a `controlled_termination_successful=true` érték. Ezt rendszerint a `successful_test_terminations >= 1` és a `real_action_result=controlled_test_process_terminated` együttes teljesülése eredményezi.

## A szakdolgozati jelentés exportálása

Készíts Markdown- és CSV-összesítést a `logs\test_evaluation_report.json` fájlból.

```powershell
.\scripts\export_test_report.ps1
```

Egy archivált futás exportálásához válassz mappanevet a `scripts/list_test_runs.ps1` által kiírt listáról. Az alábbi példák végig ugyanazt a `$run` változót használják.

```powershell
$run = Join-Path '.\logs\runs' (Read-Host 'Run directory name')
.\scripts\export_test_report.ps1 -InputDirectory $run -OutputDirectory $run
```

A létrejövő fájlok

```text
logs\test_evaluation_summary.md
logs\test_evaluation_summary.csv
```

Az aktuális `logs\` mappában található jelentésekből így készíthetsz helyi HTML-irányítópultot.

```powershell
.\scripts\export_dashboard.ps1
```

Egy archivált futásból is készíthetsz irányítópultot.

```powershell
.\scripts\export_dashboard.ps1 -InputDirectory $run -OutputFile (Join-Path $run 'dashboard.html')
```

Az irányítópult statikus HTML-jelentés, így nem frissül élőben. Elkészítésekor a szkript az alábbi fájlokat olvassa be, ha elérhetők.

- `health_status.json`
- `test_evaluation_report.json`
- `detection_report.json`
- `alert_report.json`
- `response_report.json`

Nincs szükség internetkapcsolatra vagy külső CSS- és JavaScript-fájlokra. Az irányítópult hiányzó jelentés esetén is megjelenik, és külön szakaszban jelzi a hiányzó fájlt.

A rendszerállapotot bemutató `System Health` szakasz a `health_status.json` fájlban rögzített legutóbbi ellenőrzés adatait jeleníti meg. Itt találod a `health_timestamp`, `health_status_age_seconds` és `health_data_fresh` mezőket. Ha az adatok 60 másodpercnél régebbiek, az irányítópult figyelmeztet, hogy elavultak lehetnek. Frissítéshez indítsd el az agentet, várd meg a `health_status.json` frissülését, majd készítsd el újra a `dashboard.html` fájlt.

A Markdown-fájl rövid táblázatban összesíti a `scenario`, `expected_result`, `total_decisions`, `allow_count`, `warn_count`, `block_count`, `max_probability` és `test_passed` mezőket. A táblázatot egy automatikusan előállított, rövid értékelő mondat egészíti ki a szakdolgozathoz.

Listázd a korábbi futások archívumait.

```powershell
.\scripts\list_test_runs.ps1
```

Hasonlíts össze két archivált futást.

```powershell
$runA = Read-Host 'First run directory name'
$runB = Read-Host 'Second run directory name'
.\scripts\compare_test_runs.ps1 -RunA $runA -RunB $runB
```

Az összehasonlítás forgatókönyvenként megmutatja mindkét futás engedélyezéseinek, figyelmeztetéseinek és blokkolási döntéseinek számát, valamint a teszt sikerét vagy sikertelenségét. Az eredmény a `logs\run_comparison_<timestamp>.md` Markdown-jelentésbe kerül.

Készíts mérési csomagot a szakdolgozathoz.

```powershell
.\scripts\export_thesis_package.ps1
```

A csomagot egy kiválasztott futás archívumából is exportálhatod.

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory $run
```

Az exportálás során az alábbi mappa jön létre.

```text
logs\thesis_exports\<timestamp>\
```

A mappa tartalmazza az irányítópult másolatát, a CSV- és Markdown-összesítéseket, a JSON-jelentéseket, a `run_metadata.json` fájlt, ha rendelkezésre áll, valamint a `thesis_measurement_summary.md` fájlt. A szakdolgozat beadásához és képernyőképek készítéséhez általában a következő fájlok a leghasznosabbak.

- `dashboard.html`
- `thesis_measurement_summary.md`
- `test_evaluation_summary.md`
- `test_evaluation_summary.csv`
- `test_evaluation_report.json`
- `detection_report.json`
- `alert_report.json`
- `response_report.json`

A szakdolgozati mérés megismételhetősége érdekében minden futás után együtt archiváld az alábbi fájlokat.

- `logs\events.jsonl`
- `logs\detection_report.json`
- `logs\test_evaluation_report.json`
- `logs\alerts.jsonl`
- `logs\alert_report.json`
- `logs\response_actions.jsonl`
- `logs\response_report.json`
- `logs\health_status.json`
- `logs\test_evaluation_summary.md`
- `logs\test_evaluation_summary.csv`
- Az adott futáshoz tartozó `logs\simulator_runs\<timestamp>_<scenario>.json`
- `agent-csharp\RansomwareDefense.Agent\appsettings.json`
## Ellenőrzött teszt valódi titkosítással

A `controlled-real-encryption` biztonságos körülmények között teszteli a gyanúsnak minősülő tevékenységet. A várt eredmény `expected_result=warn_or_block`. A szimulátor saját szöveges tesztfájlokat hoz létre a `C:\RansomwareDefenseTest` mappában, biztonsági másolatot készít róluk, majd AES-sel titkosítja őket, és a kiterjesztésüket `.enc.test` értékre változtatja. A helyreállítás metaadatait a `logs\encryption_test` mappába írja.

A teszt csak akkor fut le, ha létezik a `C:\RansomwareDefenseTest\.ransomware_defense_test_marker` jelölőfájl. A jelölőfájlt az `init-test-directory` paranccsal hozhatod létre. Az eredeti `.txt` fájlokat a `controlled-real-encryption-restore` forgatókönyvvel állíthatod vissza.
