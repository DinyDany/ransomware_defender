# A korábbi mérések szűrt naplói

Az [index.csv](index.csv) megadja minden állomány archívumát, relatív útvonalát, szűrés utáni méretét és a rekordok vagy sorok számát. Az archívumok önállóan kibonthatók. Ha egy mérés több fájlban szerepel, a hozzá tartozó csomagokat ugyanabba az üres mappába bontsd ki.

A következő PowerShell-parancsok a projekt gyökeréből futtatva külön ideiglenes mappába bontják ki a fő eseménynaplót. A kibontott fájl több száz megabájtos lehet.

```powershell
$out = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))
tar -xzf .\measurement-logs\events-01.tar.gz -C $out.FullName
Get-Content (Join-Path $out.FullName 'logs\events.jsonl') -TotalCount 3
```

A JSON-, JSONL- és CSV-fájlokban a szűrés megtartotta többek között a mérőszámokat, az időpontokat és a döntéseket. A kitakart szöveg helyén `[redacted]` állhat. A szabad szövegű naplókból, a HTML- és Markdown-jelentésekből csak szűrt kivonatok kerültek ide. A sorok elején az eredeti sorszám áll. A visszaállító kulcsokat és a böngészőprofilokat kihagytuk.

Az archívumok a mérések utólagos vizsgálatához készültek. A szűrés miatt az eredeti fájllenyomatok és elérési utak nem használhatók a futások visszaállítására. A program indításához és teszteléséhez nem kell kibontani őket.
