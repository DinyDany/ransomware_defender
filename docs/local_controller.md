# A helyi vezérlő használata

## Cél és indítás

A vezérlőből indítható a modell API, az agent és a mérés. A böngészőben megvizsgálhatók az események és a modell döntései, továbbá elkészíthető a kiválasztott futás jelentése. A HTML-riport külön böngészőlapon nyílik meg.

```powershell
.\scripts\start_controller.ps1
```

Az indító a projekt Python-környezetét használja, és megnyitja a [helyi vezérlőt](http://127.0.0.1:8765). A környezet létrehozását a [telepítési útmutató](../README.md#telepítés-és-indítás) ismerteti. A böngészőlap bezárása után a vezérlő tovább fut. A **Vezérlő leállítása** gomb és az indító terminálban a Ctrl+C billentyűkombináció a vezérlő saját gyermekfolyamatait is leállítja.

Ha a porton már ugyanennek a projektkönyvtárnak a vezérlője fut, az indító a meglévő felületet nyitja meg. A futó feladatokat ez nem érinti. A `-NoBrowser` kapcsolóval a böngésző megnyitása nélkül ellenőrizhető a meglévő példány.

Az indító a `/api/identity` végponton ellenőrzi az alkalmazás, a protokoll és a projektkönyvtár azonosítóját. Átirányítást nem követ. Ha más szolgáltatás vagy egy másik projekt vezérlője használja a portot, az indító a futó folyamat érintése nélkül másik portot javasol. Szabad port esetén a lefoglalt socketet közvetlenül a kiszolgálónak adja át.

Másik port választásához és a böngésző automatikus megnyitásának kihagyásához használd a következő parancsot.

```powershell
.\scripts\start_controller.ps1 -Port 8766 -NoBrowser
```

Előfeltétel a meglévő `ml-python/.venv` környezet a `requirements-process-events.txt` függőségeivel. A statikus HTML/CSS/JavaScript felülethez nincs Node-, npm- vagy külön frontend-telepítés. Az agent fordításához és teszteléséhez .NET SDK szükséges. A teljes C#-tesztcsomag és a PowerShell-alapú mérési exportok a PowerShell 7 (`pwsh`) futtatót használják. A SILRAD-visszajátszás riportjait Python készíti.

## Felületek és műveletek

| Nézet | Funkció |
| --- | --- |
| Áttekintés | API és agent indítása, leállítása, üzemmód, modell, élő Sysmon- és döntésszámlálók |
| Műveletek | Tanítás, szoftvertesztek, Sysmon-ellenőrzés és export |
| Mérések | Mérési mód és profil kiválasztása, indítás, folyamatjelző, modellértékelések és konfúziós mátrix |
| Adatok | Lapozható CSV-nézet, címke-, eseménykód-, TP/FP/FN/TN-, részhalmaz- és módszerszűrés, szöveges keresés |
| Riportok | HTML dashboardok, mérési JSON-riportok, CSV-k és dokumentáció előnézete, letöltése |

A **Műveletek** nézetben az alábbi feladatok indíthatók.

- Python-tesztek a modellekhez és a vezérlőhöz
- Az **Agenttesztek** gyors ellenőrzése és a **Teljes C#-tesztcsomag** a szimulátorral és a riportokkal együtt
- A Sysmon-napló olvashatóságának és az események elérhetőségének ellenőrzése
- Tíz kísérleti jelölt összevetése elkülönített sorozatklasztereken
- A befejezett sorozatvizsgálat mentett modelljének és predikcióinak ellenőrzése
- A Random Forest, az Extra Trees és a HistGradientBoosting tanítása a GUID szerinti felosztásban
- HTML-riport és jelentés készítése

A vezérlő a gépen beállított Sysmon-naplót olvassa. A Sysmon telepítése és konfigurálása külön rendszerfeladat. A SILRAD-modellek tanítása a kiadott adathalmazra épül, a futtatáshoz nincs szükség kártevőre.

## Navigáció és riportok

A modellértékelések táblázata azonos tesztcsoportokon hasonlítja össze a módszereket. A módszertan és az adatszűrés részletei a **Forrás** szakaszban nyithatók meg.

A **Riportok** oldalon a **Dashboard készítése** a kiválasztott mérés HTML-nézetét állítja elő. A **Jelentés készítése** összefoglalót és mellékleteket is készít.

A **Műveletek** oldalon a futó feladat neve, állapota és leállítási lehetősége látható. A technikai naplók a `logs/controller/jobs/` könyvtárban maradnak. A Sysmon-ellenőrzés eredménye a mérési riportok között érhető el.

A felület kialakításánál az [NN/g felülettervezési irányelveit](https://www.nngroup.com/articles/aesthetic-minimalist-design/) és a [GOV.UK állapotjelzéseit](https://design-system.service.gov.uk/components/tag/) vettük figyelembe. A böngészős ellenőrzés mind az öt nézetben kiterjedt a navigációra, a szűrésre, a lapozásra, a riportelőnézetre és a 390 képpont széles megjelenítésre.

Az export forrása egy archivált mérés vagy az aktuális naplókönyvtár lehet. A felület megmutatja a forrás útvonalát és a napló méretét. Minden export külön eredménykönyvtárat kap.

## Modell és szolgáltatások kezelése

Az **Áttekintés → Modell API → SILRAD v2 modell** listában indítás előtt választható a Random Forest, az Extra Trees vagy a HistGradientBoosting. Utóbbi kettő megfigyelő módban használható. Váltáshoz előbb az agentet, majd az API-t kell leállítani. A kívánt modell kiválasztása után az API, majd a megfigyelő agent indítható. A választás a v2 folyamatmodellre vonatkozik. A fájlműveleti és 36 mezős eseménymodell ettől független.

A **Műveletek → Extra Trees és HistGradientBoosting tanítása** mindkét változatot elkészíti az eredeti SILRAD-adatokból. A **Mérések → SILRAD modellek összehasonlítása** külön tanítás nélkül, azonos ablakokon értékeli a három elmentett modellt. A teljes teszt és a tanításból, illetve kalibrációból ismeretlen eseménysorok eredményei külön táblázatban láthatók. [Módszertan és mérési eredmények](silrad_modellosszehasonlitas.md)

Az API a `127.0.0.1:8000` címen, a vezérlőtől külön folyamatban indul. A felület megkülönbözteti a folyamat jelenlétét a v2 modell sikeres betöltésétől. A másik indításból már futó API állapota olvasható, de a vezérlő nem állítja le idegen folyamatként.

Az agent indítása először lefordítja a C# projektet, majd a lefordított DLL-t futtatja. A vezérlő ellenőrzi a forrás és a fordítási kimenet profilját. A C# agent az összeállított beállításokat is ellenőrzi. Az alapértelmezés a `SilradProcessEvents` megfigyelő profil, v2 bemenettel és `DryRun=true` beállítással. Az agenthez előbb a v2 modellt betöltő API szükséges. A vezérlő az agent fordítása és futása közben elutasítja az API kézi leállítását.

A tanításhoz le kell állítani az API-t és az agentet. A vezérlő megerősítést kér, majd a lecserélendő fájlokat az `artifacts/controller_model_backups/` könyvtárba menti. A tanítás végén ellenőrzi a modell betölthetőségét. Sikertelen vagy megszakított feladatnál visszaállítja a mentett fájlokat.

A **Kísérleti jelöltek összevetése** a v3 kísérletet futtatja saját eredménykönyvtárban. A **SILRAD modellek – sorozatklaszteres összehasonlítás** a három rögzített v2 osztályozót tanítja és kalibrálja ugyanazon a v3 felosztáson. A **Modellértékelések** alatt a mérés, a modell és a döntési szint választható ki. A **Legalább figyelmeztetés** a blokkolási javaslatokat is tartalmazza. Mindkét művelet változatlanul hagyja az API modelljeit. [Felosztás és eredmények](silrad_modellosszehasonlitas.md#sorozatklaszteres-összehasonlítás)

## Élő megfigyelés és automatikus folyamatleállítás

### Használat

1. Az **Áttekintés** oldalon indítsd el a **Modell API** szolgáltatást. Várd meg a modell betöltését.
2. Megfigyeléshez indítsd el az agentet az alapbeállításokkal. Leállítási próbához kizárólag elkülönített Windows-tesztgépen jelöld be az **Automatikus folyamatleállítás** lehetőséget, majd indításkor erősítsd meg a választást. Téves jelzéskor egy alkalmazás mentetlen adatai elveszhetnek.
3. Az **Agent → Leállítás** gomb megszakítja az indítást vagy lezárja a futó agentet. A módot a következő indításkor választhatod ki. Indításkor a megfigyelő mód az alapértelmezés. A böngészőlap bezárása önmagában nem vonja vissza a futó agent engedélyét.

### A számlálók értelmezése

| Mező | Számlálási egység |
| --- | --- |
| Sysmon-események | A figyelőhöz az indítás óta beérkezett, a séma eseménykódjaira szűrt rekordok, még a feldolgozás előtt. |
| Kiértékelt ablakok | Sikeres modellválaszok. A v2 folyamatonként az első 8, majd minden további 8 eseménynél értékel, legfeljebb az utolsó 128 eseményből. |
| Figyelmeztetések és blokkolási javaslatok | A `warn` és a `block` döntésű ablakok. Ugyanaz a folyamat több ilyen ablakot is adhat. |
| Leállított folyamatok | Az agent leállítási kérelme után 5 másodpercen belül visszaigazolt kilépések. A korábban kilépett folyamat, a megtagadás, a hiba és az időtúllépés külön összesítésbe kerül. |
| Legutóbbi 10 riasztás | Az aktuális megfigyelés utolsó tíz figyelmeztetése és blokkolási javaslata együtt, a legújabbal kezdve. A görgethető lista az időpontot, a folyamat nevét, a PID-et, a döntést és a modellpontszámot mutatja. |
| Utolsó leállítás | A legutóbbi igazolt leállítás időpontja, a folyamat neve és PID-je. |

Az agent a saját PID-jéről indított műveleteket a beérkezés után, még a modell kiértékelése előtt kiszűri. Ezek beleszámítanak a Sysmon-események számába, de nem hoznak létre kiértékelt ablakot vagy riasztást. A többi `dotnet.exe` folyamatot és a más folyamatok által az agent felé kezdeményezett hozzáféréseket továbbra is vizsgálja.

A `ControllerSession` a memóriában számol. A `ControllerStatusWriter` másodpercenként cseréli a `logs/controller/jobs/<munkamenet>.status` fájlt. A vezérlő a saját futó agentjének munkamenet-azonosítóját, PID-jét, profilját és az állapot frissességét ellenőrzi. Hat másodpercnél régebbi adatokat a felület nem jelenít meg élőként. A munkamenet lezárásakor a vezérlő eltávolítja az állapotfájlt. Korábbi mérések és a SILRAD-visszajátszás eredményei nem kerülnek a számlálókba.

A **Figyel** állapot aktív Sysmon-feliratkozást jelez. A tényleges lefedettséget a gépen alkalmazott Sysmon-szabályok és a napló olvasási jogosultsága határozzák meg. A projekt tesztkonfigurációja több eseménytípust a tesztprogramokra és tesztkönyvtárakra szűr. A `FullMachineLab` profil önmagában nem bővíti a Sysmon adatgyűjtését. Hiányzó eseményekből a modell nem tud döntést hozni.

### A leállítás feltételei

A vezérlő egyetlen indításra választja a `SilradProcessEventsEnforced` profilt. A lemezen lévő alapkonfigurációt változatlanul hagyja. A kiszolgáló csak a helyi munkamenethez tartozó, külön megerősített kérést fogadja el. A böngésző nem adhat meg célfolyamatot, végrehajtandó parancsot vagy saját küszöböt. Külső indítású API-val csak a megfigyelés választható. Ha a saját API kilép, a vezérlő a leállítási engedéllyel futó agentet is leállítja.

A vezérlő összeveti a v2 modell SHA-256 lenyomatát és a blokkolási küszöböt a helyi metaadatokkal. Az agent az engedélyezett munkamenet minden sikeres válaszánál ellenőrzi mindkettőt. Eltérés esetén az adott ablak kiértékelése sikertelen. Kizárólag a SILRAD folyamatmodell magas súlyosságú `block` döntése vezethet beavatkozáshoz. A válaszkezelő ellenőrzi a PID-et, az elérési utat és a Sysmon által rögzített folyamatindítás idejét. Az indulási idő megengedett eltérése legfeljebb egy másodperc. A hiányzó indítási esemény kizárja a leállítást.

Az agent saját magát, a védett folyamatokat, a 0. munkamenet folyamatait és más Windows-munkamenetek folyamatait kizárja. A folyamatfát nem állítja le. Az adatvesztést vagy feldolgozási hibát jelző állapot az agent következő indításáig megakadályozza a beavatkozást. A jogosultság nem garantálja a leállítás sikerét. A rendszer prototípus, az önálló éles védelem hatásossága nincs igazolva.

### Működési próbák

A `61bbc2d2` azonosítójú megfigyelési próbában az `init-test-directory` és a `benign-small` lefutása alatt 188 Sysmon-rekord érkezett. A naplóban és az élő összesítésben egyaránt 21 sikeres ablakértékelés, 0 figyelmeztetés, 10 blokkolási javaslat és 0 leállítás szerepelt. A szimulátor mind a 11 ablaka `allow` döntést kapott. Mind a 10 blokkolási javaslat ugyanazon védett `MsMpEng.exe` folyamat 10-es eseménykódjához tartozott. A jóindulatú tesztben ezek téves jelzések. Egyetlen rövid próba alapján nem becsülhető meg az általános tévesriasztási arány.

A leállítás külön próbája egy erre a célra indított, tétlen gyermekfolyamatot és előre meghatározott modellválaszt használt. A folyamat megfigyelő módban, eltérő modellazonosító, figyelmeztetés, hibás kezdési idő és feldolgozási hiba esetén futva maradt. Az engedélyezett, egyező azonosítójú `block` esetben kilépett, a leállításszámláló egyre nőtt. Ez a válaszkezelés működését igazolja. A próba nem mérte valódi zsarolóvírus felismerését. A tanítóadatok és a modell változatlanok maradtak.

## SILRAD esemény-visszajátszás

A **Mérések** oldalon a **SILRAD esemény-visszajátszás** mód a teljes v2 teszthalmazt vagy egyetlen kiválasztott csoportot értékel. A C# agent külön indítási módja kizárólag a pontozást végzi. A vezérlő szükség esetén elindítja a helyi modell API-t. A Sysmon- és szimulátorbeállítások erre a mérésre nem vonatkoznak. A folyamatjelző az aktuális csoportot, az esemény sorszámát és az értékelt ablakok számát mutatja.

A **Dashboard megnyitása** külön böngészőlapon mutatja az eredményt. Egy csoport kiválasztásakor az egymást követő modellpontszámok is megjelennek. A **Riportok** oldalon mindkét exportgomb a visszajátszás saját eredményfájljaiból dolgozik. Az **Adatok** nézetben a méréshez tartozó `predictions.csv` szűrhető címke és találattípus szerint. [A felosztás, az ellenőrzés és az értelmezés részletei](silrad_esemeny_visszajatszas.md)

## Mérési folyamatjelző

A folyamatjelző minden nézetben kiemeli az aktuális lépést. Élő mérésnél az előkészítés, az agent indítása, a mérés, a feldolgozás lezárása, a kiértékelés és az export követhető. A sorozatklaszteres összehasonlításnál a felosztás, az ablakképzés, a tanítás és kalibráció, a pontozás, az ellenőrzés és az export jelenik meg. Nézetváltás és oldalfrissítés után is ugyanannak a kérésnek az állapota látszik.

A részletsor a tényleges műveletet jelzi, például agentfordítás, adott teszteset, tesztfájlok visszaállítása, függő események feldolgozása vagy dashboard-export. A biztonságos tesztcsomag és a holdout-gyűjtés az elkészült tesztesetek számát, az összes tesztesetet és az ismétlést is közli. Az időzített megfigyelés visszaszámlálót kap; ez az előírt megfigyelési időt méri, nem az export elkészültét becsüli. A teljes futás eltelt ideje külön látszik. Ismeretlen időtartamú műveletekhez nem készül becsült százalék vagy hátralévő idő.

Az állapot külön, kérésazonosítóhoz kötött `logs/controller/measurement_requests/<id>.progress.json` fájlon jut el a Python-indítótól és a PowerShell-futtatótól a vezérlőhöz. A fájl cseréje atomi; részleges, hibás vagy más kéréshez tartozó állapotot az olvasó elutasít. A felület futás közben másodpercenként kér frissítést. Az állapot nem a konzolnapló szövegéből származik, nem mérési bizonyíték, és nem kerül az exportált mérési csomagba vagy a riportkatalógusba. Az eseményfeldolgozás, a modellek és a felismerési küszöbök változatlanok.

Ellenőrzés: a vezérlőhöz tartozó 32 Python-teszt sikeres, beleértve a tényleges PowerShellből érkező állapotokat, az elkülönített kéréseket és a hibásan leállt munka utolsó lépésének megőrzését. Böngészőben ellenőrzött mind a hat lépés, a darabszám, a visszaszámláló, a leállítás és a hiba megjelenítése, valamint a 390 képpontos mobilnézet. A böngészős megjelenítési próba mesterséges munkaállapotokat használt, modellt vagy szimulátort nem indított.

## A vezérlő mérési tesztkönyvtára

A vezérlő minden szimulátoros méréshez külön `artifacts/controller_measurements/<kérésazonosító>/test-files` könyvtárat hoz létre. A részfolyamatok ebből az elrendezésből veszik a tesztútvonalat. A szimulátor ellenőrzi a mérési munkakönyvtárat és a linkeken átvezető tesztútvonalakat. A SafeWorker ugyanabból a mérési másolatból épül és indul.

A szimulátoros módok az agent indítása előtt készítik elő a tesztkönyvtárat. A könyvtárhoz kötött profilok fájlfigyelése és védett útvonala ugyanarra a helyre mutat. A mérés metaadatai és az adott futás eseményeit összesítő riportok a tényleges utat használják. A közvetlenül futtatott PowerShell-mérések alapértelmezett tesztkönyvtára `C:\RansomwareDefenseTest`.

A projekthez mellékelt szűkített Sysmon-konfiguráció mindkét elrendezés fájleseményeire tartalmaz szabályt. Az aktív Sysmon-konfiguráció külön rendszerbeállítás. A vezérlő a mérés során csak olvassa a naplót. [Microsoft – Sysmon eseményszűrés](https://learn.microsoft.com/en-us/sysinternals/downloads/sysmon#event-filtering-entries)

A vezérlőn át futtatott próbamérésekben a DemoSafe biztonságos tesztcsomag mind a hat esete és a SilradProcessEvents Haladó szimulációja is végigfutott. A haladó szimuláció mind a tíz próbaállományt visszaállította. Mindkét futás riportot és dashboardot készített. A környezet a Sysmon-napló lekérdezését megtagadta, ezért a dashboardok hiányos adatgyűjtést jeleznek. A riport előkészítéséhez használt PowerShell-összesítés a döntés nélküli eseteket nem értékelhetőként számolja, és üresen hagyja a hozzájuk tartozó arányokat.

## Agentindítás WMI-hozzáférés nélkül

Az `agent_check` lépés ellenőrzi, hogy fut-e másik agent. A `Win32_Process` WMI/CIM lekérdezés `Access denied` hibája a folyamatok felsorolásához szükséges jogosultságra utal. Ebben a lépésben még nincs modellértékelés.

A közös `scripts/agent_process_inspection.ps1` segéd először közvetlen Windows-lekérdezéssel ellenőrzi a `dotnet` és `RansomwareDefense.Agent` folyamatokat. A parancssort a `NtQueryInformationProcess` `ProcessCommandLineInformation` lekérdezésével olvassa, korlátozott lekérdezési jogot kérő folyamathandle-lel. Nem kér debug jogosultságot és nem módosít idegen folyamatot. A megoldást a központi mérésfuttató és a holdout-gyűjtő egyaránt használja. Ha a natív lekérdezés nem használható, célzott CIM-lekérdezés marad kompatibilitási tartalékként. Ha egyik úton sem állapítható meg a releváns folyamatok kiléte, az indítás továbbra is hibával megáll; ez nem számít „nincs futó agent” eredménynek. Háttér: [Microsoft – folyamat-hozzáférési jogok](https://learn.microsoft.com/en-us/windows/win32/procthread/process-security-and-access-rights), [NtDoc – ProcessCommandLineInformation](https://ntdoc.m417z.com/processinfoclass#processcommandlineinformation-60).

Az azonosítás a belépő DLL vagy a `dotnet run --project` célprojekt nevén alapul. A `dotnet build`, a `dotnet test` és az agenttesztek elérési útja önmagában nem jelenti azt, hogy az agent fut. A vezérlő megakadályozza a dupla indítást.

Ellenőrzés: hat célzott Python-regressziós teszt valódi, ártalmatlan .NET-tesztfolyamattal, szándékosan letiltott WMI-vel, mindkét futtatóval; külön vizsgált kompatibilitási tartalék, olvashatatlan parancssor, hibás lekérdezés, más .NET-program, build/test parancs és dupla indítás. A vezérlő további 32 Python-tesztje és a két érintett C# scriptszerződés-teszt is része az ellenőrzésnek. A tényleges PowerShell–agent–export indítási próba az alapértelmezett futtatási jogosultságokkal befejeződött (`completed`, `drained`, `complete`), saját munkakönyvtárban, kétmásodperces megfigyeléssel, Mock pontozóval és kikapcsolt Sysmon-forrással. A próba az indítást és a lezárást vizsgálta. Modelltréning és zsarolóvírus-futtatás nem történt, korábbi mérési archívumot nem módosítottunk.

## Folyamatfelügyelet és naplózás

Egyszerre egy véges feladat futhat. Az API és az agent külön kezelt, hosszú életű szolgáltatás. A folyamatfelügyelet belső adatai és diagnosztikai fájljai megmaradnak, de az előzményeket és nyers kimenetet a felület nem listázza. A működéshez szükséges aktuális állapot és megszakítás továbbra is elérhető.

Windows alatt a saját parancsok folyamatfáját külön Job Object fogja össze, `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` beállítással. A megszakítás a saját objektum handle-jét használja, nem böngészőből kapott PID-et vagy folyamatnevet. A vezérlőből indított gyermekfolyamatok leállítása nem érinti a tesztben indított, azon kívüli folyamatot. A megoldás modern, beágyazott Job Objecteket támogató Windows környezetet igényel. Háttérfolyamat indításakor nem nyílik külön terminálablak.

| Hely | Tartalom |
| --- | --- |
| `logs/controller/jobs/<azonosító>.json` | Állapot, időpontok, PID, kilépési kód és hiba |
| `logs/controller/jobs/<azonosító>.log` | A folyamat összevont standard kimenete és hibakimenete |
| `artifacts/controller_runs/<azonosító>/` | A kísérleti jelöltek összevetésének riportja, predikciói és jelöltje |
| `logs/runs/<azonosító>_cluster_model_comparison/` | A három v2 modell sorozatklaszteres mérése, a felosztás és a csoportonkénti döntések |
| `artifacts/controller_model_backups/<azonosító>/` | A tanítás előtt mentett modell és metaadatai |
| `logs/controller/exports/<azonosító>/` | A kiválasztott mérésből előállított HTML-riport vagy jelentéscsomag |

A riportok szöveges előnézete 300 kB-ig olvasható. A katalógus a dokumentáció és a modellriportok mellett legfeljebb 3000 további legfrissebb riportfájlt jelenít meg. A technikai naplókat, futtatási előzményeket, nagy bináris modellfájlokat és fordítási segédállományokat nem listázza.

## Adatok és mérési jelentés

A **Riportok** oldalon a dashboard és a jelentés elkészítése közben a felület az exportgombok mellett mutatja a feladat állapotát. A lista a művelet végén automatikusan frissül. Az **Összes** nézet a legutóbb módosult exportot a régebbi dokumentumok előtt mutatja. Egy exporton belül a dashboardot és az összefoglalót a mellékletek követik. A keresés és a típus szerinti szűrés az első 50 sor kiválasztása előtt történik.

A SILRAD-adatböngésző az `event.code`, `ProcessGuid`, `ProcessId`, `class` mezőket mutatja, az eredeti CSV-sorszámmal együtt. Az azonosítókat szövegként kezeli: nem kerekíti a kódolt értékeket. A címke a datasetből származik, a sor egy esemény. Nem lehet a sorok számát kártevőminták vagy támadások számaként értelmezni.

A predikciós táblázat külön szűrhető végső tesztre és külső keresztvalidációra, valamint referenciára és kiválasztott jelöltre. Így például a sorozatklaszteres kísérlet `partition=test`, `method=selected`, `outcome=fn` szűrése 62 elmulasztott csoportot ad. A szűrés és lapozás a kiszolgálón történik; egyszerre legfeljebb 100 sor kérhető le, a felület 50-et mutat.

A **Modellértékelések** nézetben a mérés határozza meg az összehasonlítás alapját. A GUID szerinti mérésben a Random Forest találati aránya 37,88% volt. A sorozatklaszteres felosztásban ugyanennek az osztályozónak az eredménye 7,69%. A 4,62%-os érték a tízjelöltes kísérlet `v2_cluster` változatához tartozik. Az **Elutasítva** jelzés azt mutatja, hogy a jelölt nem teljesítette az előre meghatározott elfogadási feltételeket.

## Helyi hozzáférési határ

A vezérlő kizárólag a `127.0.0.1` címen figyel; nincs távoli közzététel. Host-ellenőrzés, azonos eredetű kérések és véletlen munkamenettoken védi az állapotot módosító végpontokat. A böngésző nem adhat meg parancssort, tetszőleges argumentumot vagy leállítandó PID-et. A fájlok csak a projekt meghatározott riport- és adatkönyvtáraiból, katalógusazonosítóval érhetők el; a projekten kívülre mutató feloldott útvonalakat elutasítja.

A fő UI külső szkriptet nem tölt be. A HTML dashboard külön böngészőlapon, `noopener,noreferrer` beállítással nyílik meg. A válasz CSP-je továbbra is sandboxot ír elő azonos eredetű hozzáférés nélkül, így a riport nem fér hozzá a vezérlő munkamenetéhez. Ez helyi, egyfelhasználós kutatási eszköz; nincs többfelhasználós jogosultságkezelés.

## A dashboard elrendezése

A dashboard a tesztesetek eredményével indul. A Sysmon-lefedettséget, a modell döntéseit és a folyamatablakos értékelést külön mutatja. A két részlettáblázat megnyitható, a folyamatokat a fájlnév azonosítja. Az oszlopfejlécek, döntések és számértékek egy sorban maradnak. Keskeny kijelzőn a táblázat vízszintesen görgethető. A fájlműveleti modell összehasonlítása akkor jelenik meg, ha a modell adott pontszámot a mérésben.

Az ellenőrzés forrása a `8e8523ba` azonosítójú DemoSafe mérés. A 36 jellemzős modell 2657 engedélyező döntést rögzített. A folyamatablakos értékelés 90 ablakból 13 figyelmeztetést és egy blokkolási jelzést adott. A profil próbaüzemben futott, így végrehajtott beavatkozásból nulla szerepel a riportban. A HTML az archivált mérés adataiból ismét előállítható.

## Mérési exportok forráshatára

A `measurement_export_scope.ps1` közös ellenőrzőt használja a dashboard és a riportcsomag exportálója. A kiválasztott könyvtár saját `run_metadata.json` fájljából veszi a mérésazonosítót, profilt és a mérés UTC időhatárait. Hiányzó azonosító vagy érvényes befejezési idő nélkül az export hibával megáll; exportáláskor nem hoz létre mérési metaadatot. A megadott másik mérésazonosítót elutasítja.

A riport saját mérésazonosítója, valamint a beágyazott rekordok azonosítói, profiljai, eseményidőpontjai és aggregációs ablakai is ellenőrzöttek. Idegen rekord esetén az egész riport kimarad: a korábban összesített számlálókból nem lehet megbízhatóan kivonni egyes idegen sorokat. A méréshez kifejezetten kötött összefoglaló készülhet a mérés befejezése után; ez nem teszi elfogadhatóvá a mérésen kívüli eseményidőket. Az időzónaeltolásokat és a másodperc tört részét is megőrzi az ellenőrzés, beleértve a PowerShell 7.5 által már `DateTime` értékként visszaadott ISO időpontokat.

Az azonosító nélküli fájlok közül csak a health állapotkép, a Sysmon-készültségi állapotkép és a futás közbeni File Activity összehasonlító riport fogadható el a mérés időhatárain belüli időbélyeg alapján. Szimulátorfájlnál a metaadatban felsorolt saját forgatókönyv-azonosító és megfelelő időbélyeg szükséges. A fájl helye és módosítási ideje önmagában nem bizonyítja, hogy melyik méréshez tartozik. A méréshez nem kötött modellértékelések ezért az archívumba másolva is kimaradnak.

Nincs pótlás a közös `logs`, `ml-python/reports`, `ml-python/models` könyvtárakból vagy az élő JSONL naplókból. Hiányzó riportból nem keletkezik nullás összesítés. A dashboard csak az elfogadott riportokhoz tartozó szakaszokat jeleníti meg. Az állapotkép korát az adott mérés befejezéséhez viszonyítja.

Az export mellé `export_manifest.json` kerül a forrással, időhatárokkal, az elfogadott JSON fájlok SHA-256 lenyomatával és a kihagyott riportok indokával. A csomag az ellenőrzéskor beolvasott bájtokat másolja, így egy közben felülírt élő riport nem cserélheti ki az ellenőrzött tartalmat. Az ellenőrzött adatokból külön dashboard és összefoglaló készül. A forrástól különböző csomagkönyvtárnak üresnek kell lennie, hogy korábbi exportok fájljai ne maradhassanak benne. A mérési forrásfájlokat a dashboard-export és a külön könyvtárba írt csomag nem módosítja.

Az `IsolatedLabEnforced` profil egyik mérésében az aggregációs ablakok kezdete (`window_start`) az UTC-eltolás figyelembevételével közel két órával megelőzte a mérés kezdetét. Az exportáló ilyen eltérés esetén az egész érintett riportot kihagyja. A forrás időzónáját nem módosítja.

## Elérhető mérési módok

A **Mérések** oldalon a **Mérési mód** határozza meg, mely profilok és beállítások választhatók.

| Mérési mód | Profilok | Módhoz tartozó beállítások |
| --- | --- | --- |
| Biztonságos tesztcsomag | DemoSafe, QuietMonitoring, Research, IsolatedLabObserveOnly, SilradProcessEvents | Ismétlésszám |
| Holdout-adatok gyűjtése | DemoSafe | Ismétlésszám |
| Mentett holdout értékelése | Offline, File Activity | Befejezett gyűjtés kiválasztása |
| SILRAD esemény-visszajátszás | SilradProcessEvents | Modell és tesztcsoport vagy a teljes teszthalmaz |
| SILRAD modellek összehasonlítása | Offline, mindhárom v2 modell | Közös teszthalmaz |
| SILRAD modellek – sorozatklaszteres összehasonlítás | Offline, három modell ideiglenes tanítása | Elkülönített teljes eseménysorok, közös kalibrációs szabály |
| Holdout gyűjtése és értékelése | DemoSafe | Ismétlésszám |
| Tesztfolyamat leállítása | ControlledTerminationDemo | Csak a kontrollált tesztforgatókönyv |
| Kontrollált titkosítás megállítása | ControlledEncryptionDemo | Műveletek közti késleltetés |
| Haladó szimuláció | ControlledEncryptionDemo, IsolatedLabObserveOnly, IsolatedLabEnforced, SilradProcessEvents, SilradProcessEventsEnforced | Késleltetés, fájlszám |
| Időzített megfigyelés | Mind a kilenc profil | Megfigyelés időtartama |

Minden módban megadható a mérés neve. A kész HTML külön lapon nyílik meg. Mindkét modell-összehasonlítás és a mentett holdout értékelése az API, az agent és a Sysmon nélkül fut. Ezekhez és a visszajátszáshoz automatikusan készül riportcsomag. Élő méréseknél választható a Sysmon ellenőrzése és a riportcsomag készítése. Az ismétlésszám 1–20, a műveleti késleltetés 0–1000 ms, a haladó szimuláció fájlszáma 10–1000, a megfigyelés hossza 1–3600 mp, az indulási időkorlát 10–300 mp lehet. Ezeket a szerver is ellenőrzi. A folyamatleállítást engedélyező profil indítása kifejezett megerősítést igényel. A választás önmagában nem változtatja meg a fő agent profilját.

Az agentet használó méréseknél a vezérlő külön `artifacts/controller_measurements/<azonosító>` munkakönyvtárba másolja a szükséges forrásokat, profilokat, sémákat és modellfájlokat. A mérés ehhez a másolathoz fordítja az agentet. A naplóútvonalak a saját munkakönyvtárra mutatnak, és a kiválasztott profilt csak ebben a másolatban állítja be. A fő `appsettings.json`, az aktív modellek és a meglévő mérési naplók változatlanok. A munkakönyvtár megmarad, tehát a modellmásolatok és fordítási termékek külön lemezterületet foglalnak.

A futtató a kontrollált mérésben nem vehet át korábban indított agentet. Ha a folyamatellenőrzés nem végezhető el, az indítás megáll. A vezérlő saját agentjét mindkét üzemmódban előbb le kell állítani a felületen. A mérés használhatja a megfelelő modellt kiszolgáló, már futó API-t. A v2 modellnél a futtató a reprezentációt és a modell SHA-256 lenyomatát is összeveti. Ha nincs API, a mérési feladat elindít egy saját példányt, és a végén leállítja. Külső API-t nem állít le és foglalt portot nem vesz át. A mérés által használt, vezérlőből indított API leállítását a szerver a mérés végéig tiltja.

A projekten belüli mérési fájlzár megakadályozza, hogy két vezérlőpéldány egy időben használja a tesztkörnyezetet. Az agent és az API a feladat saját Windows Job Object folyamatfájába tartozik, ha a mérés indította őket. Leállításkor a folyamatfa lezárása után kerülnek az elkészült adatok a `logs/runs/<measurement_id>` archívumba. A korábbi archívum felülírása tiltott. A megszakadt futás `cancelled`, a hibás futás `failed` állapotot kap, és a hozzá esetleg korábban elkészült sikeres HTML kimarad. A futás előtt használt konfigurációt nem kell visszaállítani, mert a mérés nem módosította azt.

A `controller_measurement.json` rögzíti a módot, a profilt, a modellsémát, a paramétereket és az esetleg használt modellfájl lenyomatát. A `model_training_performed` a sorozatklaszteres összehasonlításban igaz. Az ideiglenes modellek beállításait és a bemenetek lenyomatait a `model_comparison_report.json` tartalmazza. Az agentes SILRAD v2 riport külön dolgozza fel a 188 jellemzőhöz tartozó `SILRAD_PROCESS_EVENT_DECISION` rekordokat. Az el nem érhető modellpredikciók külön számlálót kapnak. A saját agent az export előtt leáll, így a riportkészítés alatt további eseményeket már nem írhat az export forrásába.

A mentett holdout kiválasztása katalógusazonosítóval történik. Az ellenőrzés a CSV minden sorának forgatókönyv-azonosítóját és időbélyegét összeveti a kiválasztott befejezett mérés metaadataival. Idegen sor vagy az indítás óta megváltozott CSV esetén az értékelés megáll. A forrás és a CSV lenyomata a származási adatok része. A szükséges File Activity modellfájlok hiányát a felület jelzi. Az értékelés nem indít tanítást. Az értékelés nem állít igazolt elkülönítést a tanítóadatokhoz tartozó referencia hiányában.

A DemoSafe forgatókönyvteszt szimulált fájlműveleteket vizsgál `DryRun=true` válaszkezeléssel; ennek eredménye nem azonos a SILRAD folyamatmodell elkülönített tesztcsoportjain mért felismerési eredménnyel. A 36 mezős modell, a helyi File Activity modell és a SILRAD v2 folyamatmodell eredményei külön kezelendők. A szimulátor által gyűjtött holdout nem kerül a SILRAD-modell tanítóadatai közé. Az indítás itt működéspróbát vagy értékelést végez; valódi zsarolóvírust és modelltréninget nem futtat.

## Eseményfeldolgozás és a mérés lezárása

A `55f82840` azonosítójú DemoSafe tesztcsomagban 33 alkalommal túlcsordult a fájlfigyelő puffere. A naplóírási ütközés, a feldolgozási lemaradás és az idő előtt mentett összesítés miatt a mérés adatgyűjtése hiányos.

A fájlfigyelő időbélyeggel együtt sorba helyezi az eseményt. A natív puffer mérete 64 KiB. A feldolgozási sor legfeljebb 65 536 eseményt tárol, ezeket külön fogyasztó dolgozza fel. A Sysmon-figyelő minden profilban korlátos sort használ. A sorozatmodell egy fogyasztóval őrzi meg a sorrendet, a 36 mezős modell korlátos párhuzamossággal dolgozik. A sor telítődése, a natív túlcsordulás és a túl nagy feldolgozási késés tartós hibajelzést kap.

A JSON-naplóíró soros, kötegelt kiírást használ. A `FlushAsync` megvárja az addig átvett bejegyzések tartós kiírását. A parancssori szimulátor az indítási és befejezési jelölőit külön `simulator_events.jsonl` fájlba írja, így nem versenyez az agenttel ugyanazért a fájlért. A riportolvasó a külön jelölőfájlt és a közös naplóformátumú archívumot is kezeli.

A mérési agent helyi leállítási kérést kap. A `MeasurementShutdownService` leállítja a termelőket, megvárja a fájl- és Sysmon-sorok fogyasztóit, lezárja a még nyitott értékelési ablakokat, kiüríti a naplóírót, elkészíti a végső riportokat, majd `measurement_shutdown.json` visszaigazolást ír. A PowerShell-futtató ezt és a folyamat kilépését is megvárja. A visszaigazolásban a `drain_completed`, a `data_quality`, a forrásonkénti számlálók, a függő munka és a hibák szerepelnek. Visszaigazolás nélküli kényszerleállítás esetén az adatgyűjtés teljessége nem igazolható.

A `data_quality=complete` az adatgyűjtés és feldolgozás lezárását jelöli, nem a felismerés sikerét. Hibás vagy túlcsordult adatfolyam esetén a health állapot is romlik. A dashboard külön mutatja a gyűjtés teljességét és a korábban rögzített függőségi állapotot. Döntések nélküli forgatókönyv eredménye `inconclusive`, nem sikeres engedélyezés és nem egyszerűen téves negatív. A hiányzó riasztási jellemzők `n/a` értéket kapnak. A modell predikciós és válaszrekordja nem számít kétszer; a PowerShell SafeWorker-szűrés logikai predikátumai is javultak.

A mérési metaadatok és kontextus az export előtt véglegesednek. A tesztcsomag a központi futtatóból nem készít köztes HTML-t; a végső export után nem módosul az időtartam vagy a lezárási idő. A mérésből indított Sysmon-készültségi ellenőrzés a mérés időhatárait használja, az önálló környezeti ellenőrzés továbbra is időablakos minta. A táblázatok saját panelen belül görgethetők: 390 képpontos nézetben a teljes dokumentum nem csúszik ki vízszintesen.

A `--rebuild-reports <forrás> <célkönyvtár>` agentparancs megőrzött naplókból számolja ki a riportokat megfigyelés, modellhívás és szimulátor nélkül. Csak üres célkönyvtárat fogad el. A **Riportok** alatt a `55f82840_corrected/dashboard.html` szövegre szűrve található meg a DemoSafe mérésből készült jelentés. A jelentés hat esetéből három sikeres, egy sikertelen, kettő nem értékelhető. A döntés nélküli esetek arányai és valószínűségei `null` értéket kapnak. Az elveszett események a naplóból nem állíthatók vissza. A forrásfájlok lenyomata a művelet előtt és után egyezett.

Az ellenőrzés része volt 3000 tényleges tesztfájl létrehozása és az összes létrehozási esemény megőrzésének vizsgálata, 10 000 soros kötegelt naplóírás, valamint az agent külön folyamatként indítása 600 fájllal és hat forgatókönyvjelölővel. A valódi agent visszaigazolta a sorürítést és mind a hat esetet kiírta a végső riportba. Külön PowerShell–agent–export próba 500 ártalmatlan projektfájllal, explicit Mock pontozóval, szimulátor nélkül `drained` állapotot és egyező exportlenyomatokat adott. A Windows folyamatellenőrzése miatt ezt a próbát a sandboxon kívül kellett futtatni. Ezek feldolgozási és lezárási próbák; nem igazolnak valós zsarolóvírus elleni hatékonyságot.

## A teljes tesztcsomag ellenőrzése

A **Műveletek → Ellenőrzés → Teljes C#-tesztcsomag** a teljes tesztprojektet futtatja, név- és kategóriaszűrő nélkül. Az **Agenttesztek** a gyors, szimulátor nélküli ellenőrzést indítja. A teljes tesztcsomag a SafeSimulatort és a SafeWorkert is lefordítja. Az MSBuild egy munkafolyamatot használ, így a fordítás korlátozott Windows-környezetben is megismételhető.

Az első teljes futás 247 esetéből 224 sikerült és 23 hibát jelzett. A hibák megoszlását a tesztfuttató TRX-eredménye alapján határoztuk meg.

| Terület | Korábbi hibák | Ellenőrzött viselkedés |
| --- | ---: | --- |
| Riportok | 11 | A PowerShell 7 külön archívumból készít HTML-t és riportcsomagot. A látható mérési idő helyi idő, az export időpontja az exportjegyzékben UTC-alapú. A másolt JSON-fájl bájtonként egyezik az eredetivel. |
| Szimulátor | 6 | Minden eset saját ideiglenes mappát használ. A jelölőfájl hiánya megakadályozza a műveletet. A visszaállítási próba öt saját tesztfájllal dolgozik. |
| Folyamatellenőrzés | 1 | Érvényes tesztkönyvtár és jelölőfájl mellett is elutasítja a hibás helyen lévő SafeWorker elérési útját. |
| REST-pontozás és Sysmon-napló | 2 | Az API kiesésekor a döntési forrás `SILRAD_REST_UNAVAILABLE`. Az ML-valószínűség üres, a betöltött modell és a szimulált pontozó jelzője egyaránt hamis. |
| DryRun | 1 | A `REST_SYSMON` forrásnál a tervezett művelet folyamatra vonatkozik. A napló rögzíti, hogy nem történt beavatkozási kísérlet. |
| Mérési szkript | 2 | Az ellenőrzés a beavatkozásra jogosult profilokat és az összesített döntés forrásának elsőbbségét vizsgálja a szkriptben. |

Négy teszteset az önálló HTML és a riportcsomag készítésénél is vizsgálja a hiányzó `run_metadata.json` elutasítását és a kevert adatok kizárását. A tesztkiértékelő a saját méréshez tartozó forgatókönyveket külön kiválogathatja. A már összesített, idegen sorokat tartalmazó riportot az exportáló teljes egészében kihagyja. A tesztek az `export_manifest.json` jegyzékben is ellenőrzik ezt a döntést.

A javítás után Debug és Release módban egyaránt 251 C#-teszt sikerült, kihagyott eset nélkül. A vezérlő teljes művelete ugyanezt az eredményt adta. A Python-ellenőrzésben 83 eset sikerült. Ezek szoftver- és integrációs tesztek. A SILRAD-modellek tanítóadatai, küszöbei és a folyamatleállítás engedélyezési feltételei változatlanok. A tesztekből valós támadások elleni felismerési arány nem számítható.

## Integrációs tesztek

A mérésindításhoz tartozó 11 teszt az összes engedélyezett mód–profil kombinációt, a típusokat és határértékeket, a HTTP-jogosultságot, az idegen paraméterek elutasítását, a külön munkakönyvtárat, a profil változatlanságát, a holdout bemeneti sorait és lenyomatát, a fájlzárat, a megszakítás utáni részadatmentést és a v2 döntési riport számlálóit, valamint az eseménymodellhez tartozó útvonal SafeWorker-szűrését és predikciószámlálását ellenőrzi. A PowerShell-indítás próbája a valódi futtató paraméterdeklarációját használja, de a törzsét elkülönített tesztfuttató helyettesíti; a paraméterek továbbításához ezért nem indul valódi szimulátor. A megszakításpróba saját várakozó tesztfolyamatot állít le.

A böngészős mérésindítási próba 8 mérési mód és 9 profil mezőit, a holdout-forrás szükségességét, a POST-kérés típusos paramétereit, a folyamatleállítás megerősítését és megszakítását, valamint a 390 px széles mobilnézetet ellenőrizte. A POST-kéréseket tesztválasz helyettesítette, így a próba nem végzett tényleges titkosítási vagy folyamatleállítási mérést. Az elkülönített, valódi forrásmásolatból a .NET agent 0 hibával és 0 figyelmeztetéssel lefordult. Az aktív v2 modell SHA-256 lenyomata változatlan: `88c64514c44b225fcb297b09d2d45d8cf9b21db74704d1676fbf76b59d1096c2`. Ebből nem következik az összes laborforgatókönyv teljes, valós környezetű futásának sikeressége; azt ebben a fejlesztési ellenőrzésben nem állítjuk.

További 8 teszt az exportálás valós PowerShell futtatásával vizsgálja a mérési adatok elkülönítését. Ezek más mérésből származó és elavult helyi riportot, globális pótlásra szánt fájlt, hibás beágyazott rekordot és időbélyeget, hiányzó mérési összesítést, hiányos metaadatot, nem üres csomagkönyvtárat, a csomag ismételt előállítását és a forrás változatlanságát ellenőrzik. A vezérlőhöz tartozó 18 teszt a HTTP-határokat, parancsargumentumok tiltását, az exportforrás katalógusazonosítóhoz kötését, CSV-szűrést, sandboxolt HTML-előnézetet, saját folyamatok felügyeletét, Unicode-naplózást, kilépési kódokat, a gyermekfolyamatok leállítását és a hibás tanítás utáni modell-visszaállítást ellenőrzi. Az indító tesztjei a meglévő példány megnyitását, a másik projekt és idegen szolgáltatás elutasítását, az átirányítás tiltását, valamint a socket kizárólagos lefoglalását is vizsgálják. A vezérlőből indított 43 célzott C#-teszt korábbi ellenőrzése szintén sikeres volt.

A böngészős próbában a **Riportok** nézetből megnyitott HTML külön lapon jelent meg. A `window.opener` értéke `null` volt, a CSP sandbox érvényben maradt. A kizárt alapmérések és a hibás aggregációs szakaszok nem szerepeltek a HTML-ben.

Böngészőben, headless Edge-dzsel ellenőrzött a nézetváltás, a mérési metrikák, a 62 FN-re szűrés és lapozás, az archivált dashboard megnyitása, a felületből indított tesztfutás, valamint az API és az agent indítása és leállítása. A mobilnézetben nem jelentkezett vízszintes oldal-túlcsordulás, a böngészős próbában nem volt JavaScript-futási hiba. A szolgáltatáspróba kizárólag megfigyelő agentet használt.

```powershell
.\ml-python\.venv\Scripts\python.exe -m unittest discover -s ml-python\src -p 'test_*.py' -v
```

A tesztek a **Műveletek → Python-tesztek** gombbal is indíthatók. A sikertelen tanítás utáni visszaállítást elkülönített tesztfájlokon vizsgáltuk.

A Sysmon ellenőrzésekor a parancs sikeres lefutása mellett is előfordulhat `insufficient` állapot, ha a felhasználó nem olvashatja az eseménynaplót. Adatböngészéshez és offline modellvizsgálathoz ez a naplóhozzáférés nem szükséges.

Implementáció: `controller_app.py` HTTP-réteg, `controller_launcher.py` ismételhető indítás és portfoglalás, `controller_identity.py` projektazonosság, `controller_jobs.py` folyamatfelügyelet és műveletjegyzék, `controller_windows.py` Windows Job Object, `controller_data.py` adat- és riportnézetek, `controller_static/` böngészős felület. Háttér: [Microsoft – Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects), [Starlette – TrustedHostMiddleware](https://www.starlette.io/middleware/#trustedhostmiddleware).

Az **Agenttesztek** a konfigurációs és riasztási teszteken túl a naplózást, a fájlfigyelést, a riportokat és a `PipelineReliabilityTests` terhelési és leállítási próbáit is futtatja.
