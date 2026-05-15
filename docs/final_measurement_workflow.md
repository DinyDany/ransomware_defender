# Vegso ketlepcsos meresi workflow

Ez a workflow kulon kezeli a normal DemoSafe detektalasi merest es a ControlledTerminationDemo kontrollalt SafeWorker leallitasi demonstraciot. A ket meres szandekosan kulon fut: a DemoSafe vegig DryRun, a ControlledTerminationDemo pedig csak a sajat, artalmatlan `RansomwareDefense.SafeWorker` tesztfolyamatra engedelyez kontrollalt leallitast.

## 1. DemoSafe meres futtatasa

Opcionalis elokeszites: ha a szakdolgozati mereshez file-activity-window ML eredmenyeket is szeretnel dokumentalni, gyujts tanitoadatot es tanitsd ujra a modellt a vegso meres elott:

```powershell
.\scripts\run_training_data_collection.ps1
.\scripts\train_file_activity_model.ps1
```

Ellenorzes:

```powershell
Get-Content .\ml-python\models\file_activity_model_metadata.json
```

Ha kifejezetten false positive elemzéshez és modellbővítéshez több benign/suspicious safe mintát szeretnél gyűjteni, használd az extended adatgyűjtést:

```powershell
.\scripts\run_training_data_collection_extended.ps1
```

Ez alapból 10 ismétlést futtat, megőrzi a korábbi `logs\training\file_activity_training_windows.csv` fájlt, és `logs\training\training_data_collection_summary.json` összefoglalót készít.

Ez a lepes csak artalmatlan SafeSimulator szcenariokat futtat DemoSafe modban. A ControlledTerminationDemo nem resze az adatgyujtesnek.

1. Ellenorizd az aktualis profilt:

```powershell
.\scripts\print_current_profile.ps1
```

2. Allitsd az agent profilt `DemoSafe` ertekre az `agent-csharp\RansomwareDefense.Agent\appsettings.json` fajlban, majd inditsd ujra az agentet.

3. Torold az aktualis meresi logokat, hogy ControlledTerminationDemo eredmeny ne keveredjen a DemoSafe meresbe:

```powershell
.\scripts\clear_measurement_logs.ps1
```

Alapertelmezetten ez nem torli a `logs\training\file_activity_training_windows.csv` tanitoadatot, es nem torli az archivumokat (`logs\runs`, `logs\thesis_exports`, `logs\final_measurements`).

4. Inditsd a Python inference API-t:

```powershell
cd ml-python
python -m uvicorn src.inference_api:app --host 127.0.0.1 --port 8000
```

5. Egy masik PowerShell ablakban inditsd a C# agentet:

```powershell
dotnet run --project .\agent-csharp\RansomwareDefense.Agent
```

6. Futtasd a normal biztonsagos szcenariokat:

```powershell
.\scripts\run_safe_tests.ps1 -CleanLogs $true
```

7. Exportald a szokasos riportokat. A dashboardnal adj meg meresi azonositot, hogy a fejlécbol egyertelmu legyen, melyik merest nezed:

```powershell
.\scripts\export_test_report.ps1
.\scripts\export_dashboard.ps1 -MeasurementName "DemoSafe thesis measurement" -MeasurementType "DemoSafe safe test" -MeasurementId "20260509_final_DemoSafe"
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

8. Exportald a DemoSafe profilt a vegso meresi csomagba. Jegyezd meg a `MeasurementName` erteket, mert ugyanezt kell hasznalni a ControlledTerminationDemo meresnel is:

```powershell
.\scripts\export_final_measurement_package.ps1 -MeasurementName "20260509_final"
```

## 2. ControlledTerminationDemo meres futtatasa

1. Allitsd az agent profilt `ControlledTerminationDemo` ertekre az `appsettings.json` fajlban.

2. Torold az aktualis meresi logokat, hogy a DemoSafe eredmenyek ne keveredjenek a controlled termination demonstracioba:

```powershell
.\scripts\clear_measurement_logs.ps1
```

3. Inditsd ujra az agentet, majd ellenorizd a profilt:

```powershell
.\scripts\print_current_profile.ps1
```

4. Futtasd a kontrollalt SafeWorker demonstraciot:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-termination-demo
```

5. Exportald a kontrollalt leallitasi riportot:

```powershell
.\scripts\export_controlled_termination_report.ps1
```

6. Exportald a tobbi riportot:

```powershell
.\scripts\export_test_report.ps1
.\scripts\export_dashboard.ps1 -MeasurementName "Controlled termination thesis measurement" -MeasurementType "Controlled termination demo" -MeasurementId "20260509_final_ControlledTerminationDemo"
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

7. Exportald a ControlledTerminationDemo profilt ugyanabba a vegso meresi csomagba, ugyanazzal a `MeasurementName` ertekkel:

```powershell
.\scripts\export_final_measurement_package.ps1 -MeasurementName "20260509_final"
```

## 3. Visszaallas DemoSafe profilra

A kontrollalt demonstracio utan allitsd vissza az `appsettings.json` fajlban:

```json
"Profile": "DemoSafe"
```

Inditsd ujra az agentet, hogy a biztonsagos DryRun profil legyen aktiv.

## 4. final_measurement_overview.md hasznalata

A vegso ketlepcsos csomag itt jon letre:

```text
logs\final_measurements\<MeasurementName>\
```

A gyokerben talalhato:

```text
final_measurement_overview.md
```

Ez osszefoglalja:

- DemoSafe meres statuszat
- ControlledTerminationDemo meres statuszat
- benign baseline es file-activity ML training eredmenyeket, ha a riportok leteznek
- file-activity ML es heurisztika osszehasonlitasi eredmenyeit, ha a `file_activity_model_comparison_report.json` letezik
- DemoSafe DryRun eredmenyeit
- ControlledTerminationDemo SafeWorker-only kontrollalt leallitasi eredmenyet
- biztonsagi megjegyzeseket

Szakdolgozatban ezt a fajlt erdemes a ket meresi ag rovid osszefoglalojakent hasznalni.

Ha a dashboard vagy thesis export `Mixed/stale measurement data` figyelmeztetest mutat, akkor az aktualis `logs\` mappa valoszinuleg tobb meresi tipus eredmenyeit tartalmazza. Ilyenkor futtasd a `clear_measurement_logs.ps1` scriptet, majd exportald ujra kulon a DemoSafe es ControlledTerminationDemo merest.

Ha egy vegso meresi csomag profil mappajabol szeretnel thesis exportot kesziteni, explicit add meg a bemenetet:

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs\final_measurements\<measurement>\<profile>
```

A thesis export nem hasznalja bemeneti forraskent a `logs\thesis_exports` mappat, mert az mar export eredmeny, nem nyers meres.

## 4/a. File Activity ML reporting-only eredmenyek ertelmezese

A file-activity-window ML modell jelenleg reporting-only modban fut:

- nem irja felul a `FILE_ACTIVITY_HEURISTIC` donteset
- nem indit folyamatleallitast
- a vegso allow/warn/block tovabbra is a heurisztikabol jon
- az eredmenye csak osszehasonlitasi es kutatasi celra kerul a riportokba

A fo riport:

```text
logs\file_activity_model_comparison_report.json
```

Fontos mezok:

- `agreement_count`: heurisztika es ML azonos sulyossagot jelzett
- `disagreement_count`: elteres volt
- `ml_higher_count`: az ML magasabb sulyossagot javasolt
- `heuristic_higher_count`: a heurisztika volt szigorubb
- `model_unavailable_count`: a modell/API nem adott hasznalhato eredmenyt
- `scenario_breakdown`: scenario szerinti bontas, peldaul `benign-project-build`
- `latest_disagreements`: az elteresek scenario metaadatai (`scenario`, `scenario_type`, `label`, `expected_result`, `run_id`)

Szakdolgozati ertelmezes: ez a riport a kesobbi decision fusion elokeszitese, vagyis annak vizsgalata, hogy a tanitott modell hogyan viszonyul a jelenlegi biztonsagi heurisztikahoz.

## 4/b. False positive analysis

A joindulatu baseline meres utan a `logs\benign_baseline_report.json` `false_positive_analysis` resze mutatja, mely benign szcenariok kaptak teves block dontest. A `benign-project-build` tipikusan `build_or_cache_activity` kategoriaba kerulhet: sok create/change esemeny rovid idon belul, de nem ransomware-szeru rename/delete minta.

Fontos: ezt nem globalis block kuszob emelessel kezeljuk elsokent. A javasolt workflow tobb joindulatu build/cache training ablak gyujtese, majd a file-activity-window modell ujratanitasa es reporting-only osszehasonlitasa.

A build/cache-like downgrade nem whitelist, es nem a scenario nev alapjan mukodik. Csak altalanos path/kiterjesztes jeleket hasznal (`bin`, `obj`, `cache`, `tmp`, `node_modules`, `dist`, `build`, `target`, `packages`, `.dll`, `.pdb`, `.obj`, `.cache`, `.tmp`, `.log`), es csak akkor csokkentheti a block dontest warnra, ha a rename/delete aktivitás alacsony. Tomeges rename/delete vagy gyanus extension-change tovabbra is blockolhato.

## 4/c. File Activity ML validacio kemenyitese

A file-activity-window modell metrikait nem soronkenti random split alapjan ertekeljuk, ha van hasznalhato csoportosito adat. A training pipeline sorrendje:

- `run_id` szerinti `GroupShuffleSplit`, ha elerheto
- `scenario` szerinti csoportos split, ha nincs eleg `run_id`
- soronkenti random split csak fallbackkent, leakage warninggal

Ez azert fontos, mert ugyanazon SafeSimulator futas 5 masodperces ablakai nagyon hasonloak lehetnek. Ha ugyanaz a `run_id` egyszerre lenne train es test halmazban, a metrikak tul optimistak lennenek.

Holdout validacio kulon gyujtott adatokkal:

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
```

Ez kulon holdout CSV-t ir:

```text
logs\holdout\file_activity_holdout.csv
```

Ezutan ertekelheto a mar betanitott modell:

```powershell
.\scripts\evaluate_file_activity_holdout.ps1
```

Ez `logs\file_activity_model_holdout_report.json` fajlt keszit, es ellenorzi a training/holdout run_id overlapet.

### Teljes File Activity ML holdout workflow

Training:

```powershell
.\scripts\run_training_data_collection_extended.ps1 -Repetitions 10
.\scripts\train_file_activity_model.ps1
```

Holdout:

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
.\scripts\evaluate_file_activity_holdout.ps1
```

Export:

```powershell
.\scripts\export_dashboard.ps1 -InputDirectory .\logs -MeasurementName "DemoSafe ML holdout validation" -MeasurementType "ML holdout validation"
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

## 5. Mit bizonyit a ket profil?

### DemoSafe

- `DryRun=true`
- nincs valodi folyamatleallitas
- a biztonsagos SafeSimulator szcenariok allow/warn/block eredmenyeit dokumentalja
- a detektalasi, alert, response-planning, health es dashboard riportokat ellenorzi
- a JSON/JSONL riportok ISO timestampet tartanak meg gepi feldolgozashoz, a HTML/Markdown exportok pedig helyi, olvashato `MM/dd/yyyy HH:mm:ss` datumformatumot hasznalnak

### ControlledTerminationDemo

- `DryRun=false` ebben a profilban nem hiba, hanem a kontrollalt SafeWorker demonstracio feltetele
- csak a `RansomwareDefense.SafeWorker` tesztfolyamat allithato le
- valodi ransomware nem fut
- fajltitkosito vagy rombolo muvelet nem tortenik
- sikeres meresnel `controlled_termination_successful=true`, `successful_test_terminations >= 1`, es `real_action_result=controlled_test_process_terminated`

## 6. Fontos biztonsagi hatarok

- A script nem allit at profilt automatikusan.
- A script nem indit malware-t es nem vegez detektalasi logika modositasokat.
- A ControlledTerminationDemo nem resze a normal DemoSafe tesztcsomagnak.
- Altalanos folyamatleallitas tovabbra sincs engedelyezve.
- A kontrollalt leallitas kizarolag a sajat SafeWorker tesztfolyamatra vonatkozik.
# Controlled Real Encryption Workload

For DemoSafe encryption-behavior validation, initialize the protected test directory before running the scenario:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- init-test-directory
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-real-encryption
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-real-encryption-restore
```

The workload uses real AES encryption only on SafeSimulator test files in `C:\RansomwareDefenseTest`, requires the safety marker, and saves restore metadata under `logs\encryption_test`. It is not ransomware and is not usable for arbitrary user folders or full-drive operation.
