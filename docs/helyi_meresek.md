# Helyi tesztek és folyamatleállítás

A vizsgálat 8 mérési módot és 9 profilt fedett le, összesen 24 befejezett méréssel.

A kontrollált próbákban a rendszer leállította a kijelölt tesztfolyamatot. A SILRAD v2 a szimulátorhoz tartozó összes értékelésnél engedélyező döntést adott, miközben magára az agentre is javasolt blokkolást. Teljes gépen ezért a megfigyelő mód használata indokolt.

A mérési terv minden mód–profil párosítása egyszer szerepelt. Húsz mérés az eredeti beállításokkal készült. A csillaggal jelölt négy futásban az Enforced profilok külön másolatával, változatlan modellel és küszöbökkel, letiltott beavatkozással végeztük a vizsgálatot. A teljes gépre kiterjedő leállítás hatása így ismeretlen. A vizsgálat mentett modelleket használt, kártevőfuttatás nélkül.

## Mennyit sikerült megvédeni?

A tesztfolyamat külön leállítási próbájában a fájlműveleti szabály állította le a SafeWorkert. A két aktív titkosítási próbában az egy folyamat eseményeit összesítő szabály kezdeményezte a beavatkozást. Az önálló SILRAD-modell egyik leállítást sem váltotta ki.

| Próba | Profil | Titkosítva | Helyreállítva | Leállítás | Eltelt idő |
|---|---|---|---|---|---|
| Kontrollált | ControlledEncryptionDemo | 12/100 | 12 | igen | 2,97 s |
| Haladó | ControlledEncryptionDemo | 13/100 | 13 | igen | 3,26 s |
| Haladó | IsolatedLabObserveOnly | 100/100 | 100 | letiltva | – |
| Haladó | IsolatedLabEnforced * | 100/100 | 100 | letiltva | – |
| Haladó | SilradProcessEvents | 100/100 | 100 | letiltva | – |
| Haladó | SilradProcessEventsEnforced * | 100/100 | 100 | letiltva | – |

A két aktív próbában 88, illetve 87 fájl maradt titkosítatlan. A kontrollált próba elérte a 15 fájlos célt. Az eltelt időt az első fájl titkosításától a leállítás befejezéséig mértük. A dolgozófolyamat beállított késleltetése 50 ms volt.

Mind a hat próbában a szimulátor végezte a helyreállítást. A 425 érintett tesztfájl SHA-256 lenyomata egyezett a mentésével. Ez a tesztkörnyezet visszaállítását igazolja. A többi próba szintetikus fájljai az elkülönített munkakönyvtárakban maradhatnak.

## Melyik réteg ismerte fel a tesztet?

A biztonságos csomag három gyanús esetet tartalmazott (tömeges írás, átnevezés, titkosítás) és három jóindulatút (kis fájlművelet, szerkesztés, mentés). Egy eset rétegenként egyszer számított, ha az adott réteg legalább egy blokkolási javaslatot adott. A számpárok első tagja a jelzett gyanús esetek száma, a második a tévesen jelzett jóindulatúaké.

| Profil | SILRAD önállóan | Folyamatonkénti összesítés | Fájlszabályok |
|---|---|---|---|
| DemoSafe | 0 / 0 | 1 / 0 | 3 / 0 |
| QuietMonitoring | 0 / 0 | 3 / 3 | 3 / 0 |
| Research | 0 / 0 | 3 / 3 | 3 / 0 |
| IsolatedLabObserveOnly | 0 / 0 | 3 / 3 | – |
| SilradProcessEvents | 0 / 0 | – | – |

A vonás az adott döntési réteg hiányát jelöli. A DemoSafe, QuietMonitoring és Research fájlszabályai mindhárom gyanús esetre blokkolást javasoltak, szerkesztésre és mentésre figyelmeztettek. A fájlműveleteket a naplóban megnevezett legvalószínűbb folyamathoz rendeltük, a folyamatindítással egyeztetve. Ez közvetett hozzárendelés.

Az összesítő szabály három profilban minden jóindulatú esetre is blokkolást javasolt. A DemoSafe összesítése csak a titkosításra adott ilyen jelzést. Egyik biztonságos csomagban sem történt tényleges leállítás.

## A SILRAD-modellek helyi viselkedése

A v2 tesztfolyamataira összesen 394 döntés született. A biztonságos csomagban 168, a két haladó próbában egyenként 113. Mind engedélyező volt. A hat alapesetben azonos volt a legmagasabb pontszám (0,6525), a figyelmeztetési küszöb 0,6926, a blokkolási küszöb 0,7752. A küszöb egyszerű csökkentése ezeknél a maximumoknál a jóindulatú eseteket is érintené.

A három szimuláció során 63 blokkolási javaslat más folyamatokra érkezett. Ebből 45 a Windows Defenderre (MsMpEng.exe), 11 a saját agentre, 7 további programokra vonatkozott. Ezek ismétlődő döntések lehetnek. A háttérfolyamatokhoz nincs ellenőrzött címke, így ebből általános tévesriasztási arány nem számolható.

A kilenc időzített megfigyelés egyenként 30 másodpercig tartott. A v2 mindkét profilban figyelmeztetett a saját agentre, a SilradProcessEventsEnforced másolatában egy blokkolást is javasolt rá. A többi profilban a megfigyelés alatt nem volt blokkolási javaslat.

A 36 mezős modell 25 546 helyi döntésének legmagasabb pontszáma 0,17 volt, a figyelmeztetési küszöb 0,40. A DemoSafe csomag 2738 bemenetén kilenc mező minden esetben kívül esett a SILRAD tanítóadatok tartományán. A ProcessId például a tanítóadatokban −0,277 és 0,271 között volt, helyben 836 és 24 024 között. Az eltérő kódolás miatt az offline eredményekből önmagukban nem következtethetünk az élő megfigyelés pontosságára.

## Elkülönített fájlműveleti tesztadatok

A holdout a külön fájlműveleti modellt értékeli 0,50-es küszöbbel. Két gyűjtésben egyenként 12 szimulált eset futott. Az első gyűjtés 36 ablakát a mentett értékelés használta fel. Az azonos SHA-256 lenyomatú adatokat csak egyszer számoltuk. A második gyűjtés 35 ablakot adott.

| Értékelés | Felismert gyanús | Kihagyott gyanús | Téves pozitív |
|---|---|---|---|
| Mentett minta | 6/14 (42,86%) | 8 | 0/22 |
| Második gyűjtés | 5/14 (35,71%) | 9 | 0/21 |
| Együtt | 11/28 (39,29%) | 17 | 0/43 |

A modell a tömeges írás 7 ablakából 5-öt, az átnevezés 9 ablakából 6-ot, a titkosítás 12 ablakából egyet sem ismert fel. Ugyanazon adatokon a fájlszabályok 16/28 gyanús ablakra javasoltak blokkolást, ebből 10 titkosítás volt. A 43 jóindulatú ablakra 26 figyelmeztetést és nulla blokkolási javaslatot adtak.

A mentett modellel mindkét értékelést megismételtük. Az eredmények megegyeztek az eredeti számításokkal. Egy esethez több összefüggő ablak tartozhat. Az elérhető tanítási napló és a tesztadatok között nincs közös futásazonosító. Az eredeti tanítóhalmaz teljes összetétele nem ellenőrizhető. A kis mintán mért nulla téves pozitívból éles környezetre nem lehet garanciát adni.

## Külön ellenőrzés a SILRAD adathalmazon

| Modell és döntési szint | Egység | Felismert rosszindulatú | Téves pozitív |
|---|---|---|---|
| 36 mező, 0,30 | esemény | 16726/19529 (85,65%) | 2248/137312 (1,64%) |
| 36 mező, 0,60 | esemény | 9056/19529 (46,37%) | 114/137312 (0,08%) |
| v1, blokkolás | folyamatcsoport | 7/297 (2,36%) | 0/449 (0,00%) |
| v2, blokkolás | folyamatcsoport | 25/66 (37,88%) | 2/127 (1,57%) |
| v2, legalább figyelmeztetés | folyamatcsoport | 43/66 (65,15%) | 16/127 (12,60%) |

A 36 mezős modell 156 841 tesztsort értékelt. A 0,30 az offline ellenőrzés, a 0,60 a helyi blokkolási javaslat küszöbe. A v1 a közzétett tesztfelosztást használja a tanítóadatokban is előforduló folyamatazonosítók nélkül. A v2 az egyesített állomány rétegzett 60/20/20-as felosztását használja (tanítás, kalibráció, teszt, 42-es véletlenmag). Folyamatcsoportonként a legnagyobb ablakpontszám számít. Az eltérő felosztások miatt ez nem közvetlen modellverseny.

A v2 193 tesztcsoportjából 93 eseménykód-sorozata megegyezett egy tanítási vagy kalibrációs sorozattal. Az ismétlések utólagos kizárásával 14/43 rosszindulatú és 2/57 jóindulatú csoport érte el a blokkolási küszöböt. Ez érzékenységi vizsgálat ugyanazon tesztadatokon.

Ugyanezeken a SILRAD-adatokon a [sorozatklaszteres kísérlet](silrad_sequence_generalization.md) mentett `v2_cluster` modelljét is ellenőriztük (`ce506f81`). Ott az azonos teljes sorozatok már a felosztáskor egyben maradtak. A kísérleti modell 3/65, a hozzá tartozó referencia 5/65 rosszindulatú csoportot ismert fel, mindkettőnél 0/125 téves pozitív mellett. Az agentben használt v2 ettől különböző modell. A kísérlet nem indokol modellcserét.

## Az eredmények ellenőrzése

A 24 mérés során 31 583 Sysmon-eseményt rögzített az agent. A napló emelt jogosultsággal olvasható volt. A rövid megfigyeléseknél és a mentett értékelésnél több eseménytípus hiányzott a mintából, ezért a készültség részleges. A két holdout-gyűjtésnél a készültségi ellenőrzés elérte az 5000 eseményes mintahatárt.

A 10b0f831 végű mérés alatt 303 darab 255-ös Sysmon-hiba jelezte a törölt fájlok archiválásának letiltását a Sysmon könyvtár tulajdonosa miatt. A 23-as törlési események olvashatók voltak. A helyi beállítások változatlanok maradtak.

A leállítási naplók feldolgozatlan vagy eldobott eseményt nem jeleztek. Ez csak az agenthez beérkezett adatokra vonatkozik. A fájlfigyelő az elkülönített mappa mellett az alapértelmezett tesztmappát is figyelte, onnan nem került esemény a mintába. A 349 exportált fájl ellenőrzőösszege egyezett a jegyzékével. A modellek és az eredeti profilok lenyomata változatlan maradt.

### A beépített riportok értelmezése

A 88af66ee végű mérés automatikus értékelése a tömeges írást és az átnevezést sikeres felismerésként tünteti fel. Az időbeli egyezés más folyamatok döntéseit is bevonja. Az összesítés a tesztprogram elérési útját, a Sysmon folyamatindítását, a ProcessGuid és a PID értékét egyezteti. A két esetben így nem igazolható v2-es találat.

Az összes haladó próba sikeres minősítést kapott. Ez a szimuláció és a helyreállítás sikerét jelzi. A v2-es futásokban a 36 mezős modellhez készült SafeWorker-kimutatás üres maradt. A v2 döntéseit az eseménynaplóból ellenőriztük.

A 42792bd3 végű próbában az általános válaszriport nulla leállítást mutat. A művelet a belső teszteset azonosítójával szerepelt. A műveleti napló, a külön leállítási riport és a szimulátor ugyanazt a leállítást igazolta. A 0c52bd5f végű esetben a már befejezett folyamatra érkező ismételt kérés nem számít külön leállításnak.

A két holdout-értékelés eredményfájlja a mérés saját munkakönyvtárában megvan, az archívumból hiányzik. Az első gyűjtés összesítője 35 sort mutat, a végleges CSV 36-ot. Az értékeléshez a végleges fájlokat használtuk.

### A helyi mérések értelmezése

A tesztfolyamat leállítása és az események felismerése külön eredmény. A szimulátor helyreállítási próbájának sikere önmagában nem igazolja, hogy a modell még a fájlmódosítások előtt jelzett. A [folyamatokhoz rendelt döntések ellenőrzése](silrad_modellosszehasonlitas.md#a-mérési-naplók-ellenőrzése) bemutatja, hogyan különíthetők el a háttérfolyamatok jelzései. Ezek a próbák az AvosLocker vagy más valódi zsarolóvírus elleni hatékonyságot nem igazolják.

## A 24 mérés jegyzéke

A futások a `logs/runs/` könyvtárban az azonosító utolsó nyolc karakterével kereshetők. Az ML-oszlopok az összes folyamat modelljavaslatait mutatják. A leállítás oszlop csak igazolt beavatkozást tartalmaz. A csillag külön beállított DryRun módot jelöl.

| Sorszám | Mérés | Profil | ML figyelmeztetés | ML blokk | Leállítás | Azonosító |
|---|---|---|---|---|---|---|
| 1 | Biztonságos tesztcsomag | SilradProcessEvents | 139 | 25 | 0 | 88af66ee |
| 2 | Holdout-adatok gyűjtése | DemoSafe | 0 | 0 | 0 | 1972093d |
| 3 | Mentett holdout értékelése | DemoSafe | 0 | 0 | 0 | 54136651 |
| 4 | Tesztfolyamat leállítása | ControlledTerminationDemo | 0 | 0 | 1 | 42792bd3 |
| 5 | Kontrollált titkosítás megállítása | ControlledEncryptionDemo | 0 | 0 | 1 | caa7f097 |
| 6 | Haladó szimuláció | SilradProcessEvents | 63 | 17 | 0 | 10b0f831 |
| 7 | Időzített megfigyelés | SilradProcessEvents | 1 | 0 | 0 | b3773af5 |
| 8 | Holdout gyűjtése és értékelése | DemoSafe | 0 | 0 | 0 | dca49fdb |
| 9 | Haladó szimuláció | ControlledEncryptionDemo | 0 | 0 | 1 | 0c52bd5f |
| 10 | Haladó szimuláció | IsolatedLabObserveOnly | 0 | 0 | 0 | 422a8d79 |
| 11 | Biztonságos tesztcsomag | DemoSafe | 0 | 0 | 0 | cc900a0c |
| 12 | Biztonságos tesztcsomag | IsolatedLabObserveOnly | 0 | 0 | 0 | 97a67d81 |
| 13 | Biztonságos tesztcsomag | QuietMonitoring | 0 | 0 | 0 | 0ec715c4 |
| 14 | Biztonságos tesztcsomag | Research | 0 | 0 | 0 | 0b82b6fd |
| 15 | Időzített megfigyelés | DemoSafe | 0 | 0 | 0 | e17200f4 |
| 16 | Időzített megfigyelés | IsolatedLabObserveOnly | 0 | 0 | 0 | 3ff3c912 |
| 17 | Időzített megfigyelés | QuietMonitoring | 0 | 0 | 0 | cdef9386 |
| 18 | Időzített megfigyelés | Research | 0 | 0 | 0 | 1a4b36bb |
| 19 | Időzített megfigyelés | ControlledTerminationDemo | 0 | 0 | 0 | ef2de35e |
| 20 | Időzített megfigyelés | ControlledEncryptionDemo | 0 | 0 | 0 | 8c105157 |
| 21 | Haladó szimuláció | IsolatedLabEnforced * | 0 | 0 | 0 | 030a93df |
| 22 | Haladó szimuláció | SilradProcessEventsEnforced * | 63 | 21 | 0 | cba19bcc |
| 23 | Időzített megfigyelés | IsolatedLabEnforced * | 0 | 0 | 0 | 28e9afae |
| 24 | Időzített megfigyelés | SilradProcessEventsEnforced * | 1 | 1 | 0 | 78355488 |
