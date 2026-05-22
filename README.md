# ransomware_defender

Defensive ransomware-behavior research prototype for Windows. The project detects ransomware-like file activity from Sysmon events, scores SILRAD feature vectors through a local Python REST API, aggregates event-level ML evidence by process/window, and can trigger controlled lab response actions only in explicitly selected test profiles.

The system is not a production ransomware protection product, and it has not been validated against real ransomware. Current validation is limited to SafeSimulator and SafeWorker workloads in controlled lab measurements.

## Projekt célja

A projekt célja zsarolóvírus-szerű fájlműveleti viselkedés felismerése és kontrollált lab környezetben történő automatikus leállítása gépi tanulási jel, Sysmon események és process/window aggregáció alapján.

## Architektúra

- **C# Agent**: `agent-csharp/RansomwareDefense.Agent` figyeli a konfigurált fájlrendszer és Sysmon eseményeket, SILRAD feature-öket képez, meghívja a modellt, alertet és reportokat ír, majd lab módban response candidate-et kezel.
- **Python SILRAD inference API**: `ml-python/src/inference_api.py` FastAPI alkalmazás, amely a helyi SILRAD RandomForest artifactokat tölti be, `/health`, `/model-info` és `/predict` endpointokat ad, és a hiányzó feature-öket nullával tölti.
- **Sysmon**: a Windows `Microsoft-Windows-Sysmon/Operational` logból jönnek a runtime események. A repo két konfigurációt tartalmaz: fókuszált teszt configot és izolált lab full-machine configot.
- **SafeSimulator / SafeWorker**: `simulator/RansomwareDefense.SafeSimulator` és `simulator/RansomwareDefense.SafeWorker` kontrollált, visszaállítható tesztterheléseket futtatnak `C:\RansomwareDefenseTest` alatt.
- **Measurement scripts**: `scripts/run_measurement.ps1` indítja a reprodukálható mérési kampányokat, archiválja a reportokat, és opcionálisan indítja a Python API-t és az Agentet.
- **Dashboard / thesis export**: `scripts/export_dashboard.ps1` statikus HTML dashboardot, `scripts/export_thesis_package.ps1` beadáshoz használható Markdown összefoglalót készít.

## Jelenlegi funkciók

- Sysmon alapú eseményfigyelés a C# Agentben.
- SILRAD RandomForest modell használata REST API-n keresztül.
- Stabil Python inference API indítás `scripts/start_python_api.ps1` segítségével, PID fájllal és launcher/server/child PID kezeléssel.
- SILRAD event-level ML döntések `/predict` alapján.
- SILRAD process/window aggregation folyamat és időablak szerint.
- Aggregate enforcement ControlledEncryptionDemo és izolált lab profilokban, explicit safety gate-ek mellett.
- `ControlledEncryptionDemo` profil SafeWorker-only kontrollált titkosítási prevention méréshez.
- `IsolatedLabObserveOnly` profil full-machine lab megfigyeléshez enforcement nélkül.
- `IsolatedLabEnforced` profil full-machine, izolált lab aggregate response validációhoz.
- Full-machine lab monitoring scope a két isolated lab profilban.
- Advanced ransomware-like simulator, amely AES teszt-titkosítást, átnevezést, fájltörlést, teszt recovery note-ot és restore metadata-t használ kontrollált könyvtárban.
- Controlled real encryption simulator és restore parancs kontrollált tesztfájlokra.
- Restore metadata és visszaállítás `controlled-real-encryption-restore` és advanced simulator restore folyamatokkal.
- Dashboard export `dashboard.html` formában.
- Thesis summary export `thesis_measurement_summary.md` formában.
- Measurement runner archivált mérési kampányokhoz.
- Sysmon readiness check és Sysmon config validáló scriptek.
- Latency és enforcement jellegű riportmezők a prevention, process-window és isolated lab reportokban.
- Response action audit `response_actions.jsonl`, `response_report.json` és `SILRAD_IMMEDIATE_ENFORCEMENT_ACTION` eventekkel.
- Never-kill denylist és Windows system process/path védelmek.
- Python API parent/child PID kezelés `start_python_api.ps1` és `stop_python_api.ps1` scriptekben.

## Detection pipeline

```text
Sysmon event
  -> C# Agent parser and SysmonFeatureMapper
  -> Python /predict SILRAD REST inference
  -> SILRAD event-level decision
  -> process/window aggregation
  -> response candidate
  -> controlled/lab enforcement safety checks
  -> reports and dashboard export
```

Fontos: a SILRAD event-level modell önmagában nem indít blockolást. A controlled/lab response action a process/window aggregation döntési rétegéből indulhat, és csak az adott profil safety gate-jein keresztül.

## Profilok

| Profil | Mire való | Dry-run / enforcement | Scope | Mikor szabad használni |
|---|---|---|---|---|
| `DemoSafe` | Biztonságos demonstráció, Sysmon és file activity riportolás, SILRAD reporting-only út | `DryRun=true`, nincs process termination | `C:\RansomwareDefenseTest` protected path | Alapértelmezett fejlesztési és beadási demo profil kontrollált tesztkönyvtárhoz |
| `ControlledEncryptionDemo` | Kontrollált SafeWorker titkosítási workload prevention mérése | `DryRun=false`, de csak SafeWorker controlled test termination engedélyezett | `C:\RansomwareDefenseTest` protected path, safety markerrel | Csak SafeSimulator/SafeWorker controlled encryption vagy advanced workload futtatásakor |
| `IsolatedLabObserveOnly` | Full-machine Sysmon lab baseline enforcement nélkül | `DryRun=true`, response engine kikapcsolva | Full-machine lab Sysmon monitoring | Csak izolált lab gépen, megfigyelési célra |
| `IsolatedLabEnforced` | Full-machine isolated lab aggregate response validáció | `DryRun=false`, aggregate enforcement enabled, never-kill denylist aktív | Full-machine lab Sysmon monitoring | Csak izolált, hálózatról leválasztott lab gépen, nem production használatra |

Az `IsolatedLabEnforced` profil nem production profil. Csak izolált, hálózatról leválasztott lab gépre való, disposable tesztkörnyezettel és előre mentett állapottal.

## Biztonsági korlátok

- Production vagy általános endpoint enforcement nincs engedélyezve.
- `Response:AllowProcessTermination=false`; a rendszer nem használ általános process termination módot.
- Controlled termination csak explicit lab profilban, safety checkek után történhet.
- `NeverKillProcessNames` denylist védi a kritikus Windows, shell és security folyamatokat.
- Windows system directory alatti process image leállítása tiltott.
- A simulator csak `C:\RansomwareDefenseTest` alatt dolgozhat, safety marker ellenőrzéssel.
- Malware futtatását a projekt nem tartalmazza.
- A SafeSimulator és SafeWorker nem tartalmaz persistence, privilege escalation, lateral movement vagy evasion funkciókat.
- A controlled encryption workload valódi AES titkosítást használ, de csak saját tesztfájlokra és lokális restore metadata mellett.

## Fő parancsok

Python API indítása:

```powershell
.\scripts\start_python_api.ps1 -WaitForReady -NoAccessLog
```

Python API leállítása:

```powershell
.\scripts\stop_python_api.ps1
```

Model info:

```powershell
Invoke-RestMethod http://127.0.0.1:8000/model-info
```

Sysmon readiness:

```powershell
.\scripts\check_sysmon_silrad_readiness.ps1 -LastMinutes 30 -OpenReport
```

Sysmon focused simulator config validálás:

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1 -ValidateOnly
```

Sysmon isolated lab full-machine config validálás:

```powershell
.\scripts\apply_sysmon_isolated_lab_full_machine_config.ps1 -ValidateOnly
```

Controlled measurement példa:

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled encryption validation" `
  -MeasurementType "Controlled encryption validation" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -ControlledEncryptionWorkerDelayMs 20 `
  -RunSysmonReadinessCheck $true `
  -StartPythonApi $true `
  -StartAgent $true `
  -AgentReadyTimeoutSeconds 60 `
  -OpenDashboard $true
```

Advanced simulator példa:

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Advanced ransomware-like validation" `
  -MeasurementType "Advanced ransomware-like validation" `
  -Profile ControlledEncryptionDemo `
  -RunAdvancedRansomwareLikeSimulation $true `
  -AdvancedSimulationWorkerDelayMs 20 `
  -AdvancedSimulationFileCount 100 `
  -RunSysmonReadinessCheck $true `
  -StartPythonApi $true `
  -StartAgent $true `
  -AgentReadyTimeoutSeconds 60 `
  -OpenDashboard $true
```

Isolated lab példa:

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "IsolatedLabEnforced validation" `
  -MeasurementType "Isolated lab validation" `
  -Profile IsolatedLabEnforced `
  -RunAdvancedRansomwareLikeSimulation $true `
  -AdvancedSimulationWorkerDelayMs 80 `
  -AdvancedSimulationFileCount 100 `
  -RunSysmonReadinessCheck $true `
  -StartPythonApi $true `
  -StartAgent $true `
  -AgentReadyTimeoutSeconds 60 `
  -OpenDashboard $true
```

Controlled encryption kézi restore:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator\RansomwareDefense.SafeSimulator.csproj -- controlled-real-encryption-restore
```

## Reportok

Archivált mérésnél a fő outputok a `logs/runs/<measurement_id>/` könyvtárban vannak:

- `dashboard.html`
- `thesis_measurement_summary.md`
- `run_metadata.json`
- `silrad_ml_decision_report.json`
- `silrad_process_window_report.json`
- `sysmon_event_coverage_report.json`
- `advanced_ransomware_like_report.json`
- `controlled_encryption_prevention_report.json`
- `isolated_lab_enforcement_report.json`
- `response_actions.jsonl`
- `response_report.json`
- `alerts.jsonl`
- `alert_report.json`
- `detection_report.json`
- `health_status.json`
- `sysmon_silrad_readiness_report.json`
- `sysmon_silrad_readiness_summary.md`

Opcionális vagy környezettől függő outputok:

- `latency_benchmark_report.json`: not available in current logs.
- `logs/python_api_runtime.log`: Python API runtime startup/crash log. A jelenlegi archívumokban külön run file-ként nem látható, a gyökér `logs` alatt érhető el.

## Jelenlegi mérési állapot

Az alábbi összefoglaló a jelenlegi `logs/runs` archívumok alapján készült. Nem általános garancia, hanem a legutóbbi elérhető validációs állapot.

- **SILRAD API stabilitás**: a legutóbbi Python API stability és isolated lab validációkban a REST út elérhető volt, a SILRAD modell betöltött állapotban futott, `silrad_using_mock_model=false`, és a feature count 36 volt. Példák: `20260521_235750_controlledencryptiondemo_python_api_singleton_stability_validation_repeat`, `20260522_020513_isolatedlabenforced_immediate_aggregate_enforcement_validation_20ms`.
- **Sysmon readiness**: a legutóbbi readiness reportok `ready` állapotot mutatnak, Sysmon log elérhető, file-related, registry-related, process access, image load és DNS eventek megfigyelhetők voltak. A mintavételi ablakokban jellemzően hiányzott a `13`, `17`, `25` event code, és az Event ID 25 hiánya várható, mert a safe simulator nem generál process tampering eseményt.
- **Controlled aggregate enforcement**: ControlledEncryptionDemo alatt a process/window aggregation indított controlled SafeWorker termination actiont. A `20260520_214255_controlledencryptiondemo_silrad_aggregate_enforcement_controlled_clean_validation_20ms` run szerint a prevention sikeres volt, a SafeWorker leállt, a restore sikeres volt, de a legfrissebb clean run nem teljesítette a szigorú targetet: 33 fájl titkosult a termination előtt, a cél 15 volt.
- **Advanced ransomware-like simulator**: a ControlledEncryptionDemo advanced workload mérésben a process/window aggregation controlled lab enforcementet tudott indítani. A `20260521_170604_controlledencryptiondemo_advanced_ransomware_like_isolated_aggregation_validation_20ms` run passed állapotú volt, `SILRAD_PROCESS_WINDOW_AGGREGATION` final decision source-szal, SafeWorker terminationnel és sikeres restore-ral.
- **IsolatedLabEnforced full-machine lab**: a legutóbbi immediate aggregate enforcement runokban az aggregate block megfigyelhető volt, és az immediate in-memory enforcement path actiont indított, de a worker addigra már kilépett (`worker_already_exited`). A `files_encrypted_before_first_aggregate_block` érték a legutóbbi 20 ms és 80 ms runokban 100 volt. Ez azt jelenti, hogy a response action latency a block után alacsony volt, de a late detection / aggregate block időzítés még nyitott tuning probléma.
- **Latency benchmark report**: `latency_benchmark_report.json` not available in current logs.

## Repo áttekintés

```text
agent-csharp/
  RansomwareDefense.Agent/        C# Agent runtime
  RansomwareDefense.Agent.Tests/  unit and targeted test projects
simulator/
  RansomwareDefense.SafeSimulator/ safe workload orchestrator
  RansomwareDefense.SafeWorker/    controlled worker process
ml-python/                         SILRAD Python training and inference code
scripts/                           measurement, export, Sysmon, API helper scripts
config/sysmon/                     focused and isolated lab Sysmon configs
docs/                              workflow and project state documents
logs/runs/                         archived measurement outputs, ignored by git
```

## Beadási megjegyzések
- Mérési logokat nem commitoltak, a `logs/` könyvtár `.gitignore` alatt van.
