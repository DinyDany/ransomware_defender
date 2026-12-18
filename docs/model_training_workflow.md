# A SILRAD-modellek tanítása

## A v2 folyamatmodellek

A `SilradProcessEvents` profilhoz a Random Forest, az Extra Trees és a HistGradientBoosting választható. Mindhárom modell a SILRAD `fasttext-all-nofamily.csv` fájljában szereplő eseményekből tanul. A modellekhez tartozó beállításokat, a döntési küszöböket és a felosztásokat a [modell-összehasonlítás](silrad_modellosszehasonlitas.md) ismerteti.

A mentett modellek előállításához indítsd el a [helyi vezérlőt](local_controller.md), és állítsd le az agentet és az API-t. A **Műveletek** nézetben a tanítás sorrendje a következő.

1. Indítsd el a Random Forest v2 tanítását. Ezzel elkészül az alapértelmezett modell és az adatlapja.
2. Az **Extra Trees és HistGradientBoosting tanítása** a Random Foresthez tartozó felosztást használja a másik két modell tanításához.
3. A **Mérések → SILRAD modellek összehasonlítása** a három mentett modellt azonos tesztcsoportokon értékeli.

A modellfájlok az `ml-python/models/` könyvtárba kerülnek. A vezérlő a lecserélendő fájlokról biztonsági másolatot készít. A modell kiválasztása az **Áttekintés** oldalon, az API indítása előtt történik.

### Parancssori futtatás

A projekt gyökérkönyvtárából a két tanítás közvetlenül is elindítható. A modellfájlokat ezek a parancsok felülírhatják. A vezérlő biztonsági mentése csak a felületről indított tanításra vonatkozik.

```powershell
.\scripts\train_silrad_process_events.ps1
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\train_process_variants.py
```

A [jellemzőképzés és a modellválasztás leírása](silrad_process_event_optimization.md) tartalmazza a GUID szerinti felosztás részleteit.

### Elkülönített eseménysorok

A **Mérések → SILRAD modellek – sorozatklaszteres összehasonlítás** a három v2 osztályozót ideiglenesen tanítja és kalibrálja. A teljesen azonos eseménysorok ugyanabba a részhalmazba kerülnek.

A **Műveletek → Kísérleti jelöltek összevetése** [tíz jelöltet vizsgál](silrad_sequence_generalization.md) azonos elvek szerint elkülönített adatokon. A parancssori megfelelője a `scripts/compare_silrad_generalization.ps1`. A két vizsgálat változatlanul hagyja az API modellfájljait.

## A 36 mezős eseménymodell

Ez az eljárás eseményenként értékeli a SILRAD által közölt mezőket. Az eredeti fastText-vektorizáló hiányában az élő Sysmon-adatokból nem állítható elő igazoltan azonos bemenet. A mért eredmények értelmezésekor ezt a korlátot figyelembe kell venni.

A tanítóprogram alapértelmezésben a `fasttext-trainmodel.csv`, az értékelőprogram a `fasttext-testmodel.csv` fájlt olvassa a `SILRAD-dataset-SILRAD-1.0/` könyvtárból. A `class` oszlopban a 0 jóindulatú, az 1 rosszindulatú eseményt jelöl.

```powershell
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\train_model.py
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\evaluate_model.py
```

A tanításhoz a `--input` paraméterrel másik, azonos oszlopszerkezetű SILRAD CSV is megadható. A program az alábbi fájlokat menti az `ml-python/models/` könyvtárba.

| Fájl | Tartalom |
|---|---|
| `silrad_random_forest.joblib` | Betanított osztályozó |
| `silrad_preprocessor.joblib` | Az adatok előfeldolgozása |
| `silrad_feature_columns.json` | A jellemzők neve és sorrendje |
| `model_metadata.json` | Modellbeállítások és küszöbértékek |

Az értékelőprogram az accuracy, precision, recall és F1-score mutatókat, valamint a konfúziós mátrixot és az osztályonkénti eredményeket közli. Ha kiszámítható, a ROC-AUC értékét is megadja.

Az eseménymodellt használó C# agent az `appsettings.json` fájl `ModelFeatureColumnsPath` beállítása alapján tölti be a jellemzők listáját. A fájl cseréje után indítsd el ismét az agentet megfigyelő módban.

### Egyedi CSV értékelése

```powershell
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\predict_silrad_csv.py --input .\SILRAD-dataset-SILRAD-1.0\fasttext-testmodel.csv
```

A program az első 20 sor sorszámát, becsült osztályát, pontszámát, küszöbértékét és döntését írja ki.
