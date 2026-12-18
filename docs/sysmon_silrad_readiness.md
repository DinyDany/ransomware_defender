# A Sysmon beállításainak ellenőrzése a SILRAD használatához

Az élő észlelés elsődlegesen a SILRAD-adatkészlet Sysmon-eseményein tanított gépi tanulási modellre épül. A tanítás többféle eseményt használt, ezért az élő pontozás akkor ad érdemi eredményt, ha a helyi Sysmon a folyamatok indításán kívül más eseményeket is naplóz.

## Miért kevés önmagában az 1-es eseményazonosító?

A SILRAD offline ellenőrzése sikerülhet akkor is, ha az agent csak 1-es azonosítójú eseményeket kap, és emiatt az élő észlelés gyengén működik. Az ellenőrzött titkosítás főként fájlműveleteken és a rendszerleíró adatbázis változásain keresztül figyelhető meg. A modell ezeket csak akkor tudja figyelembe venni, ha a Sysmon naplózza őket.

Az ellenőrzött titkosítás mérésekor különösen fontos a 11-es (fájllétrehozás, `File Create`) és a 23-as (fájltörlés, `File Delete`) esemény. Mindkettő tartalmazza a `TargetFilename` mezőt, amelyet az agent a SILRAD `TargetObject` jellemzőjének megfelelő formára alakít. Fájlesemények nélkül az élő adatokból képzett jellemzővektor főként a folyamatindítást írja le, így jelentősen eltér a SILRAD zsarolóvírus-mintáinak részletesebb adatsoraitól.

## Fontos eseményazonosítók

- `1` – Folyamat létrehozása
- `7` – Futtatható modul betöltése
- `10` – Hozzáférés egy folyamathoz
- `11` – Fájl létrehozása
- `12` – Objektum létrehozása vagy törlése a rendszerleíró adatbázisban
- `13` – Érték beállítása a rendszerleíró adatbázisban
- `22` – DNS-lekérdezés
- `23` – Fájl törlése

Az élő pontozás a SILRAD szempontjából fontos eseményeket értékeli ki. A beállított azonosítók a következők – `1, 7, 10, 11, 12, 13, 17, 22, 23, 25`.

## Az események elérhetőségének ellenőrzése

Futtasd az ellenőrző szkriptet.

```powershell
.\scripts\check_sysmon_silrad_readiness.ps1 -LastMinutes 60 -MaxEvents 5000 -OpenReport
```

A szkript két fájlba menti az eredményt.

- `logs\sysmon_readiness\sysmon_silrad_readiness_report.json`
- `logs\sysmon_readiness\sysmon_silrad_readiness_summary.md`

A szkript csak olvassa a Sysmon adatait. Nem tölt le konfigurációt, és nem módosítja a Sysmon rendszerszintű beállításait.

## Az aktuális Sysmon-beállítások exportálása

Futtasd az exportáló szkriptet.

```powershell
.\scripts\export_sysmon_current_config.ps1
```

Sikeres XML-export esetén a következő fájlok készülnek.

- `logs\sysmon_readiness\current_sysmon_config.xml`
- `logs\sysmon_readiness\current_sysmon_config_summary.json`
- `logs\sysmon_readiness\current_sysmon_config_summary.md`

Ha az exportálás sikertelen, indítsd újra a szkriptet rendszergazdai PowerShellből. Ellenőrizd, hogy a `Sysmon.exe` vagy a `Sysmon64.exe` elérhető-e a Sysmon szolgáltatás elérési útján vagy a `PATH` környezeti változóban megadott mappák valamelyikében.

### Kiindulási állapot telepített szabályok nélkül

A Sysmon aktív XML-szabálykészlet nélkül is telepíthető. Ilyenkor a következő üzenet jelenhet meg.

```text
No rules installed
```

Ebben az állapotban nincs exportálható, visszaállításra alkalmas XML-konfiguráció. Az exportáló szkript ezt a következő mezőkben jelzi.

- `export_successful: false`
- `xml_backup_available: false`
- `no_rules_installed: true`
- `backup_usable_for_restore: false`
- `raw_output_available: true`

A szkript ide menti a kiindulási állapot nyers kimenetét.

```text
logs\sysmon_readiness\current_sysmon_config_raw.txt
```

A szabályok hiánya gyakran megmagyarázza, miért csak `1` és `5` azonosítójú események szerepelnek a jelentésben. A Sysmon telepítve van, de a SILRAD élő ellenőrzéséhez hiányos a fájlműveletek, a rendszerleíró adatbázis műveletei, a folyamatokhoz való hozzáférés, a modulbetöltések és a DNS-lekérdezések naplózása.

A Sysmon egyes verzióiban a `Sysmon64.exe -c` parancs csak olvasható szövegként írja ki az aktuális szabályokat. Ilyenkor az exportáló szkript az `export_status: human_readable_config_only` állapotot rögzíti, és elmenti a nyers kimenetet. Ez a fájl a beállítások dokumentálására szolgál. XML-alapú visszaállításra nem alkalmas.

## A SILRAD tesztkonfigurációja

A projekt a következő tesztkonfigurációt tartalmazza.

```powershell
config\sysmon\sysmon_silrad_test_config.xml
```

A beállításokat a RansomwareDefense méréseihez, különösen az alábbi mappához alakítottuk ki.

```text
C:\RansomwareDefenseTest
```

A konfiguráció a SILRAD által használt eseménytípusok megfigyelését segíti szakdolgozati és bemutató méréseknél. Éles rendszerek védelméhez vagy teljes vállalati Sysmon-szabályzatként önmagában nem elegendő.

A konfigurációt az alábbi paranccsal ellenőrizheted a beállítások módosítása nélkül.

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1 -ValidateOnly
```

A `-Apply` kapcsoló elhagyásával próbafuttatást végezhetsz.

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1
```

A beállítások tényleges alkalmazásához rendszergazdai PowerShellben futtasd a következő parancsot.

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1 -Apply
```

Ha a Sysmon a `No rules installed` üzenetet adja, nincs visszaállításra alkalmas XML-mentés. A szkript ekkor alapértelmezés szerint leáll. Csak akkor használd az alábbi parancsot, ha ebből a szabályok nélküli állapotból szándékosan szeretnéd alkalmazni a SILRAD tesztkonfigurációját.

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1 -Apply -AllowApplyWhenNoRulesInstalled
```

Az alkalmazás után ellenőrizd újra az eseményeket.

```powershell
.\scripts\check_sysmon_silrad_readiness.ps1 -LastMinutes 10 -OpenReport
```

A mérés csak akkor kaphatja a beállítások módosítása utáni állapotot jelölő „after config” címkét, ha az `apply_sysmon_silrad_test_config.ps1` sikeresen alkalmazta a beállításokat. Ha a művelet hibával zárult, vagy a szkript a hiányzó szabályokra vonatkozó biztonsági kérdésnél megállt, a következő mérés még a kiindulási állapotot mutatja. Ebből nem lehet megítélni, hogy az új beállítások mellett mely SILRAD-események érhetők el.

A szkript alapértelmezés szerint az alábbi mappába menti az aktuális konfiguráció biztonsági másolatát.

```text
logs\sysmon_readiness\backups\<timestamp>\
```

## Visszaállítás biztonsági másolatból

A szkript nem állítja vissza automatikusan a korábbi beállításokat. A kézi visszaállításhoz rendszergazdai PowerShellben add meg a helyi Sysmon futtatható fájlját és a mentett XML-fájl útvonalát az alábbi példa szerint.

```powershell
Sysmon64.exe -c .\logs\sysmon_readiness\backups\<timestamp>\current_sysmon_config.xml
```

Ha a gépeden a `Sysmon.exe` fut, a példában szereplő `Sysmon64.exe` helyén azt használd. Ha bizonytalan vagy, ellenőrizd a Sysmon szolgáltatás elérési útját.

## Az eredmények értelmezése

- `ready` – Van 1-es azonosítójú esemény, és két feltétel közül legalább az egyik teljesül. Vagy a fájlműveletek (11 vagy 23) és a rendszerleíró adatbázis műveletei (12 vagy 13) is megjelennek a mintában, vagy legalább négy különböző, a SILRAD pontozásához beállított eseményazonosító fordul elő.
- `partial` – Van 1-es azonosítójú esemény, de a többi eseménytípus egyik `ready` feltétel teljesítéséhez sem elegendő.
- `insufficient` – A Sysmon naplója nem érhető el, a vizsgált minta üres, vagy nincs benne 1-es azonosítójú esemény.

Ha csak 1-es azonosítójú események jelennek meg, a SILRAD élő észlelése korlátozott. A modell ilyenkor nem kapja meg a SILRAD zsarolóvírus-mintáiban szereplő fájlműveletek és a rendszerleíró adatbázis eseményeit.

## Az ellenőrzés beépítése a mérésbe

A mérést futtató szkript az ellenőrzés jelentését is archiválhatja.

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "SILRAD Sysmon readiness validation 20ms" `
  -MeasurementType "SILRAD Sysmon readiness validation" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -ControlledEncryptionWorkerDelayMs 20 `
  -RunSysmonReadinessCheck $true `
  -StartAgent $true `
  -AgentReadyTimeoutSeconds 60 `
  -OpenDashboard $true
```

Ha bekapcsolod az ellenőrzést, a mérés archívumába az alábbi két fájl is bekerül.

- `sysmon_silrad_readiness_report.json`
- `sysmon_silrad_readiness_summary.md`
