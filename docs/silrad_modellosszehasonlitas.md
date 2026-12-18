# A SILRAD v2 folyamatmodellek összehasonlítása

## Cél és használat

A vizsgálat célja annak megállapítása, hogy azonos eseményekből és azonos jellemzőkkel mennyiben tér el a három osztályozó találatainak és téves jelzéseinek száma. A Random Forest, az Extra Trees és a HistGradientBoosting saját modellfájllal és kalibrált küszöbökkel rendelkezik. Az alapértelmezett osztályozó a Random Forest.

1. Az **Áttekintés → Modell API → SILRAD v2 modell** listából válassz modellt, majd indítsd az API-t. A választás a `/predict-process-events` v2 modelljét határozza meg. A futó API modellváltásához állítsd le az agentet, majd az API-t. Az Extra Trees és a HistGradientBoosting a vezérlőben kizárólag megfigyelő módban indítható.
2. A **Mérések → SILRAD modellek összehasonlítása** mindhárom elmentett modellt automatikusan értékeli egyetlen közös bemeneten. Nem indít agentet, nem váltja át az API-t és nem avatkozik be a folyamatok futásába. A **Dashboard megnyitása** külön böngészőlapon mutatja az eredményt.
3. A **Mérések → SILRAD esemény-visszajátszás** a kiválasztott modellt a C# agenten és a helyi API-n keresztül ellenőrzi. Egyetlen csoport vagy a teljes teszthalmaz választható. Futó API mellett az aktív modell az irányadó.
4. A modellfájlok helye az `ml-python/models/` könyvtár. Ha hiányoznak, leállított API és agent mellett a **Műveletek** nézetben indítsd el a Random Forest v2 tanítását, majd az **Extra Trees és HistGradientBoosting tanítása** műveletet. Meglévő Random Forest v2 esetén csak a második szükséges. A vezérlő a lecserélendő fájlokról biztonsági másolatot készít.

A mérések helyi mellékletei a [Riportok](http://127.0.0.1:8765/#reports) nézetben érhetők el. A **Fájlnév vagy útvonal** mezőben keress a nyolc karakteres azonosítóra. A `logs/runs/` alatt az eredeti mérések, a `logs/controller/exports/` alatt a külön elkészített jelentések találhatók.

Az indító a `random_forest`, `extra_trees`, `hist_gradient` azonosítókat fogadja el. A vezérlő a választást a gyermekfolyamatnak adja át a `RANSOMWARE_DEFENSE_PROCESS_MODEL` környezeti változóban. A külön PowerShell-indító ugyanezt a `-ModelId` paraméterrel támogatja. A kiválasztott modell osztályát, fájllenyomatát, sémáját, oszlopsorrendjét és küszöbeit az API ellenőrzi. Hibás modell esetén nincs automatikus helyettesítés.

## Sorozatklaszteres összehasonlítás

A **Mérések → SILRAD modellek – sorozatklaszteres összehasonlítás** módban a **Mérés indítása** mindhárom osztályozót a memóriában tanítja be. Az API modellfájljai és küszöbei változatlanok maradnak. A méréshez a helyi SILRAD-adatfájl és a [rögzített kísérleti terv](../config/silrad_sequence_study_v3.json) szükséges. A vezérlő ellenőrzi mindkettő lenyomatát az indítás és a feldolgozás között. A mérés nem indít agentet, API-t, szimulátort vagy kártevőt.

A **Modellértékelések** alatt a mérés időpontja, a modell és a döntési szint választható ki. A mátrix a kiválasztott modellhez tartozik, a táblázat ugyanazon a döntési szinten mutatja mindhárom eredményt. A **Legalább figyelmeztetés** a blokkolási javaslatokat is magában foglalja. A két oszlop találatait ezért nem szabad összeadni.

### Felosztás és kalibráció

A kérdés az volt, hogy megmarad-e az Extra Trees és a HistGradientBoosting előnye a Random Foresthez képest, ha a tesztben minden teljes eseménysor ismeretlen a tanítás és a küszöbválasztás számára. A forrás a SILRAD `fasttext-all-nofamily.csv` fájlja. A szűrés után az azonos teljes eseménykód-sorozatokat SHA-256 lenyomatuk alapján egy klaszterbe soroltuk, a folyamatazonosítótól és a címkétől függetlenül. A v3 kísérletben alkalmazott `StratifiedGroupKFold` eljárás öt részre osztja a csoportokat. A véletlenmagot a kísérleti terv `split_seed` mezője rögzíti. A 0. rész a teszté, az 1. a kalibrációé, a 2–4. a tanításé. A program ellenőrzi, hogy sem GUID, sem teljes eseménysor nem fordul elő több részhalmazban. Rövid részletek ettől még egyezhetnek.

| Részhalmaz | Jóindulatú | Rosszindulatú | Összes csoport | Különböző teljes sorozat |
|---|---:|---:|---:|---:|
| Tanítás | 381 | 197 | 578 | 364 |
| Kalibráció | 129 | 67 | 196 | 121 |
| Teszt | 125 | 65 | 190 | 114 |

A három v2 osztályozó azonos 188 jellemzőt kap. Az első nyolc eseménytől kezdve nyolc eseményenként készül egy ablak a legutóbbi legfeljebb 128 eseményből. Az ablakok súlya az adott folyamat ablakainak számával és a címkéhez tartozó folyamatok számával fordítottan arányos. A normalizálás a [v3 referencia](silrad_sequence_generalization.md) műveleti sorrendjét követi. A súlyok más, matematikailag egyenértékű számítási sorrendjével végzett ellenőrzéskor a Random Forest egy csoporttal több találatot adott. A közölt futásban mindhárom modell a v3 referencia súlyozását használja. A Random Forest mind a 190 tesztpontszáma egyezik az archivált referenciával.

Csoportonként a legnagyobb ablakpontszám számít. Mindhárom modellhez külön küszöböt választunk a kalibrációs részhalmazon, azonos szabály szerint. A 129 jóindulatú csoportból blokkolásnál 0, figyelmeztetésnél legfeljebb 12 téves jelzés megengedett (0%, illetve legfeljebb 10%). Elsőként a találatok száma, egyezéskor a precizitás, végül a magasabb küszöb dönt. A teszt pontozása csak mindhárom küszöbpár rögzítése után kezdődik.

### A sorozatklaszteres felosztás eredményei

A `88394d4e` azonosítójú mérés 7130 teszteseményből 823 ablakot vizsgált. Minden folyamatcsoport egyszer számít. A találati arány nevezője 65, a téves jelzéseké 125.

| Modell | Blokkolási küszöb | Találat | Téves blokkolás | Jelzési küszöb | Legalább figyelmeztetés | Téves jelzés |
|---|---:|---:|---:|---:|---:|---:|
| Random Forest | 0,8804 | 5/65 (7,69%) | 0/125 | 0,7816 | 17/65 (26,15%) | 3/125 (2,40%) |
| Extra Trees | 0,8696 | 4/65 (6,15%) | 0/125 | 0,7325 | 22/65 (33,85%) | 13/125 (10,40%) |
| HistGradientBoosting | 0,9002 | 5/65 (7,69%) | 0/125 | 0,8080 | 17/65 (26,15%) | 4/125 (3,20%) |

A blokkolási küszöbnél a Random Forest és a HistGradientBoosting egyaránt öt, az Extra Trees négy rosszindulatú csoportot ismert fel. Az Extra Trees találatai mind szerepeltek a Random Forest találatai között. A HistGradientBoosting és a Random Forest öt-öt találatából csak kettő volt közös. A [tízjelöltes kísérletben](silrad_sequence_generalization.md) a klaszterenként súlyozott `v2_cluster` jelölt eredménye 3/65 (4,62%) volt. A GUID szerint súlyozott referenciamodellé 5/65.

Figyelmeztetésnél az Extra Trees összesen öttel több rosszindulatú és tízzel több jóindulatú csoportra jelzett, mint a Random Forest. A 10,40%-os tesztarány meghaladta a kalibrációra előírt 10%-ot. A kalibrációs korlát teljesülése független adatokon nem garantált. Ugyanez vonatkozik a 125 jóindulatú csoporton mért nulla téves blokkolásra.

A GUID-alapú összehasonlításhoz képest a tesztcsoportok összetétele és a blokkolási kalibrációs korlát is változott (1%-ról 0%-ra). A két mérés közötti különbség ezért nem tulajdonítható kizárólag az ismétlődő sorozatok kizárásának. A mérés egy korábban vizsgált adathalmaz belső összehasonlítása. Ismeretlen víruscsaládokra vagy egy futó támadás tényleges leállítására ebből nem lehet következtetni.

A `partitions.csv` mind a 964 csoport felosztását tartalmazza. A `predictions.csv` fájlban egy soron szerepel a három modell pontszáma és döntése. A `model_comparison_report.json` rögzíti a modellparamétereket, verziókat, lenyomatokat, kalibrációs és tesztmátrixokat. Az azonosítók mérések között a GUID lenyomata alapján párosíthatók. A `T001` jellegű sorszámok csak a saját felosztásukon belül értelmezhetők.

## Az osztályozók kiválasztása

- **Extra Trees** a fák elágazásainál véletlenül választott küszöböket is vizsgál. Az eseményszámok, arányok és átmenetek között sok az összefüggés. A véletlenszerű elágazásokkal vizsgálható, hogy a fák együttes döntése mennyire függ egy-egy konkrét határértéktől. A tanítás 200 fát, legfeljebb 12 szintet és levelenként legalább 3 mintát használ.
- **HistGradientBoosting** egymás után épített, kisméretű fákkal korrigálja a korábbi becslések hibáit. Így vizsgálható, hogy több, külön-külön gyenge eseményminta együtt segíti-e a felismerést. A beállítás legfeljebb 120 iteráció, fánként 7 levél, 0,05 tanulási ráta és 1,0 L2-regularizáció. A belső korai leállítás kikapcsolása kizárja az egymással átfedő ablakok véletlen belső validációs felosztását.

Mindkét eljárás a v2 séma 188 számszerű jellemzőjével működik. A tanítás kizárólag a SILRAD eseménykódjaira épült. A bemenet nem tartalmaz családnevet, folyamatnevet vagy szimulátoradatot.

## A GUID-alapú összehasonlítás adatai és reprodukálhatósága

A forrás a SILRAD 1.0 `fasttext-all-nofamily.csv` fájlja. SHA-256 lenyomata `fc1cde7902ad62116f1ed8915ef9b762bc83abfbc6ac40f5bae5b001a08a6e6b`. A projekt saját v2 jellemzőképzését használjuk. Az eredeti fastText-vektorizáló nem része ennek a kísérletnek.

A v2 protokoll szerint az egyesített állományt osztályarány szerint rétegezve, folyamat-GUID alapján, 42-es véletlenmaggal osztjuk fel. A tesztcsoportok a v1 kiértékelésben is szerepeltek.

| Részhalmaz | Jóindulatú | Rosszindulatú | Összesen |
|---|---:|---:|---:|
| Tanítás | 381 | 197 | 578 |
| Kalibráció | 127 | 66 | 193 |
| Teszt | 127 | 66 | 193 |

Az első pontozás a nyolcadik eseménynél történik, majd nyolc eseményenként ismétlődik. A modell legfeljebb az utolsó 128 eseményt látja. A 8, 32 és 128 eseményes nézetekben szereplő gyakoriságokat átmenetek és ismétlődések egészítik ki. A minták súlya fordítottan arányos a csoport ablakszámával és az osztály csoportszámával. Így a hosszú folyamatok több ablaka önmagában nem jelent nagyobb tanítási súlyt.

Csoportonként a legnagyobb ablakpontszám számít. A figyelmeztetés küszöbét a kalibrációs jóindulatú csoportokon legfeljebb 10%, a blokkolási küszöböt legfeljebb 1% téves pozitív arány mellett választjuk ki. A megengedett értékek közül a legnagyobb felismerési arány, majd a precizitás és a magasabb küszöb dönt. A küszöbök modellspecifikusak. A kalibrációs korlát a tesztben túlléphető.

## A GUID-alapú összehasonlítás eredményei

Az `a07cd66a` azonosítójú mérés 49 916 eseményből 6169 közös ablakot és 193 csoporteredményt állított elő modellenként. A felismerési arány nevezője 66 rosszindulatú csoport. A téves pozitív arány nevezője 127 jóindulatú csoport. Egy csoport legfeljebb egyszer számít küszöbönként. A figyelmeztetések száma a blokkolási javaslatokat is magában foglalja.

| Modell | Figyelmeztetési küszöb | Legalább figyelmeztetés | Téves jelzés | Blokkolási küszöb | Helyes blokkolási javaslat | Téves blokkolási javaslat |
|---|---:|---:|---:|---:|---:|---:|
| Random Forest | 0,6926 | 43/66 | 16/127 | 0,7752 | 25/66 (37,88%) | 2/127 (1,57%) |
| Extra Trees | 0,6883 | 44/66 | 14/127 | 0,7430 | 33/66 (50,00%) | 3/127 (2,36%) |
| HistGradientBoosting | 0,6808 | 46/66 | 21/127 | 0,7320 | 40/66 (60,61%) | 7/127 (5,51%) |

A `predictions.csv` tartalmazza a címkéket és mindhárom modell döntéseit. A `model_comparison_report.json` tárolja a teljes pontosságú küszöböket, a modellfájlok lenyomatát és a konfúziós mátrixokat. Az összehasonlító futás ellenőrzi a forrás, a felosztás és a tanításkor mentett tesztmátrixok egyezését. Az Extra Trees (`15617353`) és a HistGradientBoosting (`90d1784f`) teljes visszajátszása modellenként mind a 6169 pontozásnál egyezett az offline ellenőrzéssel.

### Ismétlődő eseménysorok hatása

A különböző GUID-ok ellenére 93 tesztcsoport teljes eseménykód-sorozata előfordult a tanítás vagy a kalibráció során. Az alábbi utólagos ellenőrzésben a fennmaradó 100 csoportot értékeltük változatlan küszöbökkel.

| Modell | Legalább figyelmeztetés | Téves jelzés | Helyes blokkolási javaslat | Téves blokkolási javaslat |
|---|---:|---:|---:|---:|
| Random Forest | 23/43 | 7/57 | 14/43 | 2/57 |
| Extra Trees | 26/43 | 9/57 | 18/43 | 3/57 |
| HistGradientBoosting | 29/43 | 13/57 | 24/43 | 7/57 |

Az Extra Trees a teljes teszten nyolccal több helyes és eggyel több téves blokkolási javaslatot adott a Random Foresthez képest. Figyelmeztetésnél a teljes halmazon kevesebb, az ismétlődéseket kiszűrve több téves jelzést adott. Megfigyelésre ezért ígéretes jelölt, a javulás mértéke további független adatokon ellenőrizendő. A HistGradientBoosting találta meg a legtöbb rosszindulatú csoportot, de az elkülönített sorozatoknál 57 jóindulatúból 7-re is blokkolást javasolt.

A részhalmazban hasonló vagy részben azonos ablakok továbbra is szerepelhetnek. Ez a mérés nem igazolja az ismeretlen zsarolóvírus-családok elleni védelmet vagy a károkozás előtti felismerést. A tíz jelöltet vizsgáló sorozatklaszteres kísérlet a **Műveletek → Kísérleti jelöltek összevetése** alatt külön érhető el. A két vizsgálat eltérő felosztású, a százalékok közvetlen összevetése félrevezető lehet.

## A mérési naplók ellenőrzése

A [helyi mérések és a SILRAD-visszajátszás](meresek_es_visszajatszas.md) ellenőrzése során kilenc mérés megőrzött naplóiból külön export készült. Ezek a **Riportok** alatt a `corrected_` szövegre szűrve találhatók meg. A mérésazonosítók, a futások időtartamai, az eredeti archívumok és a profilok változatlanok. A kilenc export jegyzékében nincs kizárt riport.

- A célfolyamat azonosításához a forgatókönyv azonosítóját, a folyamatadatokat és a Sysmon-azonosítókat használjuk. Az időbeli egybeesés önmagában kevés. A v2 tesztcsomagban (`ea6d5469`) a célfolyamatokhoz rendelt mind a 168 döntés engedélyezés volt. A három jóindulatú eset megfelelt, a három gyanús esetből egyet sem jelzett. A háttérben keletkezett 27 blokkolási javaslat külön kezelendő.
- A kontrollált leállítás (`a7e74010`) eredeti munkakönyvtárában a választ téves mérésazonosítóval naplózták. A célfolyamat, a forgatókönyv, a művelet és az időpont egyezése alapján egy igazolt leállítást sikerült visszanyerni. A futtató megőrzi a szülőmérés azonosítóját.
- A haladó szimulációban a fájlok visszaállítása külön eredmény. A v2 megfigyelés 113 engedélyezés mellett sikertelen, az IsolatedLabObserveOnly kilenc blokkolási ablakkal részleges, a ControlledEncryptionDemo egy igazolt leállítással sikeres. A kontrollált titkosítási próba külön mérésében 14 fájl titkosítása előzte meg a leállítást. A szimulátor ezeket visszaállította.
- A részleges időablak lezárását a tényleges megfigyelés korlátozza. A futtató a lezárás után rögzíti a holdout végső sorszámát és lenyomatát. A helyreállítási riportot a forgatókönyvhöz és az ellenőrzés időpontjához köti. A konfigurációban megadott figyelt könyvtárak felváltják az alapértékeket.
- A mentett holdout értékelése (`dc65d357`) az eredeti CSV-t és a külön File Activity modellt használta, élő adatgyűjtés nélkül. A 13 gyanús ablakból 5 találat, 8 kihagyás, a 22 jóindulatúból 0 téves jelzés volt. Az elérhető tanítási naplóban 0 közös futásazonosítót találtunk. Az eltérő számú oszlopot tartalmazó sorok együtt is olvashatók. Ezek az ablakok nem részei a SILRAD-modellek tanításának vagy összehasonlításának.

A rövid Extra Trees megfigyelésben nem keletkezett pontozható döntés. Ez a próba az indítást és a lezárást ellenőrizte. A felismerési eredmények a címkézett SILRAD-adatokból származnak.

## Ellenőrzés

A sorozatklaszteres összehasonlítás ellenőrzésekor mind a 95 Python-teszt sikeres volt. A regressziós teszt a mentett pontszámokból függetlenül kiszámítja a hat konfúziós mátrixot, ellenőrzi a részhalmazok elkülönítését, a kalibrációs korlátokat, az archivált referencia pontszámait és a sérült exportok elutasítását. A kezdőérték és a bemenetek rögzítése mellett három futásban bájtról bájtra azonos volt a `partitions.csv` és a `predictions.csv`. Ez az ismételhetőséget ellenőrzi. Az eredmény továbbra is egyetlen tesztfelosztásból származik. A vezérlőből indított mérés (`41682e9f`) eredményét külön böngészőlapon is ellenőriztük, a felületen pedig kipróbáltuk a modell és a döntési szint váltását.

Az agent ellenőrzésekor a teljes C#-tesztcsomag 255 tesztje sikeresen lefutott. A riporttesztek az idegen futásazonosító, az eltérő célfolyamat, a hiányzó döntések és a megfigyelő profillal ellentétes beavatkozás kezelését is ellenőrzik. A kilenc ellenőrzött exportban az összes másolt JSON-fájl SHA-256 lenyomata egyezett az exportjegyzékkel. A vezérlőben mindhárom modell API-indítását is ellenőriztük.

A GUID-alapú mérés csoportazonosító szerint párosított blokkolási döntései alapján az Extra Trees mind a 25, a Random Forest által megtalált rosszindulatú csoportot megtartotta, és további 8-at talált. A HistGradientBoosting szintén megtartotta a 25 találatot, és további 15-öt talált. A két, Random Forest által tévesen blokkolandónak jelölt jóindulatú csoportot az Extra Trees és a HistGradientBoosting is ugyanígy értékelte. Az Extra Trees további 1, a HistGradientBoosting további 5 jóindulatú csoportra javasolt blokkolást.
