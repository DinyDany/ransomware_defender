# Hibaelhárítás a független tesztadatok (holdout) gyűjtéséhez

## Nem került új sor a fájlba (`rows_added = 0`)

Ha a `run_file_activity_holdout_collection.ps1` lefutott, de az összesítésben `rows_added: 0` látható, annak két valószínű oka van.
1. Az agent nem futott.
2. Az agent nem töltötte újra a beállításokat.

### 1. megoldás – Az agent automatikus indítása a `-StartAgent` paraméterrel (ajánlott)

A `-StartAgent $true` beállítással a szkript automatikusan elindíthatja az agentet.

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true
```

A szkript a következő lépéseket hajtja végre.
1. Ellenőrzi, hogy fut-e az agent.
2. Ha az agent még nem fut, elindítja a háttérben.
3. Legfeljebb 30 másodpercig vár, amíg az agent üzemkész lesz.
4. Lefuttatja a független tesztadatok gyűjtéséhez szükséges forgatókönyveket.
5. A futás végén leállítja az agentet.
6. Visszaállítja az eredeti `appsettings.json` fájlt.

### 2. megoldás – Az agent kézi újraindítása

Ha magad szeretnéd indítani és leállítani az agentet, kövesd az alábbi lépéseket.

1. **Állítsd le az agentet**, ha fut. A következő parancs minden `dotnet` nevű folyamatot kényszerítetten leállít. Ha más .NET-alkalmazás is fut, az agent saját konzoljában használd a `Ctrl+C` billentyűkombinációt.
   ```powershell
   Stop-Process -Name dotnet -Force
   ```

2. **Indítsd el az agentet.**
   ```powershell
   dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
   ```

3. **Várd meg, amíg az agent üzemkész lesz.** A konzolon meg kell jelenniük az indítási üzeneteknek.

4. **Indítsd el a tesztadatok gyűjtését** egy másik terminálban.
   ```powershell
   .\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
   ```

5. **Ellenőrizd az összesítést.**
   ```json
   // logs/holdout/holdout_collection_summary.json
   {
     "collection_successful": true,
     "agent_was_running": true,
     "training_data_mode_effective": "Holdout",
     "holdout_csv_exists": true,
     "rows_added": 450
   }
   ```

### Az összesítés diagnosztikai mezői

Az összesítő JSON-fájl mezői segítenek a hiba okának azonosításában.

- **collection_successful** értéke `true`, ha `rows_added > 0`, egyébként `false`.
- **error_message** sikertelen adatgyűjtés esetén hibaelhárítási tanácsokat tartalmaz.
- **agent_was_running** értéke `true`, ha az agent a szkript indításakor már futott.
- **training_data_mode_requested** ennél a szkriptnél mindig `Holdout`.
- **training_data_mode_effective** értéke `Holdout`, ha a szkript sikeresen frissítette az `appsettings.json` fájlt.
- **holdout_csv_exists** értéke `true`, ha a gyűjtés végén létezik a CSV-fájl.
- **holdout_csv_full_path** a tesztadatokat tartalmazó CSV-fájl teljes elérési útja.

### Mi a teendő, ha az adatgyűjtés továbbra is sikertelen?

1. **Ellenőrizd az agent elérhetőségét.**
   ```powershell
   Invoke-RestMethod -Uri "http://127.0.0.1:5000/health" -Method Get
   ```

   Ha a kérés sikertelen, az agent nem fut vagy nem érhető el.

2. **Ellenőrizd a fájlfigyelést.**
   - Nézd meg, hogy az agent beállításaiban engedélyezett-e a `FileActivityMonitor`.
   - Az agentnek aktívan figyelnie kell a `C:\RansomwareDefenseTest` mappát.

3. **Nézd át a naplókat.**
   - Keress hibákat a `logs\Agent_*.log` fájlokban.
   - Keress rá a `FileActivityTrainingLogger` kifejezésre, hogy kiderüljön, próbált-e az agent a CSV-fájlba írni.

4. **Ellenőrizd a CSV-fájlok elérési útját.**
   - Győződj meg arról, hogy a `logs\holdout\` mappa létezik és írható.
   - A szkript automatikusan létrehozza a mappát, de előfordulhat jogosultsági hiba.

5. **Ellenőrizd, hogy a `DryRun` mód mindkét helyen be van-e kapcsolva.**
   ```powershell
   # Az agent-csharp/RansomwareDefense.Agent/appsettings.json fájlban
   "DryRun": true,
   "Response": { "DryRun": true }
   ```

## Az `evaluate_file_activity_holdout.ps1` futása hibával leáll

Ha a kiértékelés a `Holdout CSV not found` üzenettel leáll, először gyűjts tesztadatokat, majd indítsd újra a kiértékelést.

```powershell
# Először gyűjtsd össze a független tesztadatokat
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true

# Ezután futtasd a kiértékelést
.\scripts\evaluate_file_activity_holdout.ps1
```

## Az agent lassan indul újra

Ha a `-StartAgent $true` használatakor lejár a 30 másodperces várakozási idő, indítsd el előre kézzel az agentet. Így megvárhatod, amíg üzemkész lesz.

```powershell
# 1. terminál – Indítsd el az agentet, és hagyd futni
dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj

# 2. terminál – Indítsd a gyűjtést a -StartAgent $false beállítással (ez az alapérték, így el is hagyhatod)
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
```

## Következő lépések

1. Futtasd a kiértékelő szkriptet.
   ```powershell
   .\scripts\evaluate_file_activity_holdout.ps1
   ```

2. Készítsd el az irányítópultot.
   ```powershell
   .\scripts\export_dashboard.ps1 -InputDirectory .\logs -MeasurementName "Holdout validation"
   ```

3. A `logs/file_activity_model_holdout_report.json` jelentésben ellenőrizd a következőket.
   - A modell pontossága a független tesztadatokon
   - Tévesztési mátrix
   - A téves pozitív és téves negatív eredmények száma
   - A tanítóadatok és a független tesztadatok közötti esetleges átfedés
