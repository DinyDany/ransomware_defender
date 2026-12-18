# Kétlépcsős mérés a DemoSafe és a ControlledTerminationDemo profillal

A DemoSafe mérés megfigyelő módban (`DryRun`) dokumentálja a felismerést. A ControlledTerminationDemo külön futásban ellenőrzi a kijelölt `RansomwareDefense.SafeWorker` tesztfolyamat leállítását. A két mérés eredményét közös csomag foglalja össze. A böngészős indítást a [vezérlő útmutatója](local_controller.md) ismerteti.

## 1. Mérés a DemoSafe profillal

Ha a szakdolgozatban a fájlműveleteket időablakonként értékelő gépi tanulási modell eredményeit is bemutatod, a végső mérés előtt gyűjts tanítóadatokat, és tanítsd újra a modellt.

```powershell
.\scripts\run_training_data_collection.ps1
.\scripts\train_file_activity_model.ps1
```

Ellenőrizd a modell metaadatait.

```powershell
Get-Content .\ml-python\models\file_activity_model_metadata.json
```

A téves riasztások elemzéséhez és a modell bővítéséhez a kibővített adatgyűjtéssel több ártalmatlan és gyanúsnak tűnő, biztonságos tesztmintát gyűjthetsz.

```powershell
.\scripts\run_training_data_collection_extended.ps1
```

A szkript alapértelmezés szerint 10 ismétlést futtat. Megőrzi a korábbi `logs\training\file_activity_training_windows.csv` fájlt, és összesítést készít a `logs\training\training_data_collection_summary.json` fájlban.

Ez a lépés csak ártalmatlan SafeSimulator-forgatókönyveket futtat DemoSafe módban. A ControlledTerminationDemo kimarad az adatgyűjtésből.

1. Ellenőrizd az aktuális profilt.

```powershell
.\scripts\print_current_profile.ps1
```

2. Állítsd az agent profilját `DemoSafe` értékre az `agent-csharp\RansomwareDefense.Agent\appsettings.json` fájlban, majd indítsd újra az agentet.

3. Töröld az aktuális mérési naplókat, hogy a ControlledTerminationDemo eredményei ne keveredjenek a DemoSafe mérés adataival.

```powershell
.\scripts\clear_measurement_logs.ps1
```

A szkript alapértelmezés szerint megőrzi a `logs\training\file_activity_training_windows.csv` tanítóadatokat és az archívumokat (`logs\runs`, `logs\thesis_exports`, `logs\final_measurements`).

4. Indítsd el a modell előrejelzéseit kiszolgáló Python API-t.

```powershell
cd ml-python
python -m uvicorn src.inference_api:app --host 127.0.0.1 --port 8000
```

5. Egy másik PowerShell-ablakban indítsd el a C#-agentet.

```powershell
dotnet run --project .\agent-csharp\RansomwareDefense.Agent
```

6. Futtasd a szokásos biztonságos forgatókönyveket.

```powershell
.\scripts\run_safe_tests.ps1 -CleanLogs $true
```

7. Készítsd el a jelentéseket a mérés saját metaadataival. A mérés azonosítóját a `run_metadata.json` fájl tartalmazza.

```powershell
.\scripts\export_test_report.ps1
.\scripts\export_dashboard.ps1 -InputDirectory .\logs
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

8. Exportáld a DemoSafe mérés eredményeit a végső mérési csomagba. Jegyezd fel a `MeasurementName` értékét, mert a ControlledTerminationDemo mérésnél is ugyanezt kell használnod.

```powershell
.\scripts\export_final_measurement_package.ps1 -MeasurementName "demo_es_leallitas"
```

## 2. Mérés a ControlledTerminationDemo profillal

1. Állítsd az agent profilját `ControlledTerminationDemo` értékre az `appsettings.json` fájlban.

2. Töröld az aktuális mérési naplókat, hogy a DemoSafe eredményei ne keveredjenek az ellenőrzött leállítás adataival.

```powershell
.\scripts\clear_measurement_logs.ps1
```

3. Indítsd újra az agentet, majd ellenőrizd a profilt.

```powershell
.\scripts\print_current_profile.ps1
```

4. Futtasd a SafeWorker ellenőrzött leállítását bemutató tesztet.

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-termination-demo
```

5. Exportáld az ellenőrzött leállítás jelentését.

```powershell
.\scripts\export_controlled_termination_report.ps1
```

6. Exportáld a többi jelentést.

```powershell
.\scripts\export_test_report.ps1
.\scripts\export_dashboard.ps1 -InputDirectory .\logs
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

7. Exportáld a ControlledTerminationDemo mérés eredményeit ugyanabba a végső mérési csomagba. A `MeasurementName` értéke egyezzen meg a DemoSafe mérésnél megadott névvel.

```powershell
.\scripts\export_final_measurement_package.ps1 -MeasurementName "demo_es_leallitas"
```

## 3. Visszaállás a DemoSafe profilra

Az ellenőrzött leállítás bemutatója után állítsd vissza a profilt az `appsettings.json` fájlban.

```json
"Profile": "DemoSafe"
```

Indítsd újra az agentet, hogy ismét a biztonságos DryRun mód legyen aktív.

## 4. A `final_measurement_overview.md` használata

A kétlépcsős mérés végső csomagja az alábbi mappában jön létre.

```text
logs\final_measurements\<MeasurementName>\
```

A csomag gyökérmappájában találod az áttekintő fájlt.

```text
final_measurement_overview.md
```

Az áttekintés a következőket foglalja össze.

- A DemoSafe mérés állapota
- A ControlledTerminationDemo mérés állapota
- Az ártalmatlan tevékenységek alapmérésének és a fájlműveleteket elemző modell tanításának eredményei, ha elkészültek a jelentések
- A fájlműveleteket elemző modell és a heurisztika összehasonlítása, ha létezik a `file_activity_model_comparison_report.json` fájl
- A DemoSafe próbafuttatásának eredményei
- A kizárólag a SafeWorkerre vonatkozó ellenőrzött leállítás eredménye a ControlledTerminationDemo profilban
- Biztonsági megjegyzések

Ha az irányítópulton vagy a szakdolgozati exportban a `Mixed/stale measurement data` figyelmeztetés jelenik meg, a `logs\` mappa valószínűleg többféle mérés eredményeit tartalmazza. Ilyenkor futtasd a `clear_measurement_logs.ps1` szkriptet, majd külön-külön exportáld újra a DemoSafe és a ControlledTerminationDemo mérés eredményeit.

Ha egy végső mérési csomag egyik profilmappájából szeretnél szakdolgozati exportot készíteni, add meg a bemeneti mappát.

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs\final_measurements\<measurement>\<profile>
```

A szakdolgozati export a nyers mérési adatokat használja bemenetként. A `logs\thesis_exports` mappa már exportált eredményeket tartalmaz, ezért nem használható erre a célra.

## 4/a. A fájlműveleteket elemző modell eredményeinek értelmezése

A fájlműveleteket időablakonként kiértékelő gépi tanulási modell jelenleg csak a jelentésekhez szolgáltat adatokat.

- Nem írja felül a `FILE_ACTIVITY_HEURISTIC` döntését.
- Nem kezdeményezi folyamatok leállítását.
- A végső döntést (`allow`, `warn` vagy `block`) továbbra is a heurisztika hozza meg.
- A modell eredményei kizárólag összehasonlítási és kutatási célból kerülnek a jelentésekbe.

Az összehasonlítás fő jelentése itt található.

```text
logs\file_activity_model_comparison_report.json
```

A legfontosabb mezők jelentése

- `agreement_count` – Hány esetben jelzett azonos súlyosságot a heurisztika és a modell.
- `disagreement_count` – Hány esetben tért el a két értékelés.
- `ml_higher_count` – Hány esetben javasolt a modell magasabb súlyossági szintet.
- `heuristic_higher_count` – Hány esetben volt szigorúbb a heurisztika.
- `model_unavailable_count` – Hányszor nem adott használható eredményt a modell vagy az API.
- `scenario_breakdown` – Eredmények forgatókönyvenkénti bontásban, például a `benign-project-build` tesztre.
- `latest_disagreements` – A legutóbbi eltérésekhez tartozó forgatókönyvek metaadatai (`scenario`, `scenario_type`, `label`, `expected_result`, `run_id`).

A jelentés alapján a szakdolgozatban összehasonlítható a tanított modell és a jelenlegi biztonsági heurisztika értékelése. Ez az elemzés előkészíti a két eljárás döntéseinek későbbi egyesítését.

## 4/b. A téves riasztások elemzése

Az ártalmatlan tevékenységek alapmérése után a `logs\benign_baseline_report.json` fájl `false_positive_analysis` része mutatja meg, mely ártalmatlan forgatókönyveknél javasolt tévesen blokkolást a rendszer. A `benign-project-build` gyakran a `build_or_cache_activity` kategóriába kerül. Ilyenkor rövid idő alatt sok fájl jön létre vagy változik meg, de a zsarolóvírusokra jellemző tömeges átnevezés és törlés elmarad.

A teljes rendszerre érvényes blokkolási küszöböt első lépésként hagyd változatlanul. Gyűjts több tanítási időablakot ártalmatlan fordítási és gyorsítótárazási műveletekről, majd tanítsd újra a modellt. Az új eredményeket a jelentésekben hasonlítsd össze a heurisztika döntéseivel, a tényleges döntéshozatal módosítása nélkül.

A fordításra vagy gyorsítótárazásra jellemző műveletek enyhébb elbírálása független a forgatókönyv nevétől, és nem ad automatikus mentességet. A rendszer az útvonalak és kiterjesztések általános jellemzőit vizsgálja (`bin`, `obj`, `cache`, `tmp`, `node_modules`, `dist`, `build`, `target`, `packages`, `.dll`, `.pdb`, `.obj`, `.cache`, `.tmp`, `.log`). Csak kevés átnevezés és törlés esetén enyhítheti a blokkolási javaslatot (`block`) figyelmeztetésre (`warn`). Tömeges átnevezés, törlés vagy gyanús kiterjesztésváltás továbbra is blokkolási döntést válthat ki.

## 4/c. A fájlműveleteket elemző modell megbízhatóbb ellenőrzése

Ha rendelkezésre állnak megfelelő csoportosító adatok, a modell kiértékeléséhez a tanító- és a teszthalmazt csoportonként választjuk szét. A tanítás során az alábbi sorrendben választunk módszert.

- Ha lehetséges, a `GroupShuffleSplit` eljárást használjuk `run_id` szerinti csoportosítással.
- Ha nincs elég különböző `run_id`, a `scenario` mező alapján csoportosítunk.
- A soronkénti véletlen felosztás csak végső lehetőség. Ilyenkor a rendszer figyelmeztet a tanító- és tesztadatok közötti adatszivárgás veszélyére.

Egyetlen SafeSimulator-futás öt másodperces időablakai nagyon hasonlóak lehetnek. Ha azonos `run_id` értékű adatok szerepelnének a tanító- és a teszthalmazban is, a mérőszámok túl kedvező képet adnának a modell teljesítményéről.

A független ellenőrzéshez külön gyűjts tesztadatokat (holdout).

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
```

A szkript a tesztadatokat külön CSV-fájlba írja.

```text
logs\holdout\file_activity_holdout.csv
```

Ezután értékeld ki a már betanított modellt.

```powershell
.\scripts\evaluate_file_activity_holdout.ps1
```

A szkript elkészíti a `logs\file_activity_model_holdout_report.json` jelentést, és ellenőrzi, van-e közös `run_id` a tanítóadatok és a független tesztadatok között.

### A fájlműveleteket elemző modell tanításának és független ellenőrzésének teljes menete

Először gyűjts tanítóadatokat, és tanítsd be a modellt.

```powershell
.\scripts\run_training_data_collection_extended.ps1 -Repetitions 10
.\scripts\train_file_activity_model.ps1
```

Ezután gyűjts független tesztadatokat, és értékeld ki a modellt.

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
.\scripts\evaluate_file_activity_holdout.ps1
```

Végül exportáld az eredményeket.

```powershell
.\scripts\export_dashboard.ps1 -InputDirectory .\logs -MeasurementName "DemoSafe ML holdout validation" -MeasurementType "ML holdout validation"
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

## 5. Mit igazol a két mérés?

### DemoSafe

- `DryRun=true`
- Nincs tényleges folyamatleállítás.
- A mérés rögzíti a biztonságos SafeSimulator-forgatókönyvek eredményeit (`allow`, `warn`, `block`).
- A mérés során ellenőrizhető az észlelési jelentés, a riasztások és a tervezett válaszműveletek összesítése, az állapotjelentés és az irányítópult.
- A JSON- és JSONL-jelentések gépi feldolgozásra alkalmas ISO-időbélyegeket tartalmaznak. A HTML- és Markdown-jelentések az eseményeket helyi idő szerint mutatják.

### ControlledTerminationDemo

- A `DryRun=false` beállítás a SafeWorker ellenőrzött leállításának feltétele.
- Kizárólag a `RansomwareDefense.SafeWorker` tesztfolyamat állítható le.
- A bemutató nem futtat valódi zsarolóvírust.
- A bemutató során nincs fájltitkosítás vagy adatvesztést okozó művelet.
- Sikeres mérés esetén a jelentésben `controlled_termination_successful=true`, `successful_test_terminations >= 1` és `real_action_result=controlled_test_process_terminated` szerepel.

## 6. Fontos biztonsági korlátok

- A szkript nem vált automatikusan profilt.
- A szkript nem indít kártevőt, és nem módosítja az észlelési szabályokat.
- A ControlledTerminationDemo külön fut a szokásos DemoSafe tesztcsomagtól.
- Tetszőleges folyamatok leállítása továbbra is tiltott.
- Az ellenőrzött leállítás kizárólag a projekt saját SafeWorker tesztfolyamatára vonatkozik.
## 7. Ellenőrzött teszt valódi titkosítással

Ha a DemoSafe profilban a titkosítás közbeni viselkedést is vizsgálod, a forgatókönyv futtatása előtt készítsd elő a védett tesztmappát.

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- init-test-directory
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-real-encryption
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-real-encryption-restore
```

A teszt kizárólag a SafeSimulator által a `C:\RansomwareDefenseTest` mappában létrehozott tesztfájlokon végez valódi AES-titkosítást. A futtatáshoz szükség van a biztonsági jelölőfájlra. A helyreállítás metaadatai a `logs\encryption_test` mappába kerülnek. A teszt nem futtat zsarolóvírust, és nem használható tetszőleges felhasználói mappákon vagy teljes meghajtókon.
