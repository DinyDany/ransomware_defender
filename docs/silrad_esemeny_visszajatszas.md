# A SILRAD v2 eseményeinek visszajátszása

## Kutatási kérdés

A mérés azt ellenőrzi, hogy a C# agent a SILRAD teszthalmaz eseményeiből ugyanazokon a pontokon ugyanazokat a modellpontszámokat és döntéseket állítja-e elő, mint a mentett modell offline kiértékelése. A vizsgálat második kérdése, hogy egy adott folyamatcsoport hányadik megtartott eseményénél érkezik az első jelzés.

## Használat

1. A vezérlőben nyisd meg a **Mérések** oldalt, és válaszd a **SILRAD esemény-visszajátszás** módot.
2. A **Tesztcsoport** mezőben válaszd ki a teljes teszthalmazt vagy egy csoportot. A lista a csoport rövid azonosítóját, a SILRAD címkéjét és az események számát mutatja.
3. Kattints a **Mérés indítása** gombra. A mérés előrehaladását a feldolgozott eseményablakok száma jelzi. A hosszú csoportok több időt igényelnek.
4. A **Dashboard megnyitása** gomb külön böngészőlapon jeleníti meg a kiértékelést. Egyetlen csoportnál minden ablak pontszáma és döntése látható.

A méréshez a projekt Python-környezete, a .NET SDK, a SILRAD egyesített fájlja és a mentett v2 modell a hozzá tartozó adatlappal szükséges. A vezérlő az elérhető helyi modell API-t ellenőrzi, vagy saját példányt indít. A mérés végén a saját indítású példányt leállítja. A visszajátszás nem igényel rendszergazdai jogosultságot a Windows-eseménynaplóhoz.

## Adatok és felosztás

A forrás a `SILRAD-dataset-SILRAD-1.0/fasttext-all-nofamily.csv`. A `read_processes` a kódolt ProcessGuid alapján csoportosít, és csoporton belül megőrzi a CSV sorrendjét. Kizárja a hiányos azonosítójú sorokat, az ellentmondó címkéjű vagy több PID-hez tartozó csoportokat, a nem támogatott eseménykódokat és a nyolcnál kevesebb megtartott eseményt tartalmazó csoportokat.

A tanítás és a visszajátszás ugyanazt a `pooled_indices` függvényt használja. A rétegzett felosztás 42-es véletlenmaggal előbb 20%-os tesztrészt, majd a maradék negyedéből kalibrációs részt jelöl ki. Az ellenőrzött v2 modellhez 578 tanítási, 193 kalibrációs és 193 tesztcsoport tartozik. A program a forrás és a modell SHA-256 lenyomatát, a jellemzősémát, a csoportszámokat és a tesztesemények számát ellenőrzi. A futás során nincs tanítás vagy küszöbhangolás.

A T001–T193 azonosítók az adott tesztfelosztás sorrendjét követik. A `predictions.csv` tartalmazza a kódolt csoportazonosító SHA-256 lenyomatát is, így az egyedi és teljes futás sorai összevethetők. Másik felosztás esetén az azonos sorszám önmagában nem igazolja a csoportok azonosságát.

## Az agent és az offline számítás összevetése

A vezérlő a `SilradProcessEvents` profilt használja. Az elkülönített agent a `--silrad-replay` belépési ponton csoportazonosítót és rendezett eseménykódokat kap. A címke a Python-oldali kiértékelésben marad. A C# folyamat nem indítja el a figyelőket, az értesítéseket vagy a válaszmotort. Az agent minden csoport feldolgozását üres ablakkal kezdi, így a folyamatok eseményei nem keverednek.

Az élő és a visszajátszott események ugyanazt a `ProcessEventScorer` osztályt használják. A `ProcessEventWindowBuilder` legfeljebb 128 korábbi és aktuális eseményt tart meg. A 8. eseménytől minden nyolcadik eseménynél a `ProcessEventModelClient` elküldi az ablakot a helyi `/predict-process-events` végpontnak. A Python API a v2 séma 188 jellemzőjéből számít pontszámot. A C# kód a modellből származó két küszöbbel dönt. A küszöb elérése is jelzésnek számít. Az utolsó részleges lépéshez nem készül mesterségesen kiegészített ablak.

Az ellenőrzés külön előállítja az offline ablakokat és kötegben pontozza őket. Minden ablaknál egyeznie kell a csoportnak, a sorszámnak, a két küszöbnek és a döntésnek. A pontszám megengedett abszolút eltérése legfeljebb 10⁻¹⁰. Teljes futáskor mindkét konfúziós mátrixnak egyeznie kell a mentett teszteredményekkel is. Hiányzó predikció, megváltozott modell vagy eltérő eredmény esetén a mérés hibával zárul.

## A visszajátszás eredményei

A teljes teszt 49 916 megtartott eseményből 6169 ablakot képzett. Minden ablak átment az összehasonlításon. A csoportszintű kiértékelés a csoport legmagasabb pontszámát használja, így a hosszú folyamatok is egyetlen szavazatot kapnak.

| Döntési szint | Felismert rosszindulatú | Kihagyott | Téves pozitív | Helyes negatív |
|---|---:|---:|---:|---:|
| Legalább figyelmeztetés (0,6926) | 43/66 (65,15%) | 23 | 16/127 (12,60%) | 111 |
| Blokkolási javaslat (0,7752) | 25/66 (37,88%) | 41 | 2/127 (1,57%) | 125 |

A 25 helyesen blokkolásra javasolt csoport közül 23-nál a 8., kettőnél a 16. esemény volt az első ilyen döntés. A kimaradó 41 csoportot a találati időpontok mediánja nem tartalmazza. A T131 jelű, rosszindulatúként címkézett csoport 21 eseményéből két ablak készült. A 8. eseménynél 0,7717-es pontszámmal figyelmeztetés, a 16.-nál 0,7866-os pontszámmal blokkolási javaslat született. Az egyedi visszajátszás ugyanezt az eredményt adta.

## Értelmezési korlátok

A CSV sorrendje alapján csak az esemény sorszáma határozható meg. Ebből nem számítható észlelési idő másodpercekben vagy megvédett fájlok száma. A mérés a pontozás egyezését ellenőrzi. A Sysmon-adatgyűjtés, az élő események sorrendje, a folyamatleállítás és a helyreállítás külön vizsgálatot igényel.

Az agent és az offline útvonal közös jellemzőképzést és modellt használ, ezért az egyezés nem zárja ki a közös módszertani hibát. A korábban vizsgált teszthalmaz folyamatcsoportjai elkülönülnek a tanítástól és a kalibrációtól, viszont azonos eseménykód-sorozatok több részben is előfordulhatnak. A [sorozatok szerinti vizsgálat](silrad_sequence_generalization.md) ezt külön elemzi. A visszajátszás nem igazol egy konkrét víruscsalád elleni éles védelmet.

## Eredményfájlok

A vezérlő minden mérést a `logs/runs/<azonosító>_silrad_replay/` mappában helyez el.

| Fájl | Tartalom |
|---|---|
| `dashboard.html` | Megnyitható mérési eredmény és csoportonkénti táblázat |
| `measurement_summary.md` | Rövid, szöveges összefoglaló |
| `predictions.csv` | Címke, blokkolási javaslat, eseményszám, első jelzés, első blokk, maximum és csoportlenyomat |
| `replay_windows.csv` | Sorszám, döntés, pontszám és küszöbök minden értékelt ablakra |
| `silrad_replay_report.json` | Eredmények, két konfúziós mátrix, forrás-, modell- és sémalenyomat |
| `export_manifest.json` | A mérés eredményfájljainak SHA-256 ellenőrzőösszege |
| `controller_measurement.json`, `run_metadata.json` | A kérés, az adatforrás típusa, a profil és a futás állapota |

Az **Adatok** nézet találattípus-szűrője a `predicted` oszlopot használja, ahol az 1 a blokkolási javaslatot jelenti. A `first_signal` a legalább figyelmeztetési szint első elérése, ezért a rögtön blokkolásra javasolt csoportoknál is van értéke. Az üres sorszámmező azt jelenti, hogy az adott szintet a csoport nem érte el.
