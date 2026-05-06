# Ransomware Defense Prototype – fejlesztési terv

## 1. Projekt célja

A projekt célja egy Windows környezetben futó védelmi prototípus elkészítése, amely képes felismerni a felhasználó által elindított, zsarolóvírusra jellemző viselkedést mutató folyamatokat, majd riasztást adni, illetve tesztmódban leállítani a gyanús folyamatot még azelőtt, hogy jelentős fájlrendszeri kárt okozna.

A rendszer védelmi és kutatási célú. Nem cél kártevő készítése, terjesztése vagy valódi zsarolóvírusok éles rendszeren történő futtatása. A fejlesztés során kizárólag nyilvános adatkészletek, szimulált viselkedések és izolált tesztkörnyezet használható.

## 2. Technológiai stack

### 2.1. Windows agent

- Nyelv: C#
- Platform: .NET 8 vagy újabb
- Célrendszer: Windows 10 / Windows 11
- Feladatok:
  - új folyamatok figyelése,
  - fájlrendszeri aktivitás gyűjtése,
  - események naplózása,
  - feature-vektor összeállítása,
  - modell lekérdezése,
  - riasztás vagy tesztmódban folyamatleállítás.

### 2.2. Gépi tanulási modul

- Nyelv: Python
- Könyvtárak:
  - pandas
  - numpy
  - scikit-learn
  - joblib
  - skl2onnx vagy onnxmltools
  - matplotlib opcionális kiértékeléshez

A Python modul feladata a datasetek betöltése, előfeldolgozása, a modell tanítása, kiértékelése, majd exportálása olyan formátumba, amelyet a C# alkalmazás használni tud.

### 2.3. Modell futtatása C# oldalon

Elsődleges megoldásként a Pythonban tanított modell ONNX formátumba exportálása javasolt, majd C# oldalon az ONNX Runtime használata. Ez azért előnyös, mert a végponton nem kell külön Python szervert futtatni. Fejlesztés közben alternatívaként használható lokális Python REST API is, például FastAPI-val, de a végleges szakdolgozati prototípushoz az ONNX-integráció tisztább és könnyebben bemutatható.

## 3. Adatforrások

### 3.1. Elsődleges adatforrások

- SILRAD dataset: https://github.com/JamilIsp/SILRAD-dataset/tree/SILRAD-1.0
- CSU Ransomware Data: https://github.com/CSCRC-SCREED/CSU-Ransomware-Data

### 3.2. További lehetséges adatforrások

- MLRan: https://github.com/faithfulco/mlran
- RADAR – Realistic Dataset for Advancing Ransomware Detection: https://zenodo.org/records/14564541
- RansomSet: https://github.com/gabrielolivs/RansomSet
- DikeDataset: https://github.com/iosifache/DikeDataset

Ezeket az adatforrásokat kizárólag kutatási és védelmi célokra szabad használni. Valódi kártevőminták futtatása csak teljesen izolált, hálózatról leválasztott virtuális környezetben történhet, konzulensi vagy intézményi engedéllyel.

## 4. Fenyegetési modell

A prototípus fő fenyegetési modellje az, hogy a felhasználó letölt és elindít egy fertőzött fájlt. A folyamat rövid időn belül ransomware-szerű műveleteket kezd végezni, például sok fájlt nyit meg, módosít, átnevez vagy töröl. A védelem célja, hogy a futás korai szakaszában felismerje ezt a mintázatot, riasztást adjon, majd tesztmódban leállítsa a gyanús folyamatot.

Az első verzió nem célja a hálózati féregszerű terjedés, kernel szintű rootkit, exploitlánc, memóriaforenzika vagy titkosított C2 kommunikáció mély elemzése. A fókusz a végponton futó folyamat viselkedésének korai megfigyelése.

## 5. Magas szintű architektúra

```text
+----------------------------+
| Windows felhasználói gép   |
+----------------------------+
              |
              v
+----------------------------+
| C#/.NET Agent              |
| - process figyelés         |
| - fájlrendszer figyelés    |
| - feature extraction       |
| - naplózás                 |
+----------------------------+
              |
              v
+----------------------------+
| ML Inference komponens     |
| - ONNX Runtime vagy REST   |
| - risk score: 0.0 - 1.0    |
+----------------------------+
              |
              v
+----------------------------+
| Döntési réteg              |
| - allow                    |
| - warn                     |
| - block test módban        |
+----------------------------+
              |
              v
+----------------------------+
| Napló / riport             |
| - JSON log                 |
| - CSV export               |
| - konzol vagy egyszerű UI  |
+----------------------------+
```

## 6. Javasolt repository struktúra

```text
ransomware-defense-prototype/
│
├── README.md
├── docs/
│   ├── architecture.md
│   ├── dataset_notes.md
│   ├── safety_guidelines.md
│   └── evaluation_plan.md
│
├── agent-csharp/
│   ├── RansomwareDefense.Agent/
│   │   ├── Program.cs
│   │   ├── appsettings.json
│   │   ├── Monitoring/
│   │   │   ├── ProcessMonitor.cs
│   │   │   ├── FileActivityMonitor.cs
│   │   │   └── EventLogMonitor.cs
│   │   ├── Features/
│   │   │   ├── FeatureVector.cs
│   │   │   ├── FeatureExtractor.cs
│   │   │   └── SlidingWindowAggregator.cs
│   │   ├── Inference/
│   │   │   ├── IModelScorer.cs
│   │   │   ├── OnnxModelScorer.cs
│   │   │   └── RestModelScorer.cs
│   │   ├── Response/
│   │   │   ├── ResponsePolicy.cs
│   │   │   ├── ProcessActionService.cs
│   │   │   └── AlertService.cs
│   │   └── Logging/
│   │       ├── JsonEventLogger.cs
│   │       └── CsvFeatureLogger.cs
│   │
│   └── RansomwareDefense.Agent.Tests/
│
├── ml-python/
│   ├── requirements.txt
│   ├── notebooks/
│   │   ├── 01_dataset_exploration.ipynb
│   │   ├── 02_feature_engineering.ipynb
│   │   └── 03_model_training.ipynb
│   ├── src/
│   │   ├── load_dataset.py
│   │   ├── preprocess.py
│   │   ├── features.py
│   │   ├── train_model.py
│   │   ├── evaluate_model.py
│   │   └── export_onnx.py
│   └── models/
│       ├── model.joblib
│       └── model.onnx
│
├── simulator/
│   ├── benign_file_activity/
│   └── ransomware_like_safe_simulation/
│
└── data/
    ├── raw/
    ├── processed/
    └── README.md
```

## 7. C# agent részletes terve

### 7.1. ProcessMonitor

A `ProcessMonitor` feladata az újonnan induló folyamatok észlelése. Naplózza a process ID-t, a process nevét, az indítás idejét, valamint opcionálisan a parent process adatait. A prototípus első verziójában elegendő a folyamatindítások figyelése és naplózása. Később WMI, Windows Event Log vagy Sysmon események bevonása is lehetséges.

### 7.2. FileActivityMonitor

A `FileActivityMonitor` egy konfigurációban megadott tesztkönyvtár fájlműveleteit figyeli. Első prototípushoz a .NET `FileSystemWatcher` használható. Figyelt események: fájl létrehozás, módosítás, törlés, átnevezés. Fontos megjegyzés, hogy a `FileSystemWatcher` önmagában nem mindig tudja megmondani, melyik folyamat módosított egy fájlt, ezért a fejlettebb verzióban Sysmon-alapú eseménygyűjtés javasolt.

### 7.3. SlidingWindowAggregator

A ransomware-szerű viselkedés időben gyorsan alakulhat ki, ezért az eseményeket rövid időablakokban kell összesíteni. Javasolt időablakok: 1, 3, 5 és 10 másodperc. Minden időablakból feature-vektor készül, amelyet a modell kiértékel.

### 7.4. FeatureExtractor

Első verziós feature-ök:

- process életkora másodpercben,
- fájlmódosítások száma,
- fájllétrehozások száma,
- fájltörlések száma,
- átnevezések száma,
- érintett fájlkiterjesztések száma,
- dokumentumtípusú fájlok aránya,
- képfájlok aránya,
- adatbázis vagy archív fájlok aránya,
- érintett könyvtárak száma,
- írási műveletek gyakorisága,
- fájlműveletek gyorsulása,
- CPU-használat,
- memóriahasználat,
- IO olvasás/írás mennyisége,
- opcionálisan fájlentrópia-változás tesztmappán belül.

### 7.5. Inference komponens

Bemeneti példa:

```json
{
  "process_id": 1234,
  "process_name": "example.exe",
  "window_seconds": 5,
  "features": {
    "file_writes": 120,
    "file_renames": 60,
    "unique_extensions": 15,
    "documents_touched": 80,
    "io_write_bytes": 10485760,
    "cpu_percent": 35.2
  }
}
```

Kimeneti példa:

```json
{
  "risk_score": 0.92,
  "decision": "block",
  "reason": "High write rate and mass file modification pattern"
}
```

### 7.6. ResponsePolicy

Döntési szintek:

- `risk_score < 0.50`: engedélyezés, csak naplózás
- `0.50 <= risk_score < 0.75`: fokozott megfigyelés
- `0.75 <= risk_score < 0.90`: riasztás
- `risk_score >= 0.90`: tesztmódban folyamat leállítása

A küszöbértékek legyenek konfigurálhatók az `appsettings.json` fájlban.

### 7.7. ProcessActionService

A `ProcessActionService` feladata a riasztás kezelése és tesztmódban a folyamat leállítása. Az első verzióban kötelező legyen a `DryRun` mód. `DryRun = true` esetén a rendszer nem állít le folyamatot, csak naplózza, hogy milyen döntést hozott volna.

## 8. Python ML pipeline részletes terve

### 8.1. Dataset betöltése

A cél az, hogy a különböző adatforrásokból egységes táblázatos formátum készüljön.

Javasolt közös séma:

```text
sample_id
process_name
timestamp
event_type
file_path_category
file_extension
operation_count
io_read_bytes
io_write_bytes
cpu_percent
memory_mb
label
family_optional
```

A `label` értékei:

- `0`: benign
- `1`: ransomware

### 8.2. Előfeldolgozás

Lépések:

- hiányzó értékek kezelése,
- kategóriák egységesítése,
- időbélyegek rendezése,
- események időablakokba aggregálása,
- numerikus mezők normalizálása,
- train/validation/test felosztás.

Fontos, hogy a train és test halmazok között ne legyen adatátfolyás. Ha lehetséges, ransomware család alapján is legyen különválasztás, hogy mérhető legyen az általánosítás.

### 8.3. Feature engineering

Javasolt aggregált feature-ök:

- file_write_count_1s
- file_write_count_5s
- file_rename_count_5s
- file_delete_count_5s
- unique_file_extensions_5s
- unique_directories_5s
- document_file_ratio
- archive_file_ratio
- image_file_ratio
- io_write_bytes_5s
- io_read_bytes_5s
- cpu_avg_5s
- memory_avg_5s
- event_rate_5s
- suspicious_action_count
- entropy_delta_avg_optional

### 8.4. Modellválasztás

Első baseline:

- Logistic Regression
- Random Forest

Javasolt fő modell:

- Random Forest vagy XGBoost/LightGBM

Indoklás: ezek jól működnek táblázatos feature-ökön, gyorsak, könnyen magyarázhatók, és szakdolgozatban egyszerűen értékelhetők.

Későbbi fejlesztési lehetőség:

- LSTM,
- 1D CNN,
- online learning,
- anomaly detection,
- Isolation Forest,
- Autoencoder.

### 8.5. Kiértékelési metrikák

Kötelező metrikák:

- accuracy,
- precision,
- recall,
- F1-score,
- false positive rate,
- false negative rate,
- ROC-AUC,
- confusion matrix.

A szakdolgozat szempontjából kiemelten fontos:

- detection latency,
- hány másodperc alatt észlel a modell,
- hány fájl módosulhat a riasztás előtt,
- mennyi téves riasztást ad normál programoknál.

### 8.6. Modell exportálása

Javasolt:

- `model.joblib` fejlesztéshez,
- `model.onnx` C# integrációhoz.

## 9. Biztonságos tesztelési terv

### 9.1. Első tesztszint: offline dataset

A modell először kizárólag statikus dataseteken legyen tesztelve. Nem szükséges valódi ransomware-t futtatni a fejlesztés kezdeti szakaszában.

Tilos:

- valódi ransomware futtatása fizikai rendszeren,
- internetkapcsolattal rendelkező gépen való teszt,
- személyes vagy fontos adatok használata tesztfájlokként.

### 9.2. Második tesztszint: biztonságos szimulátor

Használható:

- ransomware-szimulátor,
- saját ártalmatlan tesztprogram,
- kontrollált tesztmappa mintafájlokkal.

A szimulátor célja nem valódi titkosítás, hanem a fájlműveleti minta előállítása.

### 9.3. Harmadik tesztszint: izolált VM

Valódi ransomware-minta csak akkor kerülhet szóba, ha:

- a konzulens engedélyezi,
- teljesen izolált virtuális gépben történik,
- nincs internet,
- nincs megosztott mappa,
- nincs host-guest clipboard,
- snapshotból bármikor visszaállítható,
- kizárólag tesztadatok vannak a rendszerben.

A projekt első fejlesztési szakaszában valódi ransomware futtatása nem szükséges.

## 10. Fejlesztési mérföldkövek

### Mérföldkő 1: dokumentáció és adatterv

- datasetek kiválasztása,
- feature-lista véglegesítése,
- biztonsági szabályok dokumentálása.

Kimenet:

- `docs/architecture.md`
- `docs/dataset_notes.md`
- `docs/safety_guidelines.md`

### Mérföldkő 2: Python baseline modell

- dataset betöltése,
- preprocessing,
- feature engineering,
- Random Forest modell tanítása,
- metrikák kiírása.

Kimenet:

- `model.joblib`
- `evaluation_report.md`

### Mérföldkő 3: C# naplózó agent

- új folyamatok figyelése,
- fájlrendszeri események naplózása,
- JSON/CSV log generálása,
- `DryRun` mód.

Kimenet:

- futtatható C# prototípus,
- naplózott események.

### Mérföldkő 4: C# + ML integráció

- ONNX Runtime integráció,
- feature-vektor átadása modellnek,
- risk score számítása,
- döntési logika.

Kimenet:

- agent, amely kockázati pontszámot számol.

### Mérföldkő 5: védelmi reakció tesztmódban

- riasztás,
- folyamat leállítása csak tesztmódban,
- esemény riportálása.

Kimenet:

- működő demo kontrollált tesztkörnyezetben.

## 11. Konfigurációs példa

`appsettings.json`:

```json
{
  "Agent": {
    "DryRun": true,
    "MonitoringWindowSeconds": 5,
    "RiskThresholdWarn": 0.75,
    "RiskThresholdBlock": 0.90,
    "WatchDirectories": [
      "C:\\Users\\Public\\Documents\\RansomwareTest"
    ]
  },
  "Model": {
    "Mode": "ONNX",
    "ModelPath": "models\\model.onnx",
    "UseRestApi": false,
    "RestEndpoint": "http://127.0.0.1:8000/predict"
  },
  "Logging": {
    "JsonLogPath": "logs\\events.jsonl",
    "CsvFeaturePath": "logs\\features.csv"
  }
}
```

## 12. Elsőként elkészítendő feladatok Copilot számára

### Task 1

Hozd létre a C# solutiont az alábbi projektekkel:

- `RansomwareDefense.Agent`
- `RansomwareDefense.Agent.Tests`

Készíts alap `Program.cs` fájlt, amely betölti az `appsettings.json` konfigurációt, majd elindítja a monitorozó szolgáltatásokat DryRun módban.

### Task 2

Készíts `ProcessMonitor` osztályt, amely észleli az újonnan induló folyamatokat, és naplózza:

- process ID,
- process név,
- indítási idő,
- parent process opcionálisan.

### Task 3

Készíts `FileActivityMonitor` osztályt, amely `FileSystemWatcher` használatával figyel egy konfigurációban megadott tesztkönyvtárat, és naplózza:

- létrehozás,
- módosítás,
- törlés,
- átnevezés.

### Task 4

Készíts `FeatureVector` modellt és `SlidingWindowAggregator` osztályt, amely az eseményeket 5 másodperces ablakokba gyűjti, majd feature-vektort készít.

### Task 5

Készíts `IModelScorer` interfészt és egy ideiglenes `MockModelScorer` implementációt, amely szabályalapon ad vissza risk score-t. A valódi ONNX integráció későbbi feladat.

### Task 6

Készíts `ResponsePolicy` osztályt, amely a risk score alapján dönt:

- allow,
- warn,
- block.

DryRun módban csak naplózza a block döntést, de ne állítsa le a folyamatot.

### Task 7

Készíts Python projektet `ml-python` mappában:

- `load_dataset.py`
- `preprocess.py`
- `features.py`
- `train_model.py`
- `evaluate_model.py`
- `export_onnx.py`

Az első verzió használjon dummy CSV bemenetet és Random Forest modellt.

## 13. Fontos biztonsági megkötések

- Ne tartalmazzon a repository ransomware-kódot.
- Ne töltsön le automatikusan kártevőmintákat.
- Ne legyen olyan kód, amely valódi fájlokat titkosít.
- A szimulátor kizárólag tesztmappában dolgozhat.
- A folyamatleállítás első verzióban DryRun módban legyen.
- Valódi malware-teszt nem része az első fejlesztési mérföldköveknek.
- A projekt minden része védelmi, oktatási és kutatási célú.

## 14. Szakdolgozati demonstrációs forgatókönyv

A demo során:

1. Elindul a C# agent DryRun módban.
2. A felhasználó elindít egy ártalmatlan tesztprogramot.
3. A tesztprogram sok fájlműveletet végez egy külön tesztmappában.
4. Az agent összegyűjti az eseményeket.
5. A feature-vektor alapján a modell magas kockázati pontszámot ad.
6. Az agent riasztást naplóz.
7. Tesztmódban bemutatható a folyamatleállítás is.
8. A rendszer riportot készít a detektálási időről és az érintett fájlok számáról.

## 15. Elvárt eredmény

A prototípusnak a fejlesztés végére képesnek kell lennie arra, hogy:

- Windows környezetben fusson,
- figyelje az új folyamatokat,
- figyelje a fájlműveleteket egy kijelölt tesztkönyvtárban,
- rövid időablakok alapján feature-vektort készítsen,
- gépi tanulási modell segítségével risk score-t számítson,
- gyanús viselkedés esetén riasztást adjon,
- tesztmódban leállítsa a gyanús folyamatot,
- minden eseményt naplózzon későbbi szakdolgozati kiértékeléshez.
