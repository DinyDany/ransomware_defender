# Zsarolóvírusok elleni védelmi prototípus – fejlesztési terv

## 1. Projekt célja

A projekt célja egy Windows környezetben futó védelmi prototípus elkészítése, amely képes felismerni a felhasználó által elindított, zsarolóvírusra jellemző viselkedést mutató folyamatokat, majd riasztást adni, illetve tesztmódban leállítani a gyanús folyamatot még azelőtt, hogy jelentős fájlrendszeri kárt okozna.

A rendszer védelmi és kutatási célú. Nem cél kártevő készítése, terjesztése vagy valódi zsarolóvírusok éles rendszeren történő futtatása. A fejlesztés során kizárólag nyilvános adatkészletek, szimulált viselkedések és izolált tesztkörnyezet használható.

## 2. Alkalmazott technológiák

### 2.1. Windows alatt futó agent

- A fejlesztés nyelve C#.
- Platformként legalább .NET 8 szükséges.
- A célrendszer Windows 10 vagy Windows 11.
- Az agent feladatai
  - folyamatindítások figyelése,
  - fájlrendszeri aktivitás gyűjtése,
  - események naplózása,
  - jellemzővektor összeállítása,
  - modell lekérdezése,
  - riasztás vagy tesztmódban folyamatleállítás.

### 2.2. Gépi tanulási modul

- A fejlesztés nyelve Python.
- A szükséges és választható könyvtárak
  - pandas
  - numpy
  - scikit-learn
  - joblib
  - skl2onnx vagy onnxmltools
  - matplotlib opcionális kiértékeléshez

A Python-modul betölti és előfeldolgozza az adatkészleteket, betanítja és kiértékeli a modellt, majd a C#-alkalmazás által használható formátumba exportálja.

### 2.3. Modell futtatása C# oldalon

Elsődleges megoldásként a Pythonban tanított modell ONNX formátumba exportálása javasolt, majd C# oldalon az ONNX Runtime használata. Ez azért előnyös, mert a végponton nem kell külön Python szervert futtatni. Fejlesztés közben alternatívaként használható lokális Python REST API is, például FastAPI-val, de a végleges szakdolgozati prototípushoz az ONNX-integráció tisztább és könnyebben bemutatható.

## 3. Adatforrások

### 3.1. Elsődleges adatforrások

- [SILRAD-adatkészlet](https://github.com/JamilIsp/SILRAD-dataset/tree/SILRAD-1.0)
- [CSU Ransomware Data](https://github.com/CSCRC-SCREED/CSU-Ransomware-Data)

### 3.2. További lehetséges adatforrások

- [MLRan](https://github.com/faithfulco/mlran)
- [RADAR – valósághű adatkészlet a zsarolóvírusok észlelésének fejlesztéséhez](https://zenodo.org/records/14564541)
- [RansomSet](https://github.com/gabrielolivs/RansomSet)
- [DikeDataset](https://github.com/iosifache/DikeDataset)

Ezeket az adatforrásokat kizárólag kutatási és védelmi célokra szabad használni. Valódi kártevőminták futtatása csak teljesen izolált, hálózatról leválasztott virtuális környezetben történhet, konzulensi vagy intézményi engedéllyel.

## 4. Fenyegetési modell

A tervezett védelem abból a helyzetből indul ki, hogy a felhasználó letölt és elindít egy fertőzött fájlt. A folyamat rövid időn belül zsarolóvírusra jellemző műveleteket kezd végezni, például sok fájlt nyit meg, módosít, átnevez vagy töröl. A védelem célja, hogy a futás korai szakaszában felismerje ezt a mintázatot, riasztást adjon, majd tesztmódban leállítsa a gyanús folyamatot.

Az első verzió a végponton futó folyamat viselkedésének korai megfigyelésére összpontosít. Kívül esik a hatókörén a hálózati férgekre jellemző terjedés, a rendszermag szintjén rejtőző kártevők (rootkitek), a sérülékenységek láncolt kihasználása, a memória igazságügyi vizsgálata és a titkosított vezérlőkommunikáció (C2) mélyreható elemzése.

## 5. Magas szintű architektúra

```text
+----------------------------+
| Windows felhasználói gép   |
+----------------------------+
              |
              v
+----------------------------+
| C#/.NET-agent              |
| - folyamatfigyelés         |
| - fájlrendszer-figyelés    |
| - jellemzők képzése        |
| - naplózás                 |
+----------------------------+
              |
              v
+----------------------------+
| Modell kiértékelése        |
| - ONNX Runtime vagy REST   |
| - kockázati pontszám 0–1   |
+----------------------------+
              |
              v
+----------------------------+
| Döntési réteg              |
| - engedélyezés             |
| - figyelmeztetés           |
| - blokkolás tesztmódban    |
+----------------------------+
              |
              v
+----------------------------+
| Napló és jelentés          |
| - JSON-napló               |
| - CSV-export               |
| - konzol vagy felület      |
+----------------------------+
```

## 6. A projekt javasolt könyvtárszerkezete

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

## 7. A C#-agent részletes terve

### 7.1. ProcessMonitor

A `ProcessMonitor` észleli az induló folyamatokat. Naplózza a folyamat azonosítóját (PID), nevét és indulási idejét, igény szerint a szülőfolyamat adatait is. Az első verzióban elegendő a folyamatindítások figyelése és naplózása. Később a WMI, a Windows eseménynaplója vagy a Sysmon eseményei is bevonhatók.

### 7.2. FileActivityMonitor

A `FileActivityMonitor` a beállításokban megadott tesztkönyvtár fájlműveleteit figyeli. Az első prototípushoz a .NET `FileSystemWatcher` osztálya használható. A figyelt események közé a fájlok létrehozása, módosítása, törlése és átnevezése tartozik. A `FileSystemWatcher` önmagában nem mindig tudja azonosítani a fájlt módosító folyamatot, ezért a fejlettebb verzióban Sysmon-alapú eseménygyűjtés javasolt.

### 7.3. SlidingWindowAggregator

A zsarolóvírusokra jellemző viselkedés gyorsan kialakulhat, ezért az eseményeket rövid időablakokban kell összesíteni. Javasolt az 1, 3, 5 és 10 másodperces időablakok vizsgálata. Minden időablakból jellemzővektor készül, amelyet a modell kiértékel.

### 7.4. FeatureExtractor

Az első verzióban tervezett jellemzők

- a folyamat indulása óta eltelt idő másodpercben,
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
- az olvasott és írt adatok mennyisége,
- opcionálisan fájlentrópia-változás tesztmappán belül.

### 7.5. A modell előrejelzéseit előállító modul

Példa a modell bemenetére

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

A példában a modell a gyakori írások és a tömeges fájlmódosítások miatt javasol blokkolást. Az indoklást a `reason` mező tartalmazza.

```json
{
  "risk_score": 0.92,
  "decision": "block",
  "reason": "High write rate and mass file modification pattern"
}
```

### 7.6. ResponsePolicy

A kockázati pontszámhoz tartozó döntési szintek

- `risk_score < 0.50` – Engedélyezés és naplózás
- `0.50 <= risk_score < 0.75` – Fokozott megfigyelés
- `0.75 <= risk_score < 0.90` – Riasztás
- `risk_score >= 0.90` – A folyamat leállítása tesztmódban

A küszöbértékek legyenek konfigurálhatók az `appsettings.json` fájlban.

### 7.7. ProcessActionService

A `ProcessActionService` feladata a riasztás kezelése és tesztmódban a folyamat leállítása. Az első verzióban kötelező legyen a `DryRun` mód. `DryRun = true` esetén a rendszer nem állít le folyamatot, csak naplózza, hogy milyen döntést hozott volna.

## 8. A Pythonban megvalósított gépi tanulási folyamat részletes terve

### 8.1. Az adatkészlet betöltése

A cél az, hogy a különböző adatforrásokból egységes táblázatos formátum készüljön.

A javasolt közös adatszerkezet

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

A `label` mező lehetséges értékei

- `0` – Ártalmatlan tevékenység
- `1` – Zsarolóvírus tevékenysége

### 8.2. Előfeldolgozás

Az előfeldolgozás lépései

- hiányzó értékek kezelése,
- kategóriák egységesítése,
- időbélyegek rendezése,
- események összesítése időablakonként,
- numerikus mezők normalizálása,
- felosztás tanító-, ellenőrző- és teszthalmazra.

Kerülni kell az adatszivárgást a tanító- és a teszthalmaz között. Ha lehetséges, zsarolóvírus-családonként is különítsük el a mintákat, hogy mérhessük, mennyire általánosít a modell.

### 8.3. Jellemzők képzése

A javasolt összesített jellemzők és mezőneveik

- `file_write_count_1s` – Fájlírások száma 1 másodperc alatt
- `file_write_count_5s` – Fájlírások száma 5 másodperc alatt
- `file_rename_count_5s` – Átnevezések száma 5 másodperc alatt
- `file_delete_count_5s` – Fájltörlések száma 5 másodperc alatt
- `unique_file_extensions_5s` – Különböző fájlkiterjesztések száma 5 másodperc alatt
- `unique_directories_5s` – Érintett mappák száma 5 másodperc alatt
- `document_file_ratio` – Dokumentumok aránya
- `archive_file_ratio` – Archív fájlok aránya
- `image_file_ratio` – Képfájlok aránya
- `io_write_bytes_5s` – 5 másodperc alatt írt bájtok száma
- `io_read_bytes_5s` – 5 másodperc alatt olvasott bájtok száma
- `cpu_avg_5s` – Átlagos processzorhasználat 5 másodperc alatt
- `memory_avg_5s` – Átlagos memóriahasználat 5 másodperc alatt
- `event_rate_5s` – Események gyakorisága 5 másodperces időablakban
- `suspicious_action_count` – Gyanús műveletek száma
- `entropy_delta_avg_optional` – Átlagos entrópiaváltozás (választható)

### 8.4. Modellválasztás

A kezdeti összehasonlításhoz javasolt modellek

- Logisztikus regresszió
- Véletlen erdő (Random Forest)

A fő modellre vonatkozó javaslat

- Véletlen erdő (Random Forest), XGBoost vagy LightGBM

Ezek a modellek jól kezelik a táblázatos adatokat, gyorsak, könnyen magyarázhatók, és a szakdolgozatban egyszerűen kiértékelhetők.

További fejlesztési lehetőségek

- LSTM,
- 1D CNN,
- folyamatos tanulás a beérkező adatokból,
- rendellenességek észlelése,
- izolációs erdő (Isolation Forest),
- automatikus kódoló (autoencoder).

### 8.5. A kiértékelés mérőszámai

A kötelező mérőszámok és kimutatások

- helyes besorolások aránya (`accuracy`),
- a pozitívnak jelzett esetek között a valóban pozitívak aránya (`precision`),
- a ténylegesen pozitív esetek közül a felismert esetek aránya (`recall`),
- F1-pontszám (`F1-score`),
- téves pozitív arány (FPR),
- téves negatív arány (FNR),
- a ROC-görbe alatti terület (ROC-AUC),
- tévesztési mátrix.

A szakdolgozatban különösen fontos mérni a következőket.

- Mennyi az észlelési késleltetés a teljes rendszerben?
- Hány másodperc alatt észlel a modell?
- Hány fájl módosulhat a riasztás előtt?
- Hány téves riasztást ad a rendszer normál programok használatakor?

### 8.6. Modell exportálása

Javasolt fájlformátumok

- `model.joblib` fejlesztéshez,
- `model.onnx` C# integrációhoz.

## 9. Biztonságos tesztelési terv

### 9.1. Első tesztszint – előre rögzített adatkészlet

Először kizárólag statikus adatkészleteken teszteljük a modellt. A fejlesztés kezdeti szakaszában nincs szükség valódi zsarolóvírus futtatására.

A tesztelés során tilos

- valódi zsarolóvírust futtatni fizikai gépen,
- internetkapcsolattal rendelkező gépen tesztelni,
- személyes vagy fontos adatokat tesztfájlként használni.

### 9.2. Második tesztszint – biztonságos szimulátor

A teszthez használható

- zsarolóvírus viselkedését utánzó szimulátor,
- saját ártalmatlan tesztprogram,
- kontrollált tesztmappa mintafájlokkal.

A szimulátor ezen a tesztszinten valódi titkosítás nélkül állítja elő a fájlműveleti mintát.

### 9.3. Harmadik tesztszint – elszigetelt virtuális gép

Valódi zsarolóvírus-minta használata csak az alábbi feltételek együttes teljesülésekor merülhet fel.

- A konzulens engedélyezi a vizsgálatot.
- A vizsgálat teljesen elszigetelt virtuális gépen zajlik.
- Nincs internetkapcsolat.
- Nincs megosztott mappa.
- A gazdagép és a virtuális gép nem használ közös vágólapot.
- A virtuális gép pillanatképből bármikor visszaállítható.
- A rendszerben kizárólag tesztadatok vannak.

A projekt első fejlesztési szakaszában nincs szükség valódi zsarolóvírus futtatására.

## 10. Fejlesztési mérföldkövek

### 1. mérföldkő – Dokumentáció és adatterv

- adatkészletek kiválasztása,
- a jellemzők listájának véglegesítése,
- biztonsági szabályok dokumentálása.

Elkészítendő dokumentumok

- `docs/architecture.md`
- `docs/dataset_notes.md`
- `docs/safety_guidelines.md`

### 2. mérföldkő – A kiindulási modell elkészítése Pythonban

- az adatkészlet betöltése,
- előfeldolgozás,
- a jellemzők képzése,
- véletlen erdő (Random Forest) modell tanítása,
- a mérőszámok kiírása.

A tanítás és kiértékelés kimeneti fájljai

- `model.joblib`
- `evaluation_report.md`

### 3. mérföldkő – Naplózó agent C#-ban

- folyamatindítások figyelése,
- fájlrendszeri események naplózása,
- naplók előállítása JSON- és CSV-formátumban,
- `DryRun` mód.

A mérföldkő eredményei

- futtatható C# prototípus,
- naplózott események.

### 4. mérföldkő – A gépi tanulási modell integrálása a C#-alkalmazásba

- ONNX Runtime integráció,
- a jellemzővektor átadása a modellnek,
- a kockázati pontszám kiszámítása,
- döntési logika.

A mérföldkő eredménye

- Kockázati pontszámot számító agent.

### 5. mérföldkő – Védelmi válasz tesztmódban

- riasztás,
- folyamat leállítása csak tesztmódban,
- jelentés készítése az eseményről.

A mérföldkő eredménye

- Működő bemutató ellenőrzött tesztkörnyezetben.

## 11. Konfigurációs példa

Példa az `appsettings.json` beállításaira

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

## 12. A Copilot első fejlesztési feladatai

### 1. feladat – A C#-projektek létrehozása

Hozd létre a C#-megoldást az alábbi projektekkel.

- `RansomwareDefense.Agent`
- `RansomwareDefense.Agent.Tests`

Készíts alap `Program.cs` fájlt, amely betölti az `appsettings.json` konfigurációt, majd elindítja a monitorozó szolgáltatásokat DryRun módban.

### 2. feladat – A folyamatindítások figyelése

Készíts `ProcessMonitor` osztályt, amely észleli az induló folyamatokat, és naplózza az alábbi adatokat.

- A folyamat azonosítója (PID)
- A folyamat neve
- Az indítás időpontja
- Igény szerint a szülőfolyamat adatai

### 3. feladat – A fájlműveletek figyelése

Készíts `FileActivityMonitor` osztályt, amely a `FileSystemWatcher` segítségével figyeli a beállításokban megadott tesztkönyvtárat, és naplózza az alábbi fájlműveleteket.

- létrehozás,
- módosítás,
- törlés,
- átnevezés.

### 4. feladat – Az időablakok összesítése

Készíts `FeatureVector` modellt és `SlidingWindowAggregator` osztályt. Az osztály öt másodperces időablakokba gyűjtse az eseményeket, majd készítsen belőlük jellemzővektort.

### 5. feladat – A kockázat pontozása

Készíts `IModelScorer` interfészt és hozzá egy ideiglenes `MockModelScorer` megvalósítást, amely szabályok alapján számít kockázati pontszámot. Az ONNX integrálása későbbi feladat.

### 6. feladat – Döntés a pontszám alapján

Készíts `ResponsePolicy` osztályt, amely a kockázati pontszám alapján az alábbi döntések egyikét hozza meg.

- Engedélyezés (`allow`)
- Figyelmeztetés (`warn`)
- Blokkolás (`block`)

DryRun módban a rendszer csak naplózza a blokkolási döntést, és hagyja futni a folyamatot.

### 7. feladat – A Python-projekt létrehozása

Készíts Python-projektet az `ml-python` mappában a következő fájlokkal.

- `load_dataset.py`
- `preprocess.py`
- `features.py`
- `train_model.py`
- `evaluate_model.py`
- `export_onnx.py`

Az első verzió bemenete egy mintaadatokat tartalmazó CSV-fájl legyen, az alkalmazott modell pedig véletlen erdő (Random Forest).

## 13. Fontos biztonsági megkötések

- A projekt forráskódja ne tartalmazzon zsarolóvírus-kódot.
- Ne töltsön le automatikusan kártevőmintákat.
- Ne legyen olyan kód, amely valódi fájlokat titkosít.
- A szimulátor kizárólag tesztmappában dolgozhat.
- A folyamatleállítás első verzióban DryRun módban legyen.
- A valódi kártevőkkel végzett tesztelés kívül esik az első fejlesztési mérföldkövek körén.
- A projekt minden része védelmi, oktatási és kutatási célú.

## 14. Szakdolgozati demonstrációs forgatókönyv

A bemutató lépései

1. Elindul a C# agent DryRun módban.
2. A felhasználó elindít egy ártalmatlan tesztprogramot.
3. A tesztprogram sok fájlműveletet végez egy külön tesztmappában.
4. Az agent összegyűjti az eseményeket.
5. A jellemzővektor alapján a modell magas kockázati pontszámot ad.
6. Az agent riasztást naplóz.
7. Tesztmódban bemutatható a folyamatleállítás is.
8. A rendszer jelentést készít az észlelési időről és az érintett fájlok számáról.

## 15. Elvárt eredmény

A fejlesztés végére a prototípusnak az alábbi követelményeket kell teljesítenie.

- Windows környezetben fusson,
- figyelje a folyamatok indulását,
- figyelje a fájlműveleteket egy kijelölt tesztkönyvtárban,
- rövid időablakok alapján jellemzővektort készítsen,
- gépi tanulási modell segítségével kockázati pontszámot számítson,
- gyanús viselkedés esetén riasztást adjon,
- tesztmódban leállítsa a gyanús folyamatot,
- minden eseményt naplózzon későbbi szakdolgozati kiértékeléshez.
