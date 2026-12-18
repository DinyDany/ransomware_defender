# Családspecifikus szabályok nélküli SILRAD-kísérlet

## Kutatási cél és adatkorlát

A kísérlet célja a felismerés javítása alacsony téves pozitív arány mellett. A modell kizárólag a kiadott SILRAD-adathalmaz eseménytípusaiból képzett jellemzőket kap. A fájlnév, a családnév, a folyamatnév, a GUID, a PID és a helyes címke nem modellbemenet. A vizsgálat nem igényelt helyi adatgyűjtést vagy kártevőfuttatást.

A forrás a `SILRAD-dataset-SILRAD-1.0/fasttext-all-nofamily.csv`. Ugyanezt az adatállományt más kísérletekben is felhasználtuk, ezért a mérés belső összehasonlítás. A családok és az eredeti futások azonosítói nem állíthatók vissza. A mérésből nem határozható meg az ismeretlen víruscsaládok felismerési aránya.

## Az ismétlődő sorozatok ellenőrzése

Az adatszűrés után megtartott 964 GUID-csoport 599 különböző teljes eseménykód-sorozatot tartalmaz. Összesen 498 csoport ismétlődő sorozathoz tartozik; 17 sorozat jóindulatú és rosszindulatú címkével egyaránt előfordul. Ez nem feltétlenül hibás címkézés: az eseménytípusokra szűkített leírás két eltérő programot is azonosnak mutathat.

A vegyes címkéjű sorozatokhoz összesen 37 rosszindulatú csoport tartozik. Ugyanabból a teljes eseménysorozatból, azonosító vagy más kiegészítő információ nélkül egy determinisztikus osztályozó azonos döntést ad. A teljes megtartott adathalmazon ezeknek a rosszindulatú csoportoknak a mindegyikét felismerni és az azonos jóindulatú sorozatokat kivétel nélkül elfogadni egyszerre nem lehetséges. Ez a konkrét bemeneti leírás információkorlátja, nem egy bizonyos modell bizonyított hibája.

A GUID szerinti felosztásban a 193 tesztcsoportból 86 teljes sorozata az illesztési részben is szerepelt. A GUID szerinti elkülönítés önmagában nem akadályozta meg a sorozatok ismétlődését. Az ott mért 37,88%-os találati arányból nem állapítható meg, hogyan teljesít a modell a tanításban nem szereplő eseménysorokon.

A csoportkulcs a teljes támogatott eseménykód-sorozat SHA-256 lenyomata. A lenyomat számításában sem címke, sem GUID nem szerepel. Az ellentétes címkéjű azonos sorozatokat megtartjuk, és egy részhalmazban tartjuk. Ez a felhasznált reprezentáció szerinti pontos egyezést kezeli, nem rekonstruálja az eredeti laborfuttatásokat vagy víruscsaládokat.

## Előre rögzített protokoll

A [kísérleti terv](../config/silrad_sequence_study_v3.json) a modellillesztés előtt rögzíti a jelölteket, a felosztást, a véletlenmagokat, a célfüggvényt és az elfogadási feltételt. A program a terv és a forrásadat ellenőrzőösszegét a modellillesztés előtt a riportba menti.

A `StratifiedGroupKFold` eljárás a címkék arányát közelítőleg megtartva öt részre osztja a sorozatklasztereket. A felosztás véletlenmagja a kísérleti terv `split_seed` mezőjében található. A 0. rész a teszté, az 1. a küszöbvalidációé, a maradék három az illesztésé. A tesztcsoportok eltérnek a GUID szerinti felosztás tesztcsoportjaitól.

| Részhalmaz | Jóindulatú | Rosszindulatú | Összes csoport | Különböző sorozat |
| --- | ---: | ---: | ---: | ---: |
| Illesztés és belső modellválasztás | 381 | 197 | 578 | 364 |
| Küszöbvalidáció | 129 | 67 | 196 | 121 |
| Végső értékelés | 125 | 65 | 190 | 114 |

Az illesztési rész további három külső ellenőrző részre oszlik. Minden külső részben a megmaradó adatból külön belső illesztési és küszöbvalidációs rész készül. A jelöltválasztás háromrészes, sorozatklaszterenként elkülönített belső keresztvalidációt használ. A külső ellenőrző rész sem a modell-, sem a küszöbválasztásban nem vesz részt.

A teljes illesztési részben ezután ugyanaz az előre rögzített keresés választja ki a végső jelöltet. A kiválasztás és időbélyege a végső küszöbvalidáció és a teszt pontszámainak számítása előtt riportba kerül. A küszöbvalidáció kizárólag a döntési küszöböket adja. A teszt eredménye nem befolyásolja a paraméterválasztást.

## Jellemzők, súlyozás és jelöltek

A v2 referencia változatlanul 188 jellemzővel, a legutóbbi legfeljebb 128 eseményből dolgozik. A kísérleti v3 séma 1198 jellemzője az alábbi csoportokba tartozik.

- a v2 összes jellemzője;
- a tíz támogatott eseménytípus összes lehetséges, egymást követő hármasának aránya, összesen 1000 mező;
- típusonként az utolsó előfordulás távolsága eseményszámban, a megfigyelt ablak hosszával normalizálva, összesen 10 mező.

A szókészlet a rögzített eseménytípusok Descartes-szorzata, ezért nem tesztadatból kiválasztott vagy egy adott kártevőre kézzel felvett mintákból áll. Az értékelés a nyolcadik eseménynél kezdődik, majd nyolc eseményenként ismétlődik. A jellemzők kizárólag az addig megfigyelt eseményeket használják. A CSV sorrendjére támaszkodunk; valódi időbélyegből származó sebességet vagy késést nem állítunk elő.

A tíz jelölt a rögzített v2 RandomForest referencia, a sorozatklasztereket súlyozó v2 RandomForest, további szabályozott és mélyebb RandomForest, ExtraTrees és HistGradientBoosting változat, valamint négy v3 RandomForest/ExtraTrees változat. A pontos paramétereket a verziózott kísérleti terv tartalmazza. A keresés nem választ víruscsalád, folyamatnév vagy egyes tesztpéldák alapján.

A referencia egyenlő összsúlyt ad a GUID-csoportoknak, és csoportszinten kiegyensúlyozza a két osztályt. A klaszterenként súlyozott változatok egyenlő összsúlyt adnak a teljes sorozatklasztereknek, majd szintén kiegyensúlyozzák az osztályok összsúlyát. Így egy sokszor ismétlődő sorozat nem dominálja automatikusan a tanítást. Minden súly kizárólag az adott illesztési részből készül.

## Célfüggvény és értelmezés

A fő cél a legnagyobb csoportszintű recall nulla empirikus téves pozitív találat mellett. Döntetlennél az average precision, majd a kisebb jellemzőszám dönt. Az alkalmatlan jelöltet nem helyettesítjük csendben másik küszöbbel: ha [0,1] közötti küszöbbel nem teljesíthető a nulla empirikus FP, a jelölt nem választható ki.

A csoportszintű pontszám továbbra is a csoport összes értékelt ablakának maximuma. A blokkolási küszöböt nulla, a figyelmeztetésit legfeljebb 10% empirikus validációs FP mellett választjuk. A külső ellenőrző részek mind külön küszöböt kapnak, és az összevont konfúziós mátrix a részenkénti bináris döntésekből készül.

Nulla validációs téves jelzés nem garancia nulla teszt- vagy éles téves jelzésre. A mintaszám kicsi, az azonos sorozatokhoz tartozó GUID-csoportok nem függetlenek. A riport csoportszintű Wilson-intervallumai ezért közelítő leírások, nem a klaszterfüggést kezelő általánosítási garanciák. A találat késői döntés is lehet: titkosításmegelőzést, megmentett fájlokat vagy AvosLocker-specifikus védelmet nem mérünk.

## Eredmények és modellhasználat

A kiválasztott jelölt a `v2_cluster`. A 188 jellemzővel dolgozó Random Forest 200 fát tartalmaz. Egy fa mélysége legfeljebb 10, egy levélhez legalább 3 minta tartozik. A súlyozás ellensúlyozza a teljes sorozatok ismétlődését. A hármas eseményminták a kiválasztási feltételek szerint nem javították az eredményt. A riport minden jelölt eredményét tartalmazza.

| Külső ellenőrző részek összesítése | TP / 197 | FP / 381 | Recall |
| --- | ---: | ---: | ---: |
| Rögzített referencia, részenként külön tanítva | 5 | 0 | 2,54% |
| Belső kereséssel kiválasztott módszer | 13 | 1 | 6,60% |

A külső részekben a kiválasztott konfiguráció eltérhet: ez a teljes modellválasztási eljárást ellenőrzi, nem ugyanannak a már kiválasztott végső modellnek három értékelése. A több találat egy további téves jelzéssel járt, ezért a „jobb felismerés több téves jelzés nélkül” feltétel itt nem teljesült.

| Végső, közös tesztrész | TP / 65 | FP / 125 | FN | Recall | ROC AUC |
| --- | ---: | ---: | ---: | ---: | ---: |
| Az illesztési részen tanított v2 referencia | 5 | 0 | 60 | 7,69% | 0,8337 |
| Kiválasztott `v2_cluster` | 3 | 0 | 62 | 4,62% | 0,8113 |

A külön kalibrált blokkolási küszöb a referenciánál `0.8803929323589763`, a jelöltnél `0.9129776707867682`. Mindkét modell ugyanazt az illesztési, küszöbvalidációs és tesztadatot kapta. A jelölt kiválasztásakor a végső küszöbvalidációs és tesztpontszámok még nem álltak rendelkezésre.

A végső teszten a jelölt rosszabb eredményt adott, így **nem igazolható javulás, és a kiválasztott jelölt nem váltotta fel az aktív modellt**. Az előre rögzített elfogadási feltétel mind a külső ellenőrző részek összesítésében, mind a végső összehasonlításban több valódi találatot követel meg a referencia módszernél, több téves jelzés nélkül; a végső jelölt teszt FP-je nulla kell legyen. A riport `promotion_gate_passed` értéke `false`.

A GUID szerinti mérés 37,88%-os eredménye közvetlenül nem vethető össze a 4,62%-kal vagy a 7,69%-kal. Eltér a felosztás egysége, a csoportok összetétele és a küszöbválasztás feltétele. A kísérlet e tényezők hatását nem választja szét. A három rögzített v2 osztályozó eredményeit ugyanezen a felosztáson a [modell-összehasonlítás](silrad_modellosszehasonlitas.md#sorozatklaszteres-összehasonlítás) közli.

A teljes, tízjelöltes belső és külső összehasonlítás a [gépi riportban](../ml-python/reports/silrad_process_events_generalization_v3.json), a döntések a [csoportonkénti predikciós CSV-ben](../ml-python/reports/silrad_process_events_generalization_v3_predictions.csv) találhatók. A helyi futás kiválasztott modellje a verziókövetésből kizárt `artifacts/silrad_sequence_study_v3_run1/selected.joblib` fájlban maradt meg. A kísérleti v3 jellemzőképzés nem került az élő agent protokolljába, mert a kiválasztott módszer v2 és az elfogadási feltételt sem teljesítette.

A végső teszt így a modell bevezethetőségének ellenőrzésére is szolgál. Ezt külön jelzi a riport (`test_used_for_promotion_gate=true`). Sikertelenség esetén a kísérleti eredmény megmarad, de nem írjuk felül az aktív modellt egy nem igazolt javulás kedvéért.

## Szoftverellenőrzés

A 21 célzott Python-teszt sikeres volt. A tesztek az azonos, akár eltérő címkéjű sorozatok elkülönítését, a jellemzők okságát, a hármas eseményarányokat, az eseménytávolságot, a küszöbválasztás helyességét és a részenként eltérő küszöbökkel történő összesítést vizsgálják. A C# agent és a futási profilok ebben a kísérletben nem változtak.

A mentett CSV-ből számított mind a négy konfúziós mátrix egyezik a riportban közölt értékekkel. A kísérleti modell ellenőrzőösszeggel védett betöltése után az inference útvonal közös jellemzőképzőjével mind a 190 tesztcsoport és 823 ablak pontszáma reprodukálható. Az aktív v2 modell SHA256-azonosítója továbbra is `88c64514c44b225fcb297b09d2d45d8cf9b21db74704d1676fbf76b59d1096c2`, megegyezik a v2 modell riportjában szereplővel. Valódi folyamatleállítást nem hajtottunk végre.

## Reprodukálás

```powershell
# Minden futás külön könyvtárat kap.
.\scripts\compare_silrad_generalization.ps1

# A mentett eredmények ellenőrzése a tanítás megismétlése nélkül
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\verify_process_event_study.py --run-dir artifacts\silrad_sequence_study_v3_run1

# Célzott szoftverellenőrzés
.\ml-python\.venv\Scripts\python.exe -m unittest discover -s ml-python\src -p 'test_process_event*.py' -v
```

A futás kimenete `report.json`, `predictions.csv` és `selected.joblib` a kiírt eredménykönyvtárban. A CSV csoportonként megadja a helyes címkét, a pontszámot, a döntési küszöböt, az előrejelzést, a sorozatlenyomatot, a módszert és a részhalmazt. A TP/FP/FN/TN számok ebből közvetlenül kiszámíthatók. A kiválasztott kísérleti modell mentése önmagában nem aktiválja azt az agentben.

Módszertani háttér: [scikit-learn – nested cross-validation](https://scikit-learn.org/stable/auto_examples/model_selection/plot_nested_cross_validation_iris.html). A belső modellválasztás eredményét nem szabad a keresés független teljesítménybecsléseként közölni.
