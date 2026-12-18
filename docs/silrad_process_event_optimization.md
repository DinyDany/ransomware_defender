# A SILRAD v1 és v2 folyamatmodell összehasonlítása

A v2 folyamatmodell az eseményazonosítókból képzett jellemzőkkel és csoportos modellválasztással bővíti a v1 alapmodellt. Azonos, 193 csoportból álló teszthalmazon a felismerési arány 21,21%-ról 37,88%-ra nőtt. A 127 jóindulatú csoportból mindkét módszer kettőre javasolt tévesen blokkolást. A v1 publikált felosztáson mért 2,36%-os eredménye más tesztcsoportokra vonatkozik.

A tanítás kizárólag a kiadott SILRAD-adatokból történik. A tanítóadatok között nincsenek helyi végpontnaplók vagy szimulátoros mérések. A kísérlethez nem futtattunk kártevőt. Az agent alapértelmezésben megfigyelő módban indul.

Azonos eseménykód-sorozatok különböző GUID-okkal is előfordulnak. A 193 tesztcsoportból 86 teljes sorozata az illesztési részben is szerepelt. A kalibrációt is figyelembe véve 93 ilyen tesztcsoport volt. A [sorozatklaszteres kísérlet](silrad_sequence_generalization.md) a teljes sorozatokat is elkülöníti. A 37,88% a GUID szerinti felosztás eredménye. Ebből nem lehet következtetni a tanításban nem szereplő sorozatok vagy ismeretlen víruscsaládok felismerési arányára.

## Az eredeti felosztás ellenőrzése

Elsőként megtartottuk az [első kísérlet](silrad_process_event_model.md) tanítási, validációs és tesztcsoportjait. A 156 illesztési csoporton belüli háromrészes keresztvalidáció választotta a modellt; az 53 validációs csoport csak a küszöböket adta. Az eredeti tesztcsoportok nem vettek részt a modellválasztásban. A kiválasztott konfiguráció a tesztértékelés előtt fájlba került, a jelölt ellenőrzőösszegével együtt.

| Módszer | TP a 297 rosszindulatú csoportból | FP a 449 jóindulatú csoportból | Recall |
| --- | ---: | ---: | ---: |
| Első, 22 jellemzős alapmodell | 7 | 0 | 2,36% |
| Keresztvalidációval kiválasztott 128 eseményes jelölt | 10 | 0 | 3,37% |

Ez három további találat, önmagában szerény javulás. A kiválasztott jelölt ebben a kísérletben HistGradientBoostingClassifier volt; az eredmény nem bizonyít statisztikailag szignifikáns vagy éles környezetre általánosítható előnyt. A teljes összehasonlítás a [publikált felosztás riportjában](../ml-python/reports/silrad_process_events_published_comparison.json) található.

## A teljes adatállomány csoportos felosztása

Az eredeti felosztásban az általános rangsorolás nem javult: a ROC AUC 0,6781-ről 0,5913-ra csökkent. A három további blokkolási találat ezért nem értelmezhető minden működési ponton jobb osztályozóként. Ez is indokolja a külön felosztású összehasonlítás és korlátainak együttes közlését.

A második kísérlet egyetlen forrása a `fasttext-all-nofamily.csv`, 196 840 sorral. A fájlt nem fűzzük hozzá a külön tanító- és tesztfájlokhoz. A bemeneti SHA256-azonosító és a szűrés részletei a [v2 mérési riportban](../ml-python/reports/silrad_process_events_optimized_metrics.json) szerepelnek. Forrás: [hivatalos SILRAD dataset](https://github.com/JamilIsp/SILRAD-dataset).

Az első módszerrel azonos konzervatív szabályok kizárják az ellentmondásos címkéjű, több átalakított PID-et tartalmazó vagy nyolcnál kevesebb támogatott eseményű csoportokat. A megtartott populáció 964 csoport és 154 024 eseménysor; ebből 635 csoport jóindulatú, 329 rosszindulatú címkéjű. Az átalakított GUID kizárólag csoportkulcs, a modell nem kapja meg.

A szétválasztás GUID-csoportonként, címke szerint rétegzetten történik. Először 20% tesztet különítünk el, majd a maradék negyedét küszöbvalidációra tartjuk meg. Mindkét lépés véletlenmagja 42.

| Részhalmaz | Jóindulatú csoport | Rosszindulatú csoport | Összesen |
| --- | ---: | ---: | ---: |
| Illesztés és belső modellválasztás | 381 | 197 | 578 |
| Küszöbvalidáció | 127 | 66 | 193 |
| Végső értékelés | 127 | 66 | 193 |

A teljes fájl tartalmazza a korábban tesztelésre használt hivatalos részhalmaz sorait is. A mérés ezért belső összehasonlítás. Független külső validációhoz külön adathalmazra lenne szükség. A GUID szerinti elkülönítés nem zárja ki, hogy ugyanazon eredeti kártevőmintához vagy laborfuttatáshoz tartozó különböző folyamatok eltérő részekbe kerüljenek. Eredeti futás- és családazonosítók nélkül az ilyen magasabb szintű függőség nem ellenőrizhető.

## Jellemzők és modellválasztás

A `silrad_process_events_v2` reprezentáció tíz támogatott eseménytípusból 188 jellemzőt képez. A következő jellemzőcsoportokat használja.

- 8, 32 és 128 eseményes nézetben darabszámok, arányok és különböző eseménytípusok száma;
- a támogatott események egymást követő típuspárjainak aránya;
- eseménytípusonként a leghosszabb azonos típusú sorozat aránya;
- az utolsó esemény típusa, a típusváltások aránya és a különböző átmenetek száma.

Az első döntés nyolc megfigyelt esemény után, a továbbiak nyolceseményes lépésekben történnek. Az agent legfeljebb 128 támogatott esemény azonosítóját tartja meg folyamatonként. A jellemzők kizárólag az addig megfigyelt eseményekből készülnek. A CSV-n belüli sorrendre vonatkozó feltételezés megmarad; valódi időbélyegből származó sebesség vagy késés nincs a bemenetben.

Két reprezentációt, hét osztályozóváltozatot és három döntési aggregációt hasonlítottunk össze, összesen 42 konfigurációt. A jelöltek RandomForest, ExtraTrees, HistGradientBoosting és standardizált logisztikus regresszió változatok. Az aggregáció az egyszeri maximum, két egymást követő jelzés, illetve az utolsó háromból két jelzés volt. A további megerősítést igénylő szabályok rövid csoportjai is a nevezőben maradtak.

A jelöltválasztás csak az 578 illesztési csoport háromrészes, rétegzett keresztvalidációjának predikcióit használja. A véletlenmagot a [modell-összehasonlító program](../ml-python/src/compare_process_event_models.py) rögzíti, a mérési riportban a `cv_seed` mező tartalmazza. A fő cél a lehető legnagyobb csoportszintű felismerési arány legfeljebb 1% téves pozitív arány mellett. Egyezéskor a rangsorolási mutatók döntenek. A küszöbvalidáció és a teszt nem szolgál jelöltválasztásra.

A kiválasztott modell 200 fás RandomForest, legfeljebb 10 szinttel és legalább 3 mintával levélenként. A folyamatonként fordított ablakszámmal súlyozás mellett az osztályok összsúlya csoportszinten kiegyensúlyozott. A választott döntési szabály az egyszeri ablakpontszám maximuma; a több jelzést igénylő változatok nem kerültek az aktív modellbe.

A végső küszöböket csak a 193 küszöbvalidációs csoport adja: figyelmeztetés `0.6926011114100747`, blokkolás `0.7751659183329785`. A kiválasztott konfigurációt és minden jelölt eredményét a gépi riport megőrzi.

## Összehasonlítás azonos tesztcsoportokon

A 22 jellemzős alapmodellt és a v2 modellt ugyanazon az 578 illesztési csoporton tanítottuk. A blokkolási küszöböt mindkét modellnél ugyanazon a 193 validációs csoporton választottuk ki. A táblázat a közös tesztcsoportokon mért eredményeket mutatja.

| Módszer | TP | FP | FN | TN | Precision | Recall | F1 | Téves pozitív arány |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| v1 alapmodell, 22 jellemző | 14 | 2 | 52 | 125 | 87,50% | 21,21% | 34,15% | 1,57% |
| v2 folyamatmodell, 188 jellemző | 25 | 2 | 41 | 125 | 92,59% | 37,88% | 53,76% | 1,57% |

A megfigyelt javulás 11 további valódi találat, 16,67 százalékpont visszahívás-növekedéssel, azonos számú téves találat mellett. Ez a jellemzők, súlyozás és modellválasztás együttes eredménye. A kísérlet nem különíti el az egyes módosítások önálló oksági hatását.

A kiválasztott modell ROC AUC értéke 0,8955, average precision értéke 0,8321. A blokkolási recall 95%-os Wilson-intervalluma körülbelül 27,15–49,94%, a téves pozitív arányé 0,43–5,56%. A teszt téves pozitív aránya meghaladja a küszöbvalidáción célzott 1%-ot: a validációs korlát nem általános garancia. A csoportok feltételezett függetlensége az eredeti futásazonosítók hiányában közelítés.

| További működési pont | TP a 66-ból | FP a 127-ből | Recall | Téves pozitív arány |
| --- | ---: | ---: | ---: | ---: |
| Validáción választott figyelmeztetés | 43 | 16 | 65,15% | 12,60% |
| Rögzített 0,5 referencia | 59 | 39 | 89,39% | 30,71% |

A magasabb visszahívás több téves jelzéssel jár. Az automatikus laborleállítás kizárólag a blokkolási küszöbhöz kötött; a figyelmeztetési pont nem indít folyamatleállítást. Ezek a metrikák nem végpontonkénti napi téves leállítási arányok.

## Élő eseményfeldolgozás

V2-ben a C# agent GUID szerint tárolja az eseményazonosítókat, majd a sorozatot és a sémaellenőrzőösszeget küldi az API-nak. Az API a tanításban is használt `build_sequence_features` függvénnyel képezi a 188 mezőt. Azonos eseménysorozatra ezért ugyanaz a Python-függvény állítja elő az offline és az élő modell bemenetét. Az agent a visszaadott jellemzők pontos névhalmazát és a sémaazonosítót is ellenőrzi.

Az API a v2 modellhez kívülről megadott jellemzővektort elutasítja. A `config/silrad_process_events_v2.json` a szerződés, a modell és a séma külön ellenőrzőösszeggel azonosítható. A modell ellenőrzött bájtsorozatából történik a betöltés.

A megfigyelési és az elkülönített laborprofil `InputRepresentation` értéke `silrad_process_events_v2`. A v2 naplók a `logs/silrad_process_events_v2/` könyvtárba kerülnek. A válaszkezelés ellenőrzi a modell elérhetőségét, a kritikus folyamatok védelmét, a PID-et, a futtatható állományt és a folyamat indulási idejét.

## Reprodukálás és ellenőrzés

```powershell
# Az előre rögzített keresztvalidáció és a külön értékelés futtatása
.\scripts\train_silrad_process_events.ps1

# Csak az eredeti, publikált felosztás összehasonlítása
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\compare_process_event_models.py --protocol published --report artifacts\published_comparison.json --evaluate-selected

# Python egységtesztek mindkét reprezentációhoz
.\ml-python\.venv\Scripts\python.exe -m unittest discover -s ml-python\src -p 'test_process_event*.py' -v

# C# protokoll és feldolgozási tesztek
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter FullyQualifiedName~ProcessEventModelTests

# A v2 API indítása a megfigyelési profilhoz
.\scripts\start_python_api.ps1 -Representation silrad_process_events_v2 -WaitForReady -NoAccessLog
Invoke-RestMethod 'http://127.0.0.1:8000/model-info?representation=silrad_process_events_v2'
```

A modell vagy a kód cseréje után állítsd le az API-t, majd indítsd el ismét. Más bemeneti adatok vagy csomagverziók mellett a keresztvalidáció másik konfigurációt választhat. A v2 exportáló a nem támogatott reprezentációt vagy megerősítési szabályt elutasítja. A szoftververziókat a riport és a `requirements-process-events.txt` rögzíti.

Az ellenőrzésben 60 célzott C#-teszt és 16 Python-teszt sikeres volt. A betanított v2 modell API-függvényen keresztüli próbája 188 mezőt adott, megfelelő séma- és modellazonosítóval. A közös jellemzőképzőre átvezetett kód a rögzített tesztcsoportokon pontosan reprodukálta a `[[125, 2], [41, 25]]` konfúziós mátrixot. Ezek szoftver- és offline modelltesztek; natív folyamatleállítás nem történt.

Az alapértelmezett folyamatmodell a v2. A v1 modell helyi biztonsági másolata a `ml-python/models/silrad_process_events_v1_baseline.joblib` fájl. A verziókövetés a forráskódot, a sémákat és a mérési riportokat tartalmazza. A bináris modelleket a tanítóprogram helyben állítja elő.

## A következtetések határa

A javulást a SILRAD adathalmaz GUID szerint elkülönített csoportjain mértük. A blokkolási küszöbön a rosszindulatú tesztcsoportok többsége észrevétlen maradt. A vizsgálat nem mérte a titkosítás okozta kárt, a beavatkozás késését vagy az ismeretlen zsarolóvírus-családok felismerését. AvosLocker elleni vagy általános éles védelmet az eredmények nem igazolnak.
