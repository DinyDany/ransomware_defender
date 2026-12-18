# A SILRAD v1 folyamatmodell

A v1 alapmodell 22 jellemzővel dolgozik. A [v1 és v2 összehasonlítása](silrad_process_event_optimization.md) azonos tesztcsoportokon mutatja be a két módszert. A három v2 osztályozót a [modell-összehasonlítás](silrad_modellosszehasonlitas.md) értékeli.

A szakdolgozati kísérlet célja olyan gépi tanulási detektor készítése, amely kizárólag a kiadott SILRAD-adatokon tanul, és ugyanazokat a jellemzőket használja offline értékeléskor és az agent élő Sysmon-feldolgozásában. Az eseménytípusok gyakoriságát használó első modell szigorú blokkolási küszöbnél 2,36% visszahívást ért el a megtartott tesztcsoportokon. Ez a változat kutatási alapmodell; az eredmény önálló végpontvédelemhez nem elegendő.

A tanítás és a kiértékelés nem használ saját szimulátoros adatot, helyi végpontnaplót vagy valódi kártevő futtatásával előállított adatot. A szoftvertesztek kis, mesterséges példái kizárólag a program működését ellenőrzik, a tanított modellbe nem kerülnek be.

## Kutatási kérdések

1. Milyen felismerési eredményt ad a publikált adatok közvetlenül értelmezhető eseményazonosítóiból képzett viselkedési modell?
2. Megvalósítható-e azonos jellemzőképzés a Python tanítókódban és a C# agentben?
3. Eljut-e egy igazolt modellblokk a válaszpolitikáig, és megakadályozható-e a beavatkozás hiányzó modell vagy hibás folyamat-azonosság esetén?

Az első kérdést a dataset elkülönített részén végzett mérés, a másodikat közös referenciapélda, a harmadikat egységtesztek vizsgálják. A harmadik kérdés tesztjeiben a beavatkozó komponens helyettesítő objektum; a teszt nem állít le valódi folyamatot.

## Eltérés az eredeti SILRAD módszertől

Az eredeti tanulmány szöveges mezőkhöz fastText-vektorizálást és átlagolást ír le. A CSV-ket előállító konkrét betanított vektorizáló nem áll rendelkezésre a projektben. A 36 mezős modell a SILRAD által átalakított CSV-adatokon tanult. Az agent az élő feldolgozásban saját hashértékeket és nyers PID-eket küldött. A két reprezentáció eltér. [SILRAD tanulmány, 3.2. fejezet](https://arxiv.org/html/2501.01089v1#S3.SS2).

A v1 kísérlet az eredeti kutatás adatállományaiból tanít Random Forest alapmodellt. A megvalósítás nem reprodukálja a tanulmány teljes SILRAD algoritmusát, fastText-modelljét, inkrementális tanulását vagy ADWIN mechanizmusát. A 36 mezős modell és a heurisztikus pontszámnövelés eredményei a v1 mérésével közvetlenül nem hasonlíthatók össze.

## Adatok és szűrés

Kizárólag a következő két helyi, publikált állomány szerepel a kísérletben:

| Állomány | Eseménysor | Jóindulatú címke | Rosszindulatú címke |
| --- | ---: | ---: | ---: |
| fasttext-trainmodel.csv | 39 999 | 38 818 | 1 181 |
| fasttext-testmodel.csv | 156 841 | 137 312 | 19 529 |

Forrás: [hivatalos SILRAD dataset](https://github.com/JamilIsp/SILRAD-dataset), [Zenodo kiadás](https://doi.org/10.5281/zenodo.17104902). A két bemeneti fájl SHA256-azonosítója a [gépi mérési riportban](../ml-python/reports/silrad_process_events_metrics.json) szerepel. A `fasttext-all-nofamily.csv` nincs hozzáfűzve a többi adathoz, így nem keletkezik ebből ismételt tanító- vagy tesztadat.

A `ProcessGuid` már átalakított értéke átlátszatlan csoportkulcs. Sem ez, sem a `ProcessId` nem osztályozói bemenet. Egy csoport kimarad, ha címkéi ellentmondanak egymásnak vagy több különböző átalakított PID-et tartalmaz. Ez konzervatív szűrés: eltávolíthat valódi eseményeket is, és az eredeti GUID-ok egyediségét nem bizonyítja.

| Szűrés | Tanító CSV sorai | Teszt CSV sorai |
| --- | ---: | ---: |
| A tanító CSV-ben is szereplő GUID miatt eltávolítva | 0 | 53 759 |
| Ellentmondásos csoport miatt eltávolítva | 4 220 | 8 868 |
| A közös eseménylistán kívüli sor | 9 632 | 1 174 |
| Nyolcnál kevesebb támogatott eseményű csoport sora | 2 760 | 16 015 |
| Megtartott sor | 23 387 | 77 025 |
| Megtartott csoport | 209 | 746 |

A tesztből 87 olyan GUID-csoportot távolítunk el, amely a teljes hivatalos tanító CSV-ben előfordul. Az értékelés ezért a szűrés után megtartott csoportra vonatkozik. A 746 tesztcsoport 449 jóindulatú és 297 rosszindulatú címkéjű csoport; ezek nem 746 külön kártevőmintát vagy eredeti laborfuttatást jelentenek.

## Közös jellemzőképzés

A specifikáció egyetlen forrása a [közös JSON séma](../config/silrad_process_events_v1.json), reprezentációja `silrad_process_events_v1`. Eseményazonosítók: `1, 7, 10, 11, 12, 13, 17, 22, 23, 25`.

Folyamatonként az utolsó legfeljebb 32 támogatott eseményt tartjuk meg. Az első kiértékelés nyolc megfigyelt esemény után, a továbbiak nyolceseményes lépésekben történnek. Az első ablakok mérete 8, 16, 24, majd 32; a későbbi ablakok mindig az utolsó 32 eseményt tartalmazzák. Jövőbeli eseményből nem képződik bemenet. A nyolceseményes lépésköz eseményszámot jelent, nem nyolc másodpercet.

A 22 jellemző:

- az ablak eseményeinek száma;
- a különböző eseményazonosítók száma;
- a tíz támogatott eseménytípus darabszáma;
- ugyanennek a tíz eseménytípusnak az ablakmérethez viszonyított aránya.

Az útvonalak, parancssorok, folyamatnevek, azonosítók és címkék nem kerülnek a modell bemeneti mátrixába. A CSV nem tartalmaz valódi időbélyeget, ezért nem számítunk másodpercenkénti aktivitást vagy időalapú detektálási késést. Csoporton belül a CSV sorainak sorrendjét használjuk; ennek valódi időrendi megfelelése az eredeti naplók nélkül nem ellenőrizhető.

A séma SHA256-azonosítója a következő UTF-8 szöveg alapján készül, így a fájl sorvégződése nem befolyásolja:

```text
silrad_process_events_v1|1,7,10,11,12,13,17,22,23,25|32|8|8
```

Az agent beágyazott erőforrásként olvassa a sémát. A Python ugyanabból a fájlból dolgozik. Az API csak pontosan egyező sémaazonosítót és 22 érvényes, egymással konzisztens jellemzőt fogad el; hiányzó oszlopot nem helyettesít automatikusan nullával.

## Tanítás és küszöbválasztás

A 209 megtartott tanítócsoportot rögzített, `42` értékű véletlenmaggal, csoportszintű címke szerint rétegzetten osztjuk fel. A tanítás és a validáció között egyetlen GUID sem közös. A hivatalos teszt CSV csak a külön mérési részhez használatos.

| Részhalmaz | Csoport | Ablak |
| --- | ---: | ---: |
| Tanítás | 156 | 1 959 |
| Validáció | 53 | 893 |
| Teszt | 746 | 9 349 |

RandomForest-paraméterek: 200 fa, legfeljebb 10 szint, legalább 3 minta levélenként, kiegyensúlyozott osztálysúly, egy végrehajtási szál, `random_state=42`. Ezen felül minden tanítócsoport az ablakszámával fordítottan arányos mintasúlyt kap, így a nagyon hosszú naplók nem pusztán méretük miatt uralják a tanítást. Az összes paraméter és a csomagverziók a mérési riportban találhatók.

Egy csoport riaszt, ha bármelyik megfigyelt ablakának pontszáma eléri a küszöböt. A küszöbválasztás ezért csoportonként a legnagyobb ablakpontszámmal dolgozik. A validáción a figyelmeztetési pont legfeljebb 10%, a blokkolási pont legfeljebb 1% empirikus téves pozitív arány mellett maximalizálja a visszahívást. Az így kapott figyelmeztetési küszöb `0.9626877233213337`, a blokkolási küszöb `0.9877030901211272`.

A validáció csak 46 jóindulatú és 7 rosszindulatú csoportot tartalmaz. A nulla validációs téves találat nem igazol általános, 1% alatti hibaarányt: a 95%-os Wilson-intervallum felső határa körülbelül 7,71%. A RandomForest kimenetét osztályozói pontszámként értelmezzük; a döntési küszöb kiválasztása önmagában nem valószínűségkalibrálás.

## A v1 folyamatmodell mérési eredményei

| Működési pont | TP | FP | FN | TN | Precision | Recall | F1 | Téves pozitív arány |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Validáción választott blokkolás | 7 | 0 | 290 | 449 | 100,00% | 2,36% | 4,61% | 0,00% |
| Validáción választott figyelmeztetés | 37 | 37 | 260 | 412 | 50,00% | 12,46% | 19,95% | 8,24% |
| Rögzített 0,5 referencia | 179 | 112 | 118 | 337 | 61,51% | 60,27% | 60,88% | 24,94% |

A táblázat a 746 megtartott tesztcsoport eredménye. A rögzített 0,5-ös pont az eredmény értelmezését segítő összehasonlítás; nem ez alapján választottuk a működési küszöböt. A csoportszintű ROC AUC `0.6781`, az average precision `0.5636`. Az ablakonkénti eredmények és a prior-alapú DummyClassifier összehasonlítás külön szerepelnek a JSON-riportban.

A blokkolási recall 95%-os Wilson-intervalluma körülbelül 1,15–4,78%, a téves pozitív arányé 0–0,85%. Az intervallumok független csoportokat feltételeznek; az eredeti futás- és családazonosítók hiánya miatt ez közelítés. A csoportszintű téves pozitív arány nem azonos a végpontonkénti napi téves leállítások számával.

Az eredmény azt mutatja, hogy ebben a kísérletben az eseménytípusok darabszáma és aránya kevés információt ad a nagy visszahívású, alacsony téves riasztású védelemhez. A több információt tartalmazó szöveges mezők kompatibilis feldolgozásának hiányát ez az alapmodell nem pótolja. A kísérlet nem bizonyítja, hogy minden lehetséges, kizárólag a datasetet használó módszer ugyanezt az eredményt adná.

## Az agent működése

```mermaid
flowchart LR
    S[Sysmon] --> Q[Korlátos eseménysor]
    Q --> W[Folyamatonkénti eseményablak]
    W --> M[Python modell API]
    M --> P[Válaszpolitika]
    P --> A[Riasztás és napló]
    P --> E[Ellenőrzött laborbeavatkozás]
```

A v1 az eseménykódokból számítja a jellemzőket, hash-leképezés és heurisztikus pontszámnövelés nélkül. Ha a modell vagy a séma nem érhető el, az értékelés `unavailable` állapotot kap, és a rendszer nem kezdeményez ML-alapú beavatkozást. A modell vagy a Sysmon elérhetetlenségét az állapotjelentés jelzi.

Az agent GUID szerint tárolja az eseményablakokat, és a PID változását is ellenőrzi. Legfeljebb 4096 folyamat állapotát tárolja. Tíz perc inaktivitás után a következő esemény üres ablakba kerül. A kapacitás elérésekor az agent a legrégebben látott állapotot törli. A Sysmon-eseményeket egyetlen fogyasztó dolgozza fel egy 4096 elemű sorból. Túlcsordulás vagy figyelési hiba esetén a pontozás leáll, a hibát az állapotjelentés jelzi. A folytatáshoz az agentet ismét el kell indítani.

### A folyamatmodell profiljai

| Profil | Döntés | Beavatkozás |
| --- | --- | --- |
| SilradProcessEvents | Modell alapján allow, warn vagy block | DryRun, nincs folyamatleállítás; alapértelmezett profil |
| SilradProcessEventsEnforced | Modell alapján allow, warn vagy block | Csak explicit, izolált laborprofilban, a meglévő kritikusfolyamat- és rendszerkönyvtár-védelmekkel |

A laborbeavatkozás közvetlenül az ML-blokkból indul. Ellenőrzi a sémaazonosítót, a blokkhatárt, az eseményszámot, a futó folyamat PID-jét, tényleges futtatható állományát és indulási idejét. A Sysmon Process Create eseménye nélkül az agent nem állíthatja le a folyamatot. A gyermekfolyamatokat a meglévő leállító komponens nem állítja le automatikusan.

A `MonitoringScope` beállítás nem telepít vagy módosít Sysmont. A megfigyelhető eseményeket a Sysmon konfigurációja határozza meg. A tesztprogramokra szűkített szabályok és a `config/sysmon/sysmon_isolated_lab_full_machine.xml` laborbeállítás eltérő eseményeloszlást adhatnak.

A folyamatmodell döntéseinek eseménytípusa `SILRAD_PROCESS_EVENT_DECISION`, forrásuk `SILRAD_PROCESS_EVENT_MODEL`. Tartalmazzák a jellemzőket, sémaazonosítót, küszöböket, modell-elérhetőséget és a döntési időpontot. Az általános detection report a sikeres modellértékeléseket számolja; az elérhetetlenségi rekordokat nem minősíti jóindulatúnak. Az eseményszintű SILRAD-riportok és a szimulátoros mérések külön vizsgálatokhoz tartoznak.

## Reprodukálás

A döntési rekord `model_sha256` mezője azonosítja a pontozáshoz betöltött konkrét modellfájlt, így a futás összerendelhető a tanítási riporttal. A v1 kísérlet naplóinak és riportjainak helye a `logs/silrad_process_events/` könyvtár.

Az élő agenthez Windows, telepített és megfelelően konfigurált Sysmon, olvasható eseménynapló és a választott műveletekhez megfelelő jogosultság szükséges. A folyamatmodell profiljaiban a döntési küszöböket a betöltött modell adja az API-n keresztül. Az eseménymodellhez tartozó `SilradModel.WarnThreshold` és `BlockThreshold` értékek nem szabályozzák ezt az ágat.

A parancsokat a repository gyökeréből kell futtatni. A mért Python-verzió 3.13.2. A kísérlet fő csomagverzióit a [requirements-process-events.txt](../ml-python/requirements-process-events.txt) rögzíti. A .NET projekt célkeretrendszere .NET 8.

```powershell
# Szükség esetén a meglévő virtuális környezet függőségeinek telepítése
.\ml-python\.venv\Scripts\python.exe -m pip install -r .\ml-python\requirements-process-events.txt

# Az első, v1 kísérlet reprodukálása az aktív modell felülírása nélkül
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\train_process_event_model.py --output-dir artifacts\v1_baseline --report artifacts\v1_metrics.json

# Python egységtesztek
.\ml-python\.venv\Scripts\python.exe -m unittest discover -s ml-python\src -p test_process_events.py -v

# A C# folyamatmodell egységtesztjei
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter FullyQualifiedName~ProcessEventModelTests

# Az aktív v2 agent indítását a külön optimalizálási dokumentáció írja le.
```

A fenti parancs az `artifacts/v1_baseline/` könyvtárba menti a `silrad_process_events.joblib` modellt és a `silrad_process_events_metadata.json` adatlapot. A helyi riport az `artifacts/v1_metrics.json` fájlba kerül. Így a kísérlet nem írja felül az API v2 modelljét. A [v1 mérési riport](../ml-python/reports/silrad_process_events_metrics.json) a bemeneti ellenőrzőösszegeket, szűréseket, a felosztást, a modellparamétereket, a küszöböket és az eredményeket is tartalmazza.

## Igazolt és nyitott tulajdonságok

Az ellenőrzésben 57 célzott C#-teszt és 10 Python-teszt sikeres volt. A teljes C# tesztprojekt lefordult. A C#-tesztek a v1 modellt, az érvényes profilbeállításokat, függőségfeloldást, állapotjelzést, riasztásokat és válaszpolitikát fedték le. A szimulátoros integrációs tesztek nem voltak részei ennek a futásnak. A betanított modell API-függvényen keresztüli próbája a 22 mezős sémát és a modell ellenőrzőösszegét is ellenőrizte.

```powershell
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --no-restore --filter 'FullyQualifiedName~ProcessEventModelTests|FullyQualifiedName~ConfigurationTests|FullyQualifiedName~ModelScorerRegistrationTests|FullyQualifiedName~ProfileValidatorTests|FullyQualifiedName~HealthCheckServiceTests|FullyQualifiedName~AlertServiceTests|FullyQualifiedName~UserAlertServiceTests|FullyQualifiedName~ResponsePolicyTests'
```

A közös referenciapélda igazolja a Python és a C# jellemzőképzés egyezését. Az egységtesztek ellenőrzik a gördülő ablakot, GUID-elkülönítést, sémaeltérések és hibás modell elutasítását, a válaszpolitikai kapcsolatot és a folyamat-azonosság vizsgálatát. A betanított modell külön betölthető és a közös bemeneti szerződésen keresztül pontozható.

Az adathalmaz alapján nem mérhető a valós felismerési késés, a titkosított fájlok száma vagy a megóvott adatmennyiség. A vizsgálat során nem futtattunk zsarolóvírust, nem gyűjtöttünk helyi tanítóadatot, és nem végeztünk éles leállítási próbát. A helyettesítő objektumokat használó tesztek a válaszkezelést ellenőrzik. Családcímkék és eredeti futásazonosítók hiányában az AvosLocker vagy más konkrét család felismerési aránya nem állapítható meg.

## A mérés értelmezése

A v1 kísérletben a tanítás és a kiértékelés közös jellemzősémára épül. A GUID szerinti elkülönítés csökkenti a folyamatok közötti adatszivárgást. A különböző azonosítókhoz tartozó eseménysorok azonban egyezhetnek. Ezt a [sorozatklaszteres vizsgálat](silrad_sequence_generalization.md) elemzi.
