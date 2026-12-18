# Útmutató a mérések futtatásához

## A szkript célja

A `run_measurement.ps1` egyetlen mérési sorozatba fogja össze az alábbi lépéseket.

- A mérés metaadatainak előkészítése
- A szimulátor biztonságos futtatása
- Független tesztadatok (holdout) gyűjtése és kiértékelése
- A folyamat ellenőrzött leállításának bemutatása
- A jelentések exportálása
- Az irányítópult exportálása
- A szakdolgozati mérési csomag exportálása

Akkor használd, ha a mérést meg szeretnéd ismételni, és az összes lépést egyetlen `measurement_id` alapján szeretnéd visszakeresni.

## Biztonsági szabályok

- A `DemoSafe` profilban a `DryRun=true` az elvárt alapbeállítás.
- A `ControlledTerminationDemo` profil csak a `RansomwareDefense.SafeWorker` folyamat ellenőrzött leállítását engedélyezi.
- A `ControlledEncryptionDemo` profilban csak az ellenőrzött titkosítást végző `RansomwareDefense.SafeWorker` folyamat állítható le.
- A projekt nem futtat valódi kártevőt.
- Valódi titkosításra kizárólag az ellenőrzött védelmi tesztben, a szimulátor által a `C:\RansomwareDefenseTest` mappában létrehozott fájlokon kerül sor.
- A tesztek nem végeznek adatvesztést okozó fájlműveleteket.
- A projekt nem állít le tetszőleges folyamatokat.

## Előfeltételek

A gépi tanulási modellt vagy a független tesztadatokat használó mérések előtt indítsd el a Python API-t. A példákban szereplő projektútvonalat igazítsd a saját gépeden lévő mappához.

```powershell
cd C:\Users\KomPhone\Documents\GitHub\ransomware_defender\ml-python
.\.venv\Scripts\activate
python -m uvicorn src.inference_api:app --host 127.0.0.1 --port 8000
```

Az agentet kézzel is elindíthatod.

```powershell
cd C:\Users\KomPhone\Documents\GitHub\ransomware_defender
dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
```

Az indítást a mérést futtató szkriptre is bízhatod.

```powershell
.\scripts\run_measurement.ps1 ... -StartAgent $true
```

A `-StartAgent $true` beállítással a szkript csak akkor indít új agentet, ha nem talál már futó példányt. A meglévő példányt felhasználja, és a mérés végén is futni hagyja. Ha maga indította el az agentet, akkor a mérés végén, illetve hiba vagy megszakítás esetén csak a saját példányát állítja le.

## Alapmérés a `DemoSafe` profillal

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "DemoSafe measurement runner validation" `
  -MeasurementType "Measurement runner validation" `
  -Profile DemoSafe `
  -Repetitions 1 `
  -RunSafeTests $true `
  -OpenDashboard $true
```

## Ellenőrző mérés független tesztadatokkal

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "DemoSafe ML holdout validation" `
  -MeasurementType "ML holdout validation" `
  -Profile DemoSafe `
  -Repetitions 5 `
  -RunHoldoutCollection $true `
  -RunHoldoutEvaluation $true `
  -OpenDashboard $true
```

Ehhez a méréshez a Python API-nak és az agentnek is futnia kell. A független tesztadatok az alábbi CSV-fájlba kerülnek.

```text
logs\holdout\file_activity_holdout.csv
```

## A folyamat ellenőrzött leállításának bemutatása

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled SafeWorker termination demo" `
  -MeasurementType "Controlled termination demo" `
  -Profile ControlledTerminationDemo `
  -RunControlledTerminationDemo $true `
  -OpenDashboard $true
```

Ez az üzemmód kizárólag a `ControlledTerminationDemo` profillal használható. Csak a `RansomwareDefense.SafeWorker` folyamat állítható le. A `DemoSafe` profilt tilos tényleges folyamatleállításra használni.

## A titkosítás megakadályozásának ellenőrzött mérése

Profilváltás előtt állíts le minden agent- és SafeWorker-példányt. A mérést futtató szkript ellenőrzi az aktív profilt, de nem vált automatikusan másikra.

Ellenőrizd az aktív profilt.

```powershell
.\scripts\print_current_profile.ps1
```

Válts a `ControlledEncryptionDemo` profilra.

```powershell
.\scripts\switch_profile.ps1 -Profile ControlledEncryptionDemo
```

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled real encryption prevention" `
  -MeasurementType "Controlled encryption prevention" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -OpenDashboard $true
```

Ebben az üzemmódban egy ellenőrzött SafeWorker-folyamat futtatja a `controlled-real-encryption` forgatókönyvet. Ehhez szükség van a `C:\RansomwareDefenseTest\.ransomware_defense_test_marker` jelölőfájlra. A teszt kizárólag a szimulátor által létrehozott fájlokat érinti, a helyreállítás metaadatait pedig a `logs\encryption_test` mappába írja. A rendszer csak a `RansomwareDefense.SafeWorker` folyamatot állíthatja le ténylegesen, miután sikeresen ellenőrizte a végrehajtó folyamat állapotát, a célmappát, a biztonsági jelölőfájlt, a folyamat nevét és a SafeWorker futtatható fájljának útvonalát. A `DemoSafe` profilban a rendszer csak naplózza, mit tenne a próbafuttatás során.

A megelőzési mérés eredménye az alábbi fájlba kerül.

```text
logs\controlled_encryption_prevention_report.json
```

A mérés végén válts vissza a `DemoSafe` profilra.

```powershell
.\scripts\switch_profile.ps1 -Profile DemoSafe
```

## Profilváltás

Ellenőrizd az aktív profilt.

```powershell
.\scripts\print_current_profile.ps1
```

Így válthatsz a `DemoSafe` profilra.

```powershell
.\scripts\switch_profile.ps1 -Profile DemoSafe
```

Így válthatsz a `ControlledEncryptionDemo` profilra.

```powershell
.\scripts\switch_profile.ps1 -Profile ControlledEncryptionDemo
```

A megelőzési mérés lépései

1. Állíts le minden agent- és SafeWorker-példányt.
2. Válts profilt.

```powershell
.\scripts\switch_profile.ps1 -Profile ControlledEncryptionDemo
```

3. Futtasd a mérést.

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled real encryption prevention validation" `
  -MeasurementType "Controlled encryption prevention" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -StartAgent $true `
  -AgentReadyTimeoutSeconds 60 `
  -OpenDashboard $true
```

4. Válts vissza az eredeti profilra.

```powershell
.\scripts\switch_profile.ps1 -Profile DemoSafe
```

## Kimeneti fájlok

- `logs\run_metadata.json`
- `logs\test_evaluation_report.json`
- `logs\detection_report.json`
- `logs\alert_report.json`
- `logs\response_report.json`
- `logs\dashboard.html`
- `logs\thesis_exports\<measurement_id>\thesis_measurement_summary.md`
- `logs\thesis_exports\<measurement_id>\dashboard.html`
- `logs\simulator_runs\*.json`
- `logs\holdout\file_activity_holdout.csv`
- `logs\holdout\holdout_collection_summary.json`
- `logs\holdout\file_activity_holdout_evaluation_report.json`
- `logs\controlled_encryption_prevention_report.json`

## A mérés és az egyes forgatókönyvek azonosítói

A mérés azonosítója a teljes mérési sorozatra vonatkozik. A `run_metadata.json` fájlban találod meg.

A `run_id` a szimulátor egyetlen futását azonosítja a mérési sorozaton belül, például a `suspicious-rename` forgatókönyv egy futását.

A szakdolgozati export és az irányítópult elsődleges azonosítója a `measurement_id`. A szimulátor egyes JSON-fájljaiban megmarad a forgatókönyv futásához tartozó `run_id`.

## A méréshez tartozó adatok kiválasztása

A `-CleanLogs $true` beállítás választható. A jelentéseknek akkor is reprodukálhatónak kell maradniuk, ha a `logs` mappában korábbi fájlok is vannak.

A mérést futtató és az adatokat exportáló szkriptek a következő szabályok alapján szűrnek.

- Ha a fájl tartalmaz `measurement_id` mezőt, csak az aktuális méréssel megegyező azonosító esetén kerül be az eredményekbe.
- A `measurement_id` nélküli régi fájlok akkor kerülnek be, ha a bennük rögzített időbélyeg a mérés kezdete (`started_at`) és a mérés végét követő 30. másodperc (`finished_at + 30 seconds`) közé esik.
- A fájl létrehozási vagy módosítási idejét csak akkor veszik figyelembe, ha a régi fájlban nincs időbélyeg.
- A `test_evaluation_report.json`, az irányítópult, a szakdolgozati összesítés és a forgatókönyvek futási metaadatai csak az aktuális mérés adatait tartalmazzák.

Az exportba kizárólag a kiválasztott mérés kerül be. A szkriptek kihagyják a más futásokhoz tartozó forgatókönyvek eredményeit és a JSONL-fájlokban rögzített döntéseket.

## Hibaelhárítás

### Az agent nem fut

Indítsd el kézzel az agentet, vagy a mérés indításakor add meg a `-StartAgent $true` beállítást.

Ezzel a paranccsal listázhatod az észlelt agentfolyamatokat.

```powershell
Get-CimInstance Win32_Process |
  Where-Object { $_.CommandLine -like "*RansomwareDefense.Agent*" } |
  Select-Object ProcessId, Name, CommandLine
```

### Az agent nem vált üzemkésszé

Ha a `run_measurement.ps1` az `Agent did not become ready` üzenetet írja ki, ellenőrizd a következő fájlokat.

```text
logs\measurement_agent_stdout.log
logs\measurement_agent_stderr.log
logs\health_status.json
```

Ha a szabványos kimeneten megjelenik az `Application started`, a `health_status=healthy` vagy a `Health status healthy` üzenet, az agent valószínűleg rendben elindult. Ilyenkor érdemes megvizsgálni, hogyan ismeri fel a szkript az üzemkész állapotot. A szkript kiírja az agent folyamatazonosítóját (PID), jelzi, hogy fut-e még a folyamat, és létezik-e a `health_status.json` fájl. Megjeleníti a szabványos kimenet és a hibakimenet naplóinak elérési útját, valamint mindkét napló utolsó 30 sorát is.

A várakozási időt is megnövelheted.

```powershell
.\scripts\run_measurement.ps1 ... -StartAgent $true -AgentReadyTimeoutSeconds 90
```

### A Python API nem érhető el

A gépi tanulási modellt vagy a független tesztadatokat használó mérések előtt az `ml-python` mappából indítsd el a modell előrejelzéseit kiszolgáló FastAPI-alkalmazást.

### Egy másik folyamat használja az `events.jsonl` fájlt

Ez általában azt jelzi, hogy egyszerre több agentpéldány fut, vagy a méréssel egy időben egy másik szkript vagy exportálási folyamat is használja a naplót.

Ellenőrizd a futó agentpéldányokat.

```powershell
Get-CimInstance Win32_Process |
  Where-Object { $_.CommandLine -like "*RansomwareDefense.Agent*" } |
  Select-Object ProcessId, Name, CommandLine
```

Ha több példányt látsz, a mérés újraindítása előtt állítsd le a feleslegeseket.

### A háttérben maradt agent leállítása

Ha egy korábbi mérés után az agent a háttérben maradt, az alábbi módon állíthatod le kézzel.

```powershell
Get-CimInstance Win32_Process |
  Where-Object { $_.CommandLine -like "*RansomwareDefense.Agent*" } |
  ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
```

### Hiányzó futásazonosító (`Run ID: n/a`)

A szakdolgozati összesítésekben már nem kellene megjelennie a `Run ID: n/a` jelzésnek. Ha mégis látod, ellenőrizd a `logs\run_metadata.json` fájlt, majd a `scripts\run_measurement.ps1` szkripttel indítsd újra a mérést, hogy az exportáláskor rendelkezésre álljon egy érvényes `measurement_id`.

## Ajánlott munkamenet

1. Indítsd el a Python API-t.
2. Futtasd a mérést a szkripttel.
3. Ellenőrizd az irányítópultot.
4. Ellenőrizd a szakdolgozati exportot.
5. Archiváld az eredményeket.

## Tesztelés

Fejlesztés közben használd az alapértelmezett, gyors egységteszteket. Ezek kihagyják azokat a szimulációkat és kézi méréseket, amelyek sok fájlt hoznak létre vagy elindítják a SafeWorkert.

```powershell
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter "Category!=Integration&Category!=LongRunning&Category!=Manual"
```

Ha csak a projektet szeretnéd lefordítani, futtasd az alábbi parancsot.

```powershell
dotnet build
```

A szkript- és integrációs teszteket így indíthatod el.

```powershell
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter "Category=Integration"
```

A hosszabb vagy kézi tesztekhez ezt a parancsot használd.

```powershell
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter "Category=LongRunning|Category=Manual"
```
## Az ellenőrzött valódi titkosítás biztonsági feltételei

A `DemoSafe` profilú mérés tartalmazhatja a `controlled-real-encryption` forgatókönyvet. Ez valódi AES-titkosítást végez kizárólag a szimulátor által a `C:\RansomwareDefenseTest` mappában létrehozott fájlokon. A futtatáshoz szükséges a `.ransomware_defense_test_marker` jelölőfájl. A teszt a helyreállításhoz szükséges kulcs és inicializálóvektor (IV) adatait a `logs\encryption_test` mappába menti. A fájlok visszaállítását a `controlled-real-encryption-restore` forgatókönyv támogatja.

Ez egy ellenőrzött védelmi teszt. A projekt nem futtat zsarolóvírust. Tilos a tesztet felhasználói mappákon, az Asztalon, a Dokumentumok mappában, teljes meghajtókon vagy tetszőlegesen kiválasztott mappafákon futtatni.
