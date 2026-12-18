# Helyi mérések és SILRAD-visszajátszás

A vizsgálat 9 mérési módot és 9 profilt fedett le. A 25 mód–profil párosításhoz 27 futás tartozott.

A SILRAD v2 modell a visszajátszásban 66 címkézett rosszindulatú csoportból 25-re javasolt blokkolást, 127 jóindulatúból kettőre tévesen. A helyi tesztfolyamatok sikeres leállítását a fájlműveleti és az összesítő szabályok indították. A teljes gépre kiterjedő megfigyelésnél ezért indokolt kikapcsolva hagyni az automatikus folyamatleállítást.

Minden futás befejeződött. A két teljes gépes Enforced profil négy, csillaggal jelölt mérésénél a profil külön másolatában letiltottuk a beavatkozást. A teljes gépes leállítás hatása ezért ismeretlen. A másik 21 párosítás eredeti profilbeállításokkal futott. Két további mérésben külön visszajátszottunk egy rosszindulatú és egy jóindulatú csoportot. Valódi kártevőt nem futtattunk.

## Mi állította le a tesztfolyamatot?

A külön leállítási próbában a fájlrendszer eseményeit értékelő szabály állította le a SafeWorkert. A két beavatkozással futó titkosítási próbában a folyamat eseményeit időablakban összesítő szabály adta a leállítási döntést. Ezt a műveleti napló, a tesztfolyamat azonosítója és a szimulátor eredménye alapján ellenőriztük.

| Próba | Profil | Titkosítva | Helyreállítva | Leállítás | Idő az első fájltól |
|---|---|---|---|---|---|
| Kontrollált | ControlledEncryptionDemo | 14/100 | 14 | igen | 3,39 s |
| Haladó | ControlledEncryptionDemo | 14/100 | 14 | igen | 3,45 s |
| Haladó | IsolatedLabObserveOnly | 100/100 | 100 | letiltva | – |
| Haladó | IsolatedLabEnforced * | 100/100 | 100 | letiltva | – |
| Haladó | SilradProcessEvents | 100/100 | 100 | letiltva | – |
| Haladó | SilradProcessEventsEnforced * | 100/100 | 100 | letiltva | – |

Mindkét aktív titkosítási próbában 100-ból 86 tesztfájl maradt titkosítatlan. A kontrollált próba elérte a legfeljebb 15 fájlos célt. A beállított késleltetés 50 ms volt. Az időt az első fájl titkosításától a leállítás befejezéséig mértük.

A fenti hat próbában a szimulátor állította vissza az érintett 428 tesztfájlt. Mindegyik SHA-256 lenyomata egyezett a hozzá tartozó mentéssel. A helyreállítás a szimulátor mentéseire épült, ebből az agent önálló adatmentési képessége nem következik.

Az öt biztonságos csomag és a két holdout-gyűjtés külön munkakönyvtáraiban további 700 szintetikus tesztfájl maradt a hozzájuk tartozó mentésekkel. Ezek a forgatókönyvek nem futtatnak automatikus helyreállítást. Felhasználói dokumentumok nem voltak a teszt célkönyvtáraiban.

A haladó szimulációban az IsolatedLabObserveOnly a 13. fájl után, az IsolatedLabEnforced külön másolata a 12. fájl után javasolt először blokkolást. A beavatkozás mindkét esetben le volt tiltva. Ezeket a jelzéseket nem számoltuk sikeres leállításnak.

## SILRAD v2 a címkézett teszthalmazon

A fasttext-all-nofamily.csv állományból a mentett felosztás 193 tesztcsoportját játszottuk vissza, összesen 49 916 eseménnyel. A C# agent döntése mind a 6 169 ablakban egyezett az offline kiértékelés eredményével. Csoportonként a legmagasabb döntési szint számít. Az egyedi próbákat kihagytuk az összesített arányokból.

| Döntési szint | Küszöb | Felismert rosszindulatú | Kihagyott | Téves pozitív |
|---|---|---|---|---|
| Legalább figyelmeztetés | 0,6926 | 43/66 (65,15%) | 23 | 16/127 (12,60%) |
| Blokkolási javaslat | 0,7752 | 25/66 (37,88%) | 41 | 2/127 (1,57%) |

A 66 rosszindulatú csoportból 25 elérte a blokkolási szintet, további 18 csak figyelmeztetést kapott, 23 jelzés nélkül maradt. A 27 blokkolási javaslatból 25 volt helyes (92,59%). A külön visszajátszott T001 rosszindulatú csoport figyelmeztetést kapott, a jóindulatú T003 engedélyezést. A két téves blokkolás a T104 és a T168 csoporthoz tartozott.

A helyesen blokkolásra javasolt 25 csoportból 23 az első értékelési ponton, a 8. eseménynél, kettő a 16. eseménynél érte el a küszöböt. A két téves blokkolás is a 8. eseménynél jelentkezett. Az eseménysorszámokból nem számolható ki a leállításig eltelt idő vagy a megóvott fájlok száma.

A v2 az adatokat rétegzett felosztással 60% tanító-, 20% kalibrációs és 20% tesztadatra bontja. A véletlenmag értéke 42. Azonosító szerint különálló csoportoknak is lehet azonos eseménykód-sorozatuk. A 193 tesztcsoportból 93 esetben ugyanaz az eseménysorozat előfordult a tanító- vagy a kalibrációs részben is. Ezeket kizárva 14/43 rosszindulatú (32,56%) és 2/57 jóindulatú (3,51%) csoport érte el a blokkolási küszöböt. Ez utólagos részhalmazvizsgálat.

A T166 csoport egymaga 5 076 ablakot adott a 6 169-ből. Az ablakok számával súlyozott találati arányt ezért egyetlen hosszú folyamat erősen befolyásolná. A v2 modell adatlapja szerint az adatok a v1 értékelésében is szerepeltek. A visszajátszás az eredmény megismételhetőségét ellenőrzi.

## Helyi tesztek és háttérfolyamatok

A v2 biztonságos tesztcsomagjában és a két haladó v2 mérésben összesen 394 döntés vonatkozott a szimulátor és a tesztfolyamat eseményeire. Mind engedélyező volt. A 62 blokkolási javaslat más folyamatokra érkezett, ebből 45 a Windows Defenderre és 11 a saját agentre. A javaslatok ismétlődhetnek. A címkézetlen háttérforgalomból nem számítható megbízható téves pozitív arány.

| Profil | SILRAD-modell | Folyamatonkénti összesítés | Fájlszabályok |
|---|---|---|---|
| DemoSafe | 0 / 0 | 1 / 0 | 3 / 0 |
| QuietMonitoring | 0 / 0 | 3 / 3 | 3 / 0 |
| Research | 0 / 0 | 3 / 3 | 3 / 0 |
| IsolatedLabObserveOnly | 0 / 0 | 3 / 3 | – |
| SilradProcessEvents | 0 / 0 | – | – |

A számpárok bal oldalán a három gyanús tesztesetből blokkolásra javasolt esetek száma áll, jobb oldalán a három jóindulatúból tévesen blokkolásra javasoltaké. A vonás hiányzó döntési réteget jelöl. Minden forgatókönyv egyszer számított. A fájlszabályoknál a legvalószínűbb folyamatot a Sysmon folyamatindításával egyeztettük, így a hozzárendelés közvetett.

A DemoSafe, QuietMonitoring és Research profilok fájlszabályai mindhárom gyanús esetet eltalálták. A szerkesztés és a mentés figyelmeztetést kapott. A QuietMonitoring, Research és IsolatedLabObserveOnly összesítő szabálya mindhárom jóindulatú tesztre is blokkolást javasolt. A DemoSafe összesítése csak a kontrollált titkosításra jelzett blokkolást.

A v2 tesztcsomagban a tömeges írásra és az átnevezésre sikeres, a kontrollált titkosításra részleges eredményt írt az alapriport. A forgatókönyvekkel egy időben más programok is futottak. A szimulátor és a SafeWorker saját döntései alapján a modell a három gyanús esetből egyet sem jelzett. Mind a hat eset legnagyobb pontszáma 0,6525 volt. Ebből a hat maximumból egyetlen alacsonyabb küszöbbel sem választhatók szét a gyanús és a jóindulatú esetek.

A 36 mezős SILRAD-modell 25 511 helyi döntésének legmagasabb pontszáma 0,17. A profilok figyelmeztetési küszöbe 0,40. A teljes gépes és a mappára korlátozott profilok eltérő eseményhalmazokat figyelnek.

A DemoSafe csomag 2710 bemenetét a 36 mezős modell 39 999 soros tanítóállományával vetettük össze. 9 mező minden helyi értéke a tanítási tartományon kívül volt. A ProcessId például a tanításkor -0,277 és 0,271, helyben 836 és 25 508 közé esett. Az eredeti vektorizáló hiányában a kódolás egyezése nem igazolt. Az eltérés önmagában nem bizonyítja az alacsony pontszámok okát.

## Időzített megfigyelés

| Profil | Sysmon-esemény | ML-döntés | Figyelmeztetés | Blokkolási javaslat | Leállítás |
|---|---|---|---|---|---|
| DemoSafe | 37 | 37 | 0 | 0 | 0 |
| QuietMonitoring | 37 | 37 | 0 | 0 | 0 |
| Research | 24 | 24 | 0 | 0 | 0 |
| ControlledTerminationDemo | 1 | 1 | 0 | 0 | 0 |
| ControlledEncryptionDemo | 30 | 30 | 0 | 0 | 0 |
| IsolatedLabObserveOnly | 7 | 7 | 0 | 0 | 0 |
| IsolatedLabEnforced * | 28 | 28 | 0 | 0 | 0 |
| SilradProcessEvents | 53 | 3 | 1 | 2 | 0 |
| SilradProcessEventsEnforced * | 1 | 0 | 0 | 0 | 0 |

Mindegyik profilban 30 másodperc volt a megfigyelési idő. Az egyes időszakok háttérterhelése eltért. A SilradProcessEvents megfigyelése alatt a saját agentre egy figyelmeztetés és két blokkolási javaslat érkezett. Ezek pontozási eredmények. A folyamatleállítás további ellenőrzéseken múlik.

A 24. mérésben a SilradProcessEventsEnforced másolata egyetlen Sysmon-eseményt kapott. A v2 modell egy folyamathoz legalább nyolc eseményt igényel. Ez a próba az adatfogadást igazolja, felismerési eredménye nem értékelhető.

## Külön fájlműveleti modell

A két gyűjtésben egyenként 12 teszteset futott. Az első gyűjtés 35 ablakát a mentett értékelés változatlanul használta fel. A második gyűjtésben szintén 35 ablak keletkezett. Az adatok SHA-256 lenyomatát és a futásazonosítókat ellenőriztük. Az értékelés a külön fájlműveleti modellre vonatkozik, 0,50-es küszöb mellett.

| Értékelés | Felismert gyanús | Kihagyott | Téves pozitív |
|---|---|---|---|
| Mentett holdout | 5/13 (38,46%) | 8 | 0/22 (0,00%) |
| Második gyűjtés | 6/13 (46,15%) | 7 | 0/22 (0,00%) |
| Együtt | 11/26 (42,31%) | 15 | 0/44 (0,00%) |

A tömeges írásnál 6/6, átnevezésnél 5/8, kontrollált titkosításnál 0/12 volt a felismert gyanús ablakok aránya. Egy forgatókönyvhöz több, egymással összefüggő ablak tartozhat.

Ugyanezen ablakok közül a fájlszabályok 16/26 gyanúsra és 0/44 jóindulatúra javasoltak blokkolást. A jóindulatú ablakok közül 27 figyelmeztetést kapott. A mintaméret és az ablakok közötti függés miatt az éles tévesriasztási arány ebből nem becsülhető megbízhatóan.

A mentett modellel megismételtük mindkét holdout-értékelést. Mindkét hibamátrix egyezik az eredetivel. A helyi tanítási napló 20 és 26 mezős sorokat is tartalmaz. Az átfedésvizsgálat ezért a közös `run_id` oszlopból dolgozott. Az elérhető naplóban nem volt egyezés a két gyűjtés azonosítóival. Ez az ellenőrzés az eredeti tanítóhalmaz teljes összetételét nem igazolja.

## Az eltérő modellek eredményeinek értelmezése

| Modell | Egység | Felismert rosszindulatú | Kihagyott | Téves pozitív |
|---|---|---|---|---|
| 36 mező, 0,30 | esemény | 16726/19529 (85,65%) | 2803 | 2248/137312 (1,64%) |
| 36 mező, 0,60 | esemény | 9056/19529 (46,37%) | 10473 | 114/137312 (0,08%) |
| v1, blokkolás | folyamatcsoport | 7/297 (2,36%) | 290 | 0/449 (0,00%) |
| Klaszterezett kísérlet | folyamatcsoport | 3/65 (4,62%) | 62 | 0/125 (0,00%) |
| Kísérleti referencia | folyamatcsoport | 5/65 (7,69%) | 60 | 0/125 (0,00%) |

A 36 mezős modell tesztje 156 841 eseménysort használt. A 0,30 az offline beállítás, a 0,60 a helyi blokkolási küszöb. A v1 a közzétett tesztadatokban szereplő, tanításkor nem látott folyamatazonosítókat használja. A [sorozatklaszteres kísérlet](silrad_sequence_generalization.md) (`ce506f81`) az azonos sorozatokat már a felosztáskor együtt tartotta. A mentett eredményeket külön ellenőriztük. A különböző felosztások és értékelési egységek miatt ezek az arányok közvetlen rangsorolásra nem alkalmasak.

## Adatminőség és riporteltérések

Az alábbi megállapítások a mérések eredeti riportjaira vonatkoznak. A [mérési naplók ellenőrzése](silrad_modellosszehasonlitas.md#a-mérési-naplók-ellenőrzése) külön ismerteti a javított kiértékelés eredményeit. Az eredeti mérési fájlok változatlanok.

A 24 helyi mérés során az agent összesen 31 531 Sysmon-eseményt fogadott és dolgozott fel. A készültség 14 esetben teljes, 10 esetben részleges, 0 esetben elégtelen volt a mérés időtartama alatt látott eseménytípusok alapján. Az agent mind a 24 esetben kiürítette a feldolgozási sorokat. Az agent számlálói szerint egyetlen beérkezett esemény sem veszett el, és puffer-túlcsordulás sem történt. A készültség és a beérkezett adatok feldolgozása két külön mutató.

Az első v2 tesztcsomag időszakában mind a 211 darab 255-ös Sysmon-esemény a törölt fájlok archiválásának letiltását jelezte a könyvtár tulajdonosa miatt. A 211 darab 23-as törlési esemény elérhető volt. A gép beállításait változatlanul hagytuk.

A forgatókönyvek automatikus értékelése időtartományt használ, így a háttérfolyamatok döntéseit is beszámíthatja. Az összesítés a tesztfolyamatokat a munkakönyvtár, a Sysmon folyamatindítási esemény, a folyamat GUID-ja és a PID alapján különíti el. A helyi tesztcsomagban szereplő „sikeres” állapot önmagában nem igazolja a célfolyamat felismerését.

A 4. mérésben a SafeWorker leállítását a részletes műveleti napló a teszteset azonosítójával mentette. Az összesítő a fő mérés azonosítójával szűrt, így nulla leállítást mutatott. A tényleges leállítást a célfolyamat azonosítója, a művelet eredménye, a szimulátor és a kontrollált leállítás jelentése együtt igazolja.

A 3. és a 8. mérésnél a holdout eredményfájl elkészült a munkakönyvtárban, de a futtató kihagyta az archívumból. A mérésazonosító és a bemeneti CSV lenyomatának ellenőrzése után külön mellékletbe másoltuk mindkettőt (holdout_3.json és holdout_8.json).

Az exportjegyzékben kizárt egyes fájlok a mérési időhatár vagy a méréshez rendelés ellenőrzésén akadtak fenn. A részletes okokat az egyes mérések export_manifest.json fájlja tartalmazza.

| Kizárt fájl | Érintett mérések száma |
|---|---|
| controlled_encryption_restore_report.json | 1 |
| silrad_process_window_report.json | 2 |

A modellfájlok és a profilbeállítások SHA-256 lenyomata a teljes sorozat előtt és után egyezett. A szimulátor adatai kizárólag értékelésre szolgáltak, a modellek tanításához nem használtuk fel őket.

A CSV-fájlban az élő méréseknél a modell döntései és a tényleges leállítások külön oszlopokban szerepelnek. A TP, FP, TN és FN oszlopok a holdout-értékeléseknél fájlműveleti ablakokat, a SILRAD-visszajátszásnál folyamatcsoportokat számolnak. A TP helyes jelzést, az FP téves jelzést, a TN helyes engedélyezést, az FN kihagyott esetet jelent. Az egyedi visszajátszások ismétlések.

## Következtetés

A helyi tesztekben a fájlrendszeri és az összesítő szabályok indították a sikeres leállításokat. A SILRAD v2 a szimulátorra és a tesztfolyamatra vonatkozó 394 döntés mindegyikében engedélyezést adott. A modell háttérfolyamatokra is javasolt blokkolást. Az eredmények alapján teljes gépen a megfigyelő mód használata indokolt. Az [azonos teljes sorozatokat elkülönítő vizsgálat](silrad_modellosszehasonlitas.md#sorozatklaszteres-összehasonlítás) a három v2 osztályozót címkézett SILRAD-adatokon értékeli.

## A mérések jegyzéke

A sorszámok a mérési tervet követik. A csillagos profilok külön másolatban, kikapcsolt folyamatleállítással futottak. A [Riportok](http://127.0.0.1:8765/#reports) nézet **Fájlnév vagy útvonal** mezőjében keress a táblázat utolsó oszlopában szereplő azonosítóra. A HTML típusra szűrve a `logs/runs/` alatti `dashboard.html` az eredeti mérést, a `logs/controller/exports/` alatti fájl a külön készített exportot mutatja.

| # | Mérés | Profil | Adatgyűjtés | Leállítás | Azonosító |
|---|---|---|---|---|---|
| 25 | SILRAD · teljes | SilradProcessEvents | complete | 0 | `04bf5498` |
| 26 | SILRAD · T001 | SilradProcessEvents | complete | 0 | `20dad786` |
| 27 | SILRAD · T003 | SilradProcessEvents | complete | 0 | `4a5a768e` |
| 11 | Biztonságos tesztcsomag | DemoSafe | complete | 0 | `e9a08e15` |
| 13 | Biztonságos tesztcsomag | QuietMonitoring | complete | 0 | `40e02785` |
| 14 | Biztonságos tesztcsomag | Research | complete | 0 | `64b62733` |
| 12 | Biztonságos tesztcsomag | IsolatedLabObserveOnly | complete | 0 | `b564dd4c` |
| 1 | Biztonságos tesztcsomag | SilradProcessEvents | complete | 0 | `ea6d5469` |
| 2 | Holdout-adatok gyűjtése | DemoSafe | complete | 0 | `c7e8926f` |
| 3 | Mentett holdout értékelése | DemoSafe | complete | 0 | `2e74fa9c` |
| 8 | Holdout gyűjtése és értékelése | DemoSafe | complete | 0 | `0d7fa3b6` |
| 4 | Tesztfolyamat leállítása | ControlledTerminationDemo | complete | 1 | `a7e74010` |
| 5 | Kontrollált titkosítás megállítása | ControlledEncryptionDemo | complete | 1 | `c7df392e` |
| 9 | Haladó szimuláció | ControlledEncryptionDemo | complete | 1 | `8549bd63` |
| 10 | Haladó szimuláció | IsolatedLabObserveOnly | complete | 0 | `9baf9381` |
| 21 | Haladó szimuláció | IsolatedLabEnforced * | complete | 0 | `57eb0d62` |
| 6 | Haladó szimuláció | SilradProcessEvents | complete | 0 | `5d12db82` |
| 22 | Haladó szimuláció | SilradProcessEventsEnforced * | complete | 0 | `66d07881` |
| 15 | Időzített megfigyelés | DemoSafe | complete | 0 | `3fb14292` |
| 17 | Időzített megfigyelés | QuietMonitoring | complete | 0 | `fcec337f` |
| 18 | Időzített megfigyelés | Research | complete | 0 | `f63647b6` |
| 19 | Időzített megfigyelés | ControlledTerminationDemo | complete | 0 | `87e26269` |
| 20 | Időzített megfigyelés | ControlledEncryptionDemo | complete | 0 | `e86223a4` |
| 16 | Időzített megfigyelés | IsolatedLabObserveOnly | complete | 0 | `662501fe` |
| 23 | Időzített megfigyelés | IsolatedLabEnforced * | complete | 0 | `9f6a1c0d` |
| 7 | Időzített megfigyelés | SilradProcessEvents | complete | 0 | `a734d016` |
| 24 | Időzített megfigyelés | SilradProcessEventsEnforced * | complete | 0 | `76dda34d` |
