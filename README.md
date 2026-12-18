# Ransomware Defender

A Ransomware Defender Windows alatt futó kutatási prototípus. Azt vizsgálja, hogy a folyamatokhoz tartozó Sysmon-események sorrendjéből mennyire ismerhető fel a zsarolóvírusokra jellemző viselkedés. A folyamatmodellek kizárólag a SILRAD adathalmaz címkézett eseményeiből tanulnak. A tanításhoz és a modellek összehasonlításához nem kell kártevőt futtatni.

**Az agent alapértelmezésben megfigyelő módban működik.** A modell blokkolási javaslata és a folyamat tényleges leállítása külön esemény. A mérésekben a modellek számos rosszindulatú folyamatcsoportot kihagytak, és jóindulatú folyamatokra is adtak jelzést. A prototípus önálló végpontvédelemre nem alkalmas.

## Telepítés és indítás

Először az **offline összehasonlítást** érdemes lefuttatni. Ezzel az adatok betöltését, a tanítást és a riportkészítést is ellenőrizheted. Az alábbi lépéseket a választott feladattól függően végezd el.

| Cél | Szükséges lépések |
|---|---|
| Első mérés a mellékelt SILRAD-adatokon | [Telepítés az 1–4. lépések szerint](#1-eszközök-telepítése) → [Offline mérés](#első-mérés-a-silrad-adathalmazon) |
| Három mentett modell összevetése | Telepítés után **Mérések → SILRAD modellek összehasonlítása** a mellékelt v2 modellekkel |
| C# agent és Python API közös próbája | .NET 8, mentett v2 modell és [esemény-visszajátszás](#esemény-visszajátszás-sysmon-nélkül) |
| Élő megfigyelés és helyi szimuláció | .NET 8, a profilhoz tartozó modell, [Sysmon](#sysmon-telepítése-és-ellenőrzése) és [helyi mérés](#helyi-mérés-a-vezérlővel) |

### 1. Eszközök telepítése

Az útmutató 64 bites Windows 10-re és PowerShell 7-re készült. Internetkapcsolat kell a forrás, a telepítők és a Python- és NuGet-csomagok letöltéséhez. A vezérlő helyben fut, külön adatbázis, Node.js és felhőszolgáltatás nélkül.

Friss Windows-telepítésen az alábbi parancsokat a beépített PowerShellben is kiadhatod. A már telepített eszközök sorait hagyd ki. A .NET SDK a C#-os lépésekhez kell.

```powershell
winget install --id Git.Git --exact --source winget
winget install --id Microsoft.PowerShell --exact --source winget
winget install --id Python.Python.3.13 --exact --source winget
winget install --id Microsoft.DotNet.SDK.8 --exact --source winget
```

Ha nincs `winget`, használd a [Git](https://git-scm.com/install/windows), a [PowerShell 7](https://learn.microsoft.com/en-us/powershell/scripting/install/install-powershell-on-windows), a [Python 3.13](https://www.python.org/downloads/windows/) és a [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) hivatalos telepítőit. A Python telepítésekor engedélyezd a `py` indítót.

Nyiss **új PowerShell 7** ablakot. A következő parancsokkal ellenőrizd a verziókat.

```powershell
$PSVersionTable.PSVersion
git --version
py -3.13 --version
dotnet --list-sdks
dotnet --list-runtimes
```

A C# projektek célverziója `net8.0`. Újabb SDK-val is fordíthatsz, ha a futtatókörnyezetek között szerepel a `Microsoft.NETCore.App 8.0.x`. A Python-környezetet 3.13-as verzióval teszteltük.

### 2. A projekt és az adatok átvétele

Ha a futtatási ZIP-et használod, csomagold ki, majd nyisd meg a `README.md` könyvtárát PowerShellben. A Git telepítését és a klónozást ilyenkor kihagyhatod. Git használatakor egy új munkakönyvtárba klónozd a projektet.

```powershell
Set-Location $HOME
git clone https://github.com/DinyDany/ransomware_defender.git
Set-Location .\ransomware_defender
```

**A további parancsokat minden terminálban a projekt gyökeréből futtasd.** A fenti klónozás után ide a `Set-Location "$HOME\ransomware_defender"` paranccsal térhetsz vissza. Válassz rövid, írható elérési utat, mert a vezérlő a mérésekhez külön munkakönyvtárakat készít.

Ellenőrizd, hogy a vezérlőt, a sémákat és a tényleges CSV-ket tartalmazó verzió van-e nálad.

```powershell
$required = @(
    'scripts/start_controller.ps1', 'ml-python/run_controller.py',
    'ml-python/requirements-process-events.txt', 'ml-python/src/controller_app.py',
    'ml-python/src/controller_static/index.html', 'ml-python/src/controller_measurements.py',
    'config/silrad_process_events_v2.json', 'config/silrad_sequence_study_v3.json',
    'agent-csharp/RansomwareDefense.sln', 'config/MeasurementTestDirectory.cs',
    'tests/fixtures/silrad_process_sequence.json'
)
foreach ($file in $required) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Hiányzó fájl: $file" }
}
foreach ($csv in 'fasttext-all-nofamily.csv', 'fasttext-trainmodel.csv', 'fasttext-testmodel.csv') {
    $file = Get-Item -LiteralPath ".\SILRAD-dataset-SILRAD-1.0\$csv" -ErrorAction Stop
    if ($file.Length -lt 1MB) { throw "Hiányos adatfájl: $csv" }
    $file | Select-Object Name, Length
}
```

A v2 tanításhoz és az első méréshez a `fasttext-all-nofamily.csv` kell. A másik két CSV a korábbi, 36 mezős modellhez tartozik. A [mellékelt SILRAD-adatok](SILRAD-dataset-SILRAD-1.0/) külön letöltés vagy kicsomagolás nélkül használhatók.

Mindkét változat tartalmazza a [betanított modelleket és metaadataikat](ml-python/models/), a szimulátort és a teszteket. Az új gépen a Python-környezetet és a .NET-csomagokat a 3. lépés szerint állítsd be. A korábbi mérési naplók a futtatáshoz nem szükségesek.


### 3. Függőségek és fordítás

Hozd létre a Python-környezetet a vezérlő által keresett helyen. A parancsok közvetlenül a virtuális környezet Pythonját használják, így aktiválásra nincs szükség.

```powershell
py -3.13 -m venv .\ml-python\.venv
.\ml-python\.venv\Scripts\python.exe -m pip install -r .\ml-python\requirements-process-events.txt
.\ml-python\.venv\Scripts\python.exe -m pip check
New-Item -ItemType Directory -Force -Path .\ml-python\reports | Out-Null
```

Siker esetén a `pip check` eredménye `No broken requirements found.` A v2 méréshez a [rögzített csomagverziókat](ml-python/requirements-process-events.txt) használd. Ha nincs `py`, de a `python --version` 3.13-at mutat, az első sor helyett a `python -m venv .\ml-python\.venv` is megfelelő.

A visszajátszás, az élő agent vagy a szimuláció előtt töltsd le a NuGet-csomagokat és fordítsd le a teljes megoldást.

```powershell
dotnet restore .\agent-csharp\RansomwareDefense.sln --configfile .\NuGet.config -m:1
dotnet build .\agent-csharp\RansomwareDefense.sln --no-restore --disable-build-servers -m:1
```

A megoldás az agentet, a teszteket, a szimulátort és a SafeWorkert tartalmazza. Ha csak Pythonos modell-összehasonlítást végzel, ezt a két parancsot kihagyhatod.

### 4. A vezérlő indítása

Az első PowerShell 7 ablakban futtasd a következő parancsot, és hagyd nyitva az ablakot.

```powershell
.\scripts\start_controller.ps1
```

A böngészőben megnyílik a [helyi vezérlő](http://127.0.0.1:8765). Ha ebből a projektkönyvtárból már fut egy példány, az indító annak a felületét nyitja meg. Ha a port foglalt, a `.\scripts\start_controller.ps1 -Port 8766 -NoBrowser` paranccsal indíts másik porton, és nyisd meg a `http://127.0.0.1:8766` címet.

A további parancsokhoz nyiss **második PowerShell 7 ablakot** a projekt gyökerében. Az alábbi próba a vezérlő azonosítóját adja vissza. Másik port használatakor a `$base` értékét is igazítsd hozzá.

```powershell
$base = 'http://127.0.0.1:8765'
Invoke-RestMethod "$base/api/identity" | Format-List application, protocol, workspace_id
```

A várt `application` érték `ransomware-defender-controller`. A modell API külön szolgáltatás a `127.0.0.1:8000` címen. Az első offline méréshez maradhat leállítva.

## Első mérés a SILRAD adathalmazon

A három osztályozó összehasonlítása mentett modellek és élő adatgyűjtés nélkül is futtatható. A vezérlő a [SILRAD eseményadatait](SILRAD-dataset-SILRAD-1.0/fasttext-all-nofamily.csv) és a [felosztás beállításait](config/silrad_sequence_study_v3.json) használja.

1. Nyisd meg a **Mérések** oldalt.
2. A **Mérési mód** listában válaszd a **SILRAD modellek – sorozatklaszteres összehasonlítás** lehetőséget.
3. Kattints a **Mérés indítása** gombra. A felület jelzi, melyik modell tanítása, kalibrálása vagy értékelése zajlik.
4. A **Modellértékelések** alatt válts modellt és döntési szintet. A konfúziós mátrix a kiválasztott modell eredményét, a mellette lévő táblázat mindhárom modell teljesítményét mutatja.
5. A **Dashboard megnyitása** gomb külön böngészőlapon jeleníti meg a mérés riportját.

A mérés a memóriában tanítja a modelleket. Az API által használt modellfájlok változatlanok maradnak.

**Ellenőrzés.** A mellékelt adatokkal a sorozatklaszteres tesztben **190 folyamatcsoport és 823 kiértékelt ablak** szerepel. A mérés mappájában a `run_metadata.json` sikeres futáskor `status = completed` és `data_quality = complete` értékeket tartalmaz. A mérés [parancssorból is elindítható](#mérések-indítása-powershellből).

## A v2 modellek tanítása

**A mellékelt modellekkel ez a lépés kihagyható.** Ha újra szeretnéd tanítani a modelleket, előtte állítsd le az agentet, majd a modell API-t. A vezérlő nyitva maradhat.

| Sorrend | A **Műveletek** oldalon indítandó feladat | Mikor kell? |
|---|---|---|
| 1. | **Random Forest v2 újratanítása** | Ez készíti el az alapmodellt és a további modellek közös adatfelosztását. |
| 2. | **Extra Trees és HistGradientBoosting tanítása** | Ha a két további osztályozót is használni vagy összehasonlítani szeretnéd |

Várd meg az első feladat sikeres befejezését. A vezérlő a lecserélt fájlokról az `artifacts/controller_model_backups/` mappába készít mentést. **Ugyanezt a tanítást egyszer végezd el**, a felületen vagy az alábbi két paranccsal. A közvetlen parancsok felülírhatják a meglévő modelleket.

```powershell
.\scripts\train_silrad_process_events.ps1
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\train_process_variants.py
```

Ellenőrizd a kimenetet. Minden modellhez egy `.joblib` és egy `_metadata.json` végű fájl tartozik.

```powershell
Get-ChildItem .\ml-python\models\silrad_process_events* -File | Format-Table Name, Length
```

| Modell | Azonosító a parancsokban | A két fájl közös névrésze |
|---|---|---|
| Random Forest | `random_forest` | `silrad_process_events` |
| Extra Trees | `extra_trees` | `silrad_process_events_extra_trees` |
| HistGradientBoosting | `hist_gradient` | `silrad_process_events_hist_gradient` |

Parancssori tanítás után frissítsd a böngészőlapot. A **Mérések → SILRAD modellek összehasonlítása** a három mentett modellt 193, GUID szerint elkülönített tesztcsoporton értékeli. [A tanítás részletes leírása](docs/model_training_workflow.md) a felosztásokat és a korábbi eseménymodellt is bemutatja.

## Esemény-visszajátszás Sysmon nélkül

Ezzel ellenőrizheted a C# és a Python közötti adatátadást akkor is, ha a gépen még nincs Sysmon.

1. Fejezd be a .NET fordítást. A mellékelt Random Forest v2 már használható. Az **Áttekintés** oldalon állítsd le az agentet és az API-t, hogy a mérés a kiválasztott modellt indíthassa el.
2. A **Mérések → SILRAD esemény-visszajátszás** alatt válaszd a `SilradProcessEvents` profilt és a Random Forest modellt. Első próbához válaszd ki a `T001` csoportot, majd kattints a **Mérés indítása** gombra.
3. Ellenőrizd a dashboardon a csoport ablakpontszámait és a `silrad_replay_report.json` riportot. A mellékelt adatokkal a `T001` csoport **33 eseményből 4 ablakot** ad. A teljes méréshez válaszd a teljes teszthalmazt. Az [offline visszajátszás](docs/silrad_esemeny_visszajatszas.md) nem indít szimulációt és nem állít le folyamatot.

## Sysmon telepítése és ellenőrzése

Csak az élő Sysmon-adatgyűjtéshez végezd el ezt a részt. A `SilradProcessEvents` laborprofilhoz használj elkülönített Windows-tesztgépet. A telepítés rendszerszintű szolgáltatást és illesztőprogramot hoz létre.

**Először nézd meg, fut-e már Sysmon.** A napló lekérdezését ugyanazzal a felhasználóval próbáld ki, amellyel majd a vezérlőt indítod.

```powershell
Get-Service -Name 'Sysmon*' -ErrorAction SilentlyContinue
Get-WinEvent -ListLog 'Microsoft-Windows-Sysmon/Operational' -ErrorAction SilentlyContinue |
    Format-List LogName, IsEnabled, RecordCount
```

**Meglévő telepítésnél** hagyd ki a telepítőparancsokat. A [Microsoft Sysmon útmutatója](https://learn.microsoft.com/en-us/sysinternals/downloads/sysmon) alapján a `Sysmon64.exe -c` fájlnév nélkül megmutatja a beállításokat. Rendszergazdai PowerShellben a `.\scripts\export_sysmon_current_config.ps1` is lekérdezi őket. A szöveges kivonat önmagában nem visszaállítható XML. Őrizd meg az eredeti szabályfájlt, és kezelt gépen egyeztess az üzemeltetővel.

**Csak új, Sysmon nélküli x64-es tesztgépen** töltsd le a [hivatalos Sysmon ZIP-et](https://learn.microsoft.com/en-us/sysinternals/downloads/sysmon), és mentsd `Sysmon.zip` néven a Letöltések mappába. Nyiss rendszergazdai PowerShell 7 ablakot a projekt gyökerében. Az alábbi telepítés a projekt [szűkített tesztszabályait](config/sysmon/sysmon_silrad_test_config.xml) használja. A megjelenő licencfeltételeket olvasd el.

```powershell
$tools = Join-Path $env:TEMP ('Sysmon-' + [guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath "$HOME\Downloads\Sysmon.zip" -DestinationPath $tools
$sysmon = Join-Path $tools 'Sysmon64.exe'
$xml = (Resolve-Path .\config\sysmon\sysmon_silrad_test_config.xml).Path
& $sysmon -i $xml
if ($LASTEXITCODE -ne 0) { throw 'A Sysmon telepítése sikertelen.' }
& $sysmon -c
```

Ismételd meg a szolgáltatás és a napló ellenőrzését. A vezérlő felhasználójával futtasd a **Műveletek → Sysmon ellenőrzése** feladatot, vagy használd a következő parancsokat.

```powershell
.\scripts\check_sysmon_silrad_readiness.ps1 -LastMinutes 60 -MaxEvents 5000
Get-Content .\logs\sysmon_readiness\sysmon_silrad_readiness_summary.md
```

A szolgáltatás állapota legyen `Running`, a napló legyen engedélyezett és olvasható. A mérés után ellenőrizd újra az eseménytípusokat. A tesztprofil fájlszabályai a `C:\RansomwareDefenseTest\` és a vezérlő mérésenként létrehozott `artifacts\controller_measurements\<azonosító>\test-files\` könyvtárára vonatkoznak. Egy üresjárati vizsgálatban ezek az események hiányozhatnak. [A Sysmon-ellenőrzés részletei](docs/sysmon_silrad_readiness.md)

## Modellválasztás és élő megfigyelés

Ha már elkészült a kiválasztott v2 modell, a következő indításokhoz elég a `.\scripts\start_controller.ps1` parancs és az alábbi öt lépés.

1. A **Műveletek → Sysmon ellenőrzése** menüpontban ellenőrizd a napló olvashatóságát és az elérhető eseménytípusokat.
2. Az **Áttekintés → Modell API → SILRAD v2 modell** listából válassz osztályozót. Az alapértelmezett modell a Random Forest.
3. Indítsd el a modell API-t, és várd meg, amíg a kiválasztott modell betöltődik.
4. Az **Agent** résznél hagyd kikapcsolva az **Automatikus folyamatleállítás** lehetőséget, majd indítsd el az agentet.
5. Az **Áttekintés** oldalon kövesd a beérkezett események, a modell döntései és az igazolt leállítások számát.

Modellváltáskor először az agentet, majd az API-t állítsd le. A böngészőlap bezárása után az agent tovább fut. A **Vezérlő leállítása** gomb a vezérlő által indított folyamatokat is leállítja.

### Folyamatleállítás

A vezérlőben a `SilradProcessEvents` profil megfigyelésre szolgál (`DryRun=true`). Az Extra Trees és a HistGradientBoosting kizárólag ebben az üzemmódban használható élő megfigyelésre.

A `SilradProcessEventsEnforced` profil a vezérlőből indított Random Forest modellel, külön megerősítéssel engedélyezi a beavatkozást egyetlen futásra. A leállítás előtt az agent ellenőrzi a folyamat azonosítóját, futtatható állományát és indulási idejét. **Leállítási próbát csak elkülönített tesztgépen végezz.** Téves jelzés esetén egy alkalmazás leállítása adatvesztést okozhat.

### Élő állapot ellenőrzése

Futó v2 API mellett a második terminálból kérdezd le a kiválasztott modell állapotát.

```powershell
Invoke-RestMethod 'http://127.0.0.1:8000/health?representation=silrad_process_events_v2' |
    Format-List status, model_loaded, model_id, input_representation, feature_count, load_error
```

Siker esetén a `status` értéke `ok`, a `model_loaded` értéke `True`, a `feature_count` pedig `188`. A sima `/health` végponton a `model_loaded` mező a korábbi eseménymodellre vonatkozik. A v2 ellenőrzéséhez hagyd meg a fenti lekérdezési paramétert.

Az **Aktuális megfigyelés** a munkamenet összesített számlálóit és a tíz legutóbbi figyelmeztetést vagy blokkolási javaslatot mutatja. Az agent újraindításakor új munkamenet kezdődik. A böngészőlap frissítése megőrzi a listát.

<details>
<summary>Közvetlen indítás két terminálban, vezérlő nélkül</summary>

Az előzőekben lefordított agentet és a betanított v2 modellt használhatod külön is. Előbb zárd le a vezérlőből indított szolgáltatásokat. Az első terminálban indítsd az API-t a választott [modellazonosítóval](#a-v2-modellek-tanítása).

```powershell
$env:RANSOMWARE_DEFENSE_PROCESS_MODEL = 'random_forest'
.\ml-python\.venv\Scripts\python.exe .\ml-python\run_inference_api.py
```

A második terminálban végezd el a fenti állapotellenőrzést. Betöltött v2 modell mellett az alapértelmezett megfigyelőprofillal indítsd az agentet.

```powershell
$bin = '.\agent-csharp\RansomwareDefense.Agent\bin\Debug\net8.0'
$settings = Get-Content (Join-Path $bin 'appsettings.json') -Raw | ConvertFrom-Json
if ($settings.Profile -ne 'SilradProcessEvents' -or $settings.DryRun -ne $true) {
    throw 'Ellenőrizd a megfigyelőprofilt és a DryRun beállítást.'
}
dotnet (Join-Path $bin 'RansomwareDefense.Agent.dll')
```

Ilyenkor a konzol és a `logs/silrad_process_events_v2/` mappa mutatja az eredményt. A vezérlő csak az általa indított agent élő számlálóit kezeli. Leállításhoz nyomj `Ctrl+C`-t először az agent, majd az API ablakában.

</details>

## Helyi mérés a vezérlővel

1. A Sysmon ellenőrzése után az **Áttekintés** oldalon állítsd le az agentet, majd az API-t. A mérés saját agentet indít, és szükség esetén elindítja a megfelelő API-t.
2. Válaszd a **Mérések → Időzített megfigyelés** módot, a `SilradProcessEvents` profilt és a Random Forest modellt. Adj nevet a mérésnek, állíts be 60 másodpercet, és hagyd bekapcsolva a Sysmon-ellenőrzést és az exportot.
3. Kattints a **Mérés indítása** gombra. A megfigyelési idő lejárta után várd meg a függő események feldolgozását és az export befejezését.
4. Nyisd meg a dashboardot. Nézd meg az adatgyűjtés minőségét, az eseménytípusokat, a döntéseket és a leállításokat. A `data_quality = incomplete` hiányos adatgyűjtést jelez. A nulla riasztás önmagában nem igazolja a védelem működését.
5. Ellenőrzött fájlműveletekhez külön laborban indíts **Biztonságos tesztcsomag** mérést `SilradProcessEvents` profillal és egy ismétléssel. A csomag saját próbaállományokon valódi titkosítást is végez. A vezérlő minden futáshoz új `test-files` mappát hoz létre. Ne helyezz bele saját adatot.

## Mérések indítása PowerShellből

A következő parancsok a futó helyi vezérlő ugyanazon mérési módjait használják, mint a böngésző. A második terminálban, a projekt gyökeréből egyszer definiáld a függvényt. Ha másik portot választottál, a hívásnál add meg például a `-Port 8766` kapcsolót.

```powershell
function Invoke-DefenderMeasurement {
    param([Parameter(Mandatory)][hashtable]$Options, [int]$Port = 8765)

    $ErrorActionPreference = 'Stop'
    $base = "http://127.0.0.1:$Port"
    $session = Invoke-RestMethod "$base/api/bootstrap"
    $headers = @{ Origin = $base; 'X-Controller-Token' = $session.token }
    $request = @{
        Uri = "$base/api/measurements"
        Method = 'Post'
        Headers = $headers
        ContentType = 'application/json; charset=utf-8'
        Body = ($Options | ConvertTo-Json)
    }
    $job = Invoke-RestMethod @request
    Write-Host "Művelet: $($job.id)  Napló: $($job.log_path)"
    do {
        Start-Sleep -Seconds 2
        $state = Invoke-RestMethod "$base/api/state"
        $result = $state.jobs | Where-Object { $_.id -eq $job.id }
        if (-not $result) { throw 'A mérés nem található a vezérlőben.' }
        Write-Host "$($result.status) $($result.progress.detail)"
    } while ($result.status -in 'queued', 'running', 'stopping')
    if ($result.status -ne 'succeeded') {
        Get-Content -LiteralPath $job.log_path -Tail 30
        throw "Sikertelen mérés. $($result.error)"
    }
    return $result.measurement_source
}
```

Az **első, modellfájlok nélküli összehasonlítást** ezzel indíthatod. A `$run` az elkészült mérés könyvtárát tartalmazza.

```powershell
$run = Invoke-DefenderMeasurement -Options @{
    mode = 'cluster_model_comparison'
    profile = 'SilradProcessEvents'
    name = 'Első offline mérés'
}
Get-Content (Join-Path $run 'run_metadata.json') -Raw | ConvertFrom-Json |
    Format-List measurement_id, status, data_quality
Get-Content (Join-Path $run 'model_comparison_report.json') -Raw | ConvertFrom-Json |
    Format-List groups, windows
Invoke-Item (Join-Path $run 'dashboard.html')
```

A további példák közül külön-külön válassz a telepített összetevők alapján. A futó feladat a **Műveletek** nézetből állítható le. A PowerShell-várakozás megszakításakor a vezérlőben tovább futhat a mérés.

```powershell
# Mindhárom mentett v2 modell szükséges.
$run = Invoke-DefenderMeasurement -Options @{
    mode = 'model_comparison'
    profile = 'SilradProcessEvents'
}
```

```powershell
# Visszajátszás .NET-tel és a Random Forest v2 modellel, élő adatgyűjtés nélkül.
$run = Invoke-DefenderMeasurement -Options @{
    mode = 'silrad_replay'
    profile = 'SilradProcessEvents'
    model_id = 'random_forest'
    replay_group = 'T001'
}
Get-Content (Join-Path $run 'silrad_replay_report.json') -Raw | ConvertFrom-Json |
    Format-List selected_group, groups, events, windows
```

```powershell
# Élő mérés tesztgépen, olvasható Sysmon-naplóval, automatikus leállítás nélkül.
$run = Invoke-DefenderMeasurement -Options @{
    mode = 'observation'
    profile = 'SilradProcessEvents'
    model_id = 'random_forest'
    observation_seconds = 60
}
Get-ChildItem -LiteralPath $run -File | Format-Table Name, Length
```

## Az események feldolgozása

1. A **Sysmon-események** számláló a szűrés előtt beérkezett rekordokat mutatja. A C# agent kihagyja a saját folyamatából származó eseményeket, majd a támogatott eseményeket a folyamat egyedi azonosítója (`ProcessGuid`) szerint csoportosítja.
2. A nyolcadik eseménytől kezdve az agent nyolc eseményenként elküldi az adott folyamat eseménykódjait a helyi Python API `/predict-process-events` végpontjára. Az ablak legfeljebb az utolsó 128 eseményt tartalmazza.
3. Az API a tanításkor is használt [v2 séma](config/silrad_process_events_v2.json) alapján 188 jellemzőt számít. Ezek többek között az eseménytípusok gyakoriságát, ismétlődését és egymásutánját írják le 8, 32 és 128 eseményes ablakokban.
4. A kiválasztott modell pontszámát az API összeveti a modellhez tartozó küszöbökkel. A döntés engedélyezés (`allow`), figyelmeztetés (`warn`) vagy blokkolási javaslat (`block`) lehet.
5. Az agent naplózza az eredményt. Ha a modell nem érhető el, az értékelés `unavailable` állapotot kap. Az ilyen eseményt a rendszer nem számítja jóindulatú találatnak.

A v2 modell az eseménykódokból képezi a jellemzőket, így az eredeti SILRAD fastText-vektorizáló nélkül is használható. A 36 mezős eseménymodell és a fájlműveleteket vizsgáló File Activity modell külön értékelési módszert használ.

## Mérési módok

| Vizsgálat | Mire ad választ? |
|---|---|
| SILRAD modellek összehasonlítása | Hogyan döntenek a mentett modellek ugyanazokon a GUID szerint elkülönített tesztcsoportokon? |
| SILRAD modellek – sorozatklaszteres összehasonlítás | Mennyit ismernek fel a modellek, ha az azonos teljes eseménysorok ugyanabba a részhalmazba kerülnek? |
| SILRAD esemény-visszajátszás | Egyezik-e az agent és az API eredménye az offline számítással? Hányadik eseménynél érkezik az első jelzés? |
| Biztonságos tesztcsomag és haladó szimuláció | Milyen eseményeket és döntéseket rögzít az agent az ellenőrzött fájlműveletek alatt? |
| Holdout-adatok gyűjtése és értékelése | Hogyan teljesít a File Activity modell a külön gyűjtött tesztadatokon? |
| Tesztfolyamat leállítása és kontrollált titkosítás megállítása | Leállt-e a kijelölt tesztfolyamat, és hány tesztfájlt érintett a művelet a leállításig? |
| Időzített megfigyelés | Milyen események és döntések születnek a választott időtartam alatt? |

A [vezérlő használati útmutatója](docs/local_controller.md#elérhető-mérési-módok) felsorolja az egyes módokhoz választható profilokat. A szimulátor saját tesztfájlokon dolgozik. Az így keletkező adatok nem kerülnek a SILRAD-modellek tanítóhalmazába.

### Kiegészítő modellek a régebbi mérésekhez

A két SILRAD-összehasonlításhoz, a visszajátszáshoz és a `SilradProcessEvents` profilhoz kihagyhatod ezt a részt.

<details>
<summary>A 36 mezős eseménymodell és a DemoSafe profil előkészítése</summary>

A vezérlő a `SilradProcessEvents` és `SilradProcessEventsEnforced` profilokon kívüli élő méréseknél a korábbi eseménymodell betöltését ellenőrzi. Ez a `DemoSafe` tesztcsomagra és a holdout-adatok gyűjtésére is vonatkozik. A 36 mezős eseménymodellt és a File Activity modellt is mellékeltük. Az alábbi újratanításhoz állítsd le az API-t és az agentet.

```powershell
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\train_model.py
.\ml-python\.venv\Scripts\python.exe .\ml-python\src\evaluate_model.py
```

Az `ml-python/models` könyvtárban ellenőrizd a `silrad_random_forest.joblib`, `silrad_preprocessor.joblib`, `silrad_feature_columns.json` és `model_metadata.json` fájlokat. A vezérlőből indított méréshez hagyd szabadon a 8000-es portot. A [módszer korlátai](docs/model_training_workflow.md#a-36-mezős-eseménymodell) miatt ezt az eredményt a v2 méréstől külön értékeld.

</details>

<details>
<summary>File Activity tanítóadatok és elkülönített holdout mérés</summary>

A holdout a tanítástól elkülönítve gyűjtött tesztadat. Értékeléséhez külön File Activity modell kell. Ha már van saját, címkézett `logs/training/file_activity_training_windows.csv` fájlod, ugorj a tanításra. Új gyűjtéshez előbb készítsd el a 36 mezős modellt.

**Kizárólag elkülönített tesztgépen** dolgozz. A közvetlen gyűjtő a `C:\RansomwareDefenseTest` könyvtárat használja, és a próbák között alapértelmezésben törli annak `SafeSimulator` almappáját. A teszt saját állományain valódi titkosítást is végez. Csak erre fenntartott, kezdetben üres helyet használj. Zárd le a vezérlőben futó feladatokat és szolgáltatásokat.

1. Az első terminálban indítsd el a korábbi modell API-ját.

```powershell
.\ml-python\.venv\Scripts\python.exe .\ml-python\run_inference_api.py
```

2. A második terminálban ellenőrizd, hogy a `model_loaded` értéke `True`. A gyűjtéshez fordíts külön `DemoSafe` példányt. A profilt csak ebben a fordítási mappában cseréld le. A konzolon ellenőrizd az `active_profile=DemoSafe` és `dryRun=True` értéket.

```powershell
Invoke-RestMethod 'http://127.0.0.1:8000/health' | Format-List model_loaded, feature_count
$demo = Join-Path $PWD 'artifacts\file-activity-agent'
dotnet build .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj -o $demo -m:1
if ($LASTEXITCODE -ne 0) { throw 'Az agent fordítása sikertelen.' }
Copy-Item (Join-Path $demo 'appsettings.DemoSafe.json') (Join-Path $demo 'appsettings.json')
dotnet (Join-Path $demo 'RansomwareDefense.Agent.dll')
```

3. A harmadik terminálban indítsd a gyűjtést. A szkript a forráskönyvtár profilját is kiírja, ezért a külön indított agent tényleges üzemmódját a második ablakban ellenőrizd.

```powershell
.\scripts\run_training_data_collection.ps1 -Repetitions 3
Import-Csv .\logs\training\file_activity_training_windows.csv | Group-Object label |
    Format-Table Name, Count
```

4. Várd meg az utolsó ablak kiértékelését. Állítsd le az agentet, majd az API-t a saját termináljában a `Ctrl+C` billentyűkkel. Ha a CSV-ben a `0` és az `1` címke is szerepel, tanítsd be és értékeld a modellt.

```powershell
.\scripts\train_file_activity_model.ps1
Get-ChildItem .\ml-python\models\file_activity_* | Format-Table Name, Length
```

5. A vezérlőben frissítsd az oldalt. A **Mérések → Holdout gyűjtése és értékelése** módban válaszd a `DemoSafe` profilt. A **Mentett holdout értékelése** módhoz válassz olyan korábbi gyűjtést, amely tartalmazza a `holdout/file_activity_holdout.csv` fájlt. A külön gyűjtött tesztadatot ne keverd vissza a tanító CSV-be.

</details>

## A modellösszehasonlítás eredményei

Az értékelés egysége egy folyamatcsoport. A csoport legmagasabb ablakpontszáma határozza meg, elérte-e a blokkolási küszöböt. A táblázatban a találatok nevezője a rosszindulatú, a téves javaslatoké a jóindulatú csoportok száma.

| Modell | GUID szerinti találat | Téves javaslat | Sorozatklaszteres találat | Téves javaslat |
|---|---:|---:|---:|---:|
| Random Forest | 25/66 (37,88%) | 2/127 | 5/65 (7,69%) | 0/125 |
| Extra Trees | 33/66 (50,00%) | 3/127 | 4/65 (6,15%) | 0/125 |
| HistGradientBoosting | 40/66 (60,61%) | 7/127 | 5/65 (7,69%) | 0/125 |

A GUID szerinti felosztásban a 193 tesztcsoport közül 93 teljes eseménysora a tanításban vagy a kalibrációban is előfordult más azonosítóval. A sorozatklaszteres felosztásban ilyen átfedés nem volt. A blokkolási küszöb kiválasztásakor a megengedett téves pozitív arány a GUID szerinti mérésben 1%, a sorozatklaszteres mérésben 0% volt. Az eredmények eltérése ezért nem tulajdonítható kizárólag az ismétlődő sorozatoknak.

A szigorúbb vizsgálatban a legjobb eredmény is csak 5 találat volt 65 rosszindulatú csoportból. A 125 jóindulatú csoporton mért nulla téves javaslat más adatokon nem garantál hibamentes működést. A [mérési módszertan és az eredmények](docs/silrad_modellosszehasonlitas.md) a figyelmeztetési szintet is bemutatják.

## Riportok és ellenőrzés

A **Riportok** oldalon válaszd ki a mérés forrását, majd a **Dashboard készítése** vagy a **Jelentés készítése** műveletet. Az **Adatok** oldalon szűrhetők a SILRAD eseményei és a modellek döntései.

| Hely | Tartalom |
|---|---|
| `logs/runs/<mérésazonosító>/` | Egy mérés naplói, metaadatai és eredményei |
| `dashboard.html` | A kiválasztott mérés összefoglalója |
| `model_comparison_report.json` | Az összehasonlított modellek küszöbei és mutatói |
| `predictions.csv` | A folyamatcsoportok címkéi, pontszámai és döntései |
| `partitions.csv` | A sorozatklaszteres mérés tanító-, kalibrációs és tesztcsoportjai |
| `logs/controller/exports/` | A vezérlőből külön elkészített exportok |

A friss naplók a `logs/` könyvtárba kerülnek. A Gitben a korábbi mérések [szűrt naplói és fájljegyzéke](measurement-logs/) külön érhetők el. A tanítás és a modellértékelés összesítői az [ml-python/reports](ml-python/reports/) könyvtárban találhatók.

A **Műveletek** oldalon a **Python-tesztek**, az **Agenttesztek** és a **Teljes C#-tesztcsomag** külön indíthatók.

### Telepítés ellenőrzése tesztekkel

A parancssori teszteket a projekt gyökeréből, leállított agenttel és API-val futtasd. A teljes tesztcsomaghoz szükséges a .NET fordítás és a `pwsh`. Az integrációs tesztek külön tesztkönyvtárakban indítanak részfolyamatokat.

```powershell
.\ml-python\.venv\Scripts\python.exe -m unittest discover -s .\ml-python\src -p "test_*.py"
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --no-build -m:1
```

Siker esetén a Python összesítője `OK`, a .NET összesítőjében a sikertelen tesztek száma nulla. Forrásmódosítás után a `--no-build` kapcsoló használata előtt fordítsd újra a megoldást.

## Gyakori hibák

| Jelenség | Ellenőrzés és megoldás |
|---|---|
| A `py`, `pwsh` vagy `dotnet` nem található | Telepítés után új terminálban futtasd a `Get-Command py, pwsh, dotnet` parancsot. A .NET futtatókörnyezet mellett az SDK is kell a fordításhoz. |
| A PowerShell nem engedi a szkript indítását | Ellenőrizd a `Get-ExecutionPolicy -List` kimenetét és a fájl forrását. Saját gépen, ha a helyi szabályzat megengedi, az adott ablakra a `Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned` használható. [A végrehajtási házirend hatókörei](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_execution_policies) |
| Hiányzik a `.venv` vagy egy Python-modul | Ismételd meg a [függőségek telepítését](#3-függőségek-és-fordítás) ugyanazzal a `.venv\Scripts\python.exe` fájllal. A régi gépről átmásolt virtuális környezet helyett hozz létre újat. |
| A NuGet vagy a pip nem tud letölteni | Ellenőrizd a hálózatot és a szervezeti proxybeállításokat. A `NuGet.config` a `https://api.nuget.org/v3/index.json` forrást használja. A labor leválasztása előtt fejezd be a telepítést és a próbafordítást. |
| A modell hiányzik vagy a mérés nem választható | Ellenőrizd az adatfájlokat és az adott modell mindkét fájlját. Futtasd a megfelelő tanítást, majd frissítsd az oldalt. A mentett modellek összehasonlításához mindhárom v2 modell kell. |
| A 8000-es port foglalt vagy más modell fut | A `Get-NetTCPConnection -LocalPort 8000 -State Listen` megmutatja a port tulajdonosának PID-jét. Az ismert API-t ott állítsd le, ahol indítottad. A vezérlő portjának átállítása nem módosítja az API portját. |
| Sok Sysmon-esemény mellett 0 kiértékelt ablak | A küszöb folyamatonként 8 elfogadott esemény. Tíz külön folyamat egy-egy indulása 0 ablakot ad. Ellenőrizd az eseménytípusokat, majd próbáld ki a `T001` visszajátszását. |
| A Sysmon-napló nem olvasható vagy a mérés hiányos | Ellenőrizd a szolgáltatást, a naplóolvasási jogosultságot és az aktív szabályokat. A mérés mappájában nézd meg a `run_metadata.json`, a `health_status.json` és a `sysmon_event_coverage_report.json` fájlokat, ha elkészültek. |
| A vezérlő hibát jelez egy műveletnél | A `logs/controller/jobs/` mappában a művelet azonosítójához tartozó `.log` tartalmazza a futtató kimenetét. Az API saját naplója a `logs/python_api_runtime.log`. |

A normál megfigyelés eseményei és riasztásai a `logs/silrad_process_events_v2/` könyvtárban gyűlnek. Egy mérés értékeléséhez mindig a saját `logs/runs/<mérésazonosító>/` mappáját használd. A nyers naplók fájlneveket, elérési utakat és parancssorokat is tartalmazhatnak. Megosztás előtt ellenőrizd a tartalmukat.

## Forráskód és dokumentáció

| Terület | Forráskód | Leírás |
|---|---|---|
| Agent és eseményfeldolgozás | [agent-csharp](agent-csharp/) | [SILRAD esemény-visszajátszás](docs/silrad_esemeny_visszajatszas.md) |
| Tanítás és modell API | [ml-python/src](ml-python/src/) | [A v1 alapmodell](docs/silrad_process_event_model.md) és [a v2 jellemzői](docs/silrad_process_event_optimization.md) |
| Kísérletek és adatsémák | [config](config/) | [Sorozatklaszterek és modellválasztás](docs/silrad_sequence_generalization.md) |
| Szimuláció | [simulator](simulator/) | [Tesztforgatókönyvek](docs/test_scenarios.md) |
| Vezérlő és mérések | [scripts](scripts/) | [Használati útmutató](docs/local_controller.md) és [parancssori mérések](docs/measurement_runner.md) |

A [helyi tesztek összefoglalója](docs/helyi_meresek.md) 24 mérés eredményét közli. A [helyi mérések és a SILRAD-visszajátszás](docs/meresek_es_visszajatszas.md) című dokumentum 27 futást elemez, külön értékelve a modell javaslatait és a tényleges beavatkozásokat.
