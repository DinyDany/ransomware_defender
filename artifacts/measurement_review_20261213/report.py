from analyze import root, here, js, rows, digest, dt, csvrows
from controller_measurements import MODES, MeasurementRequest
from controller_data import ResearchData
from datetime import timezone, timedelta
from pathlib import Path
from html import escape
from collections import Counter
import csv, os

dest = root/'logs/controller/exports/20261213_meresi_osszesites'
doc = root/'docs/meresi_eredmenyek_20261213.md'
dest.mkdir(exist_ok=True,parents=True)
items=js(here/'checks.json')
R={r['i']:r for r in items}
coverage=[(m['id'],p) for m in MODES for p in m['profiles']]
assert len(R)==len(items)==len(coverage)==24 and set(R)==set(range(1,25))
assert {(r['mode'],r['profile']) for r in items}==set(coverage)
assert len({r['source'][-8:] for r in items})==24
assert sum(r['forced'] for r in items)==4
assert all(not r['issues'] and r['quality']=='complete' and not r['ml']['unavailable'] for r in items)
fp=js(here/'before.json')
assert fp==js(here/'after.json')=={s:digest(root/s) for s in fp}
assert sum(r['file_events'][1] for r in items)==0
assert [r['i'] for r in items if r['terminated']]==[4,5,9]
assert all(r['ml']['maximum']<=.17 for r in items if r['n_features']==36 and r['ml']['n'])
assert all(r['dry'] for r in items if r['forced'])
assert all(r['worker']['allow']==r['worker']['n'] and r['simulator']['allow']==r['simulator']['n'] for r in items)
assert all(r['ml']['block']==sum(b['block'] for b in r['background'].values()) for r in items)
assert all(r['ml']['warn']==sum(b['warn'] for b in r['background'].values()) for r in items)
assert R[2]['holdout']['sha256']==R[3]['holdout']['sha256']!=R[8]['holdout']['sha256']
assert sum(r['files']['matches'] for r in items if 'files' in r)==425
for r in items:
    m=js(root/r['source']/'run_metadata.json')
    assert m['agent_stopped_by_script'] and m['repetitions']==1
    if 'files' in r:
        f=r['files']
        assert f['matches']==f['files_encrypted']==f['files_restored']==f['metadata_files'] and f['restore_successful']
        assert f['files_planned']==100
    if r['i'] in (3,8):
        x=js(here/f"holdout_verified_{r['i']}.json")
        assert x['confusion_matrix']==r['holdout']['matrix'] and x['threshold']==.5
    if r['i'] in (5,9):
        folder='encryption_test' if r['i']==5 else 'advanced_ransomware_like'
        meta=js(next((root/r['source']/folder).glob('*.json')))
        first=min(dt(x['encrypted_at']) for x in meta['encrypted_files'])
        r['elapsed_ms']=round((dt(r['immediate'][0]['action_completed_at'])-first).total_seconds()*1000)
    if r['mode']=='safe_suite' and r['file_heuristic']:
        procs={}
        records=[]
        for e in rows(root/r['source']/'events.jsonl'):
            p=e['payload']
            if e['eventType']=='sysmon_event':
                z=p['sysmon']
                if z['eventCode']==1 and z.get('image') and Path(z['image']).is_relative_to(root/r['runtime']/'simulator'):
                    assert z['processId'] not in procs
                    procs[z['processId']]=z
            if e['eventType']=='response_decision' and p.get('source')=='FILE_ACTIVITY_HEURISTIC':
                records.append((p['attribution']['best_candidate'],p['decision']))
        counts=Counter()
        for ca,decision in records:
            z=procs[ca['process_id']]
            assert z['image']==ca['image_path'] and z['commandLine']==ca['command_line']
            scenario=z['commandLine'].split('"')[-1].strip().split()[0].removesuffix('-worker')
            assert scenario in r['tests']
            counts[scenario,decision]+=1
        assert {k:v for (k,t),v in counts.items() if t=='block'}=={'controlled-real-encryption':5,'suspicious-rename':3,'suspicious-mass-write':1}
        assert len({k for (k,t) in counts if k.startswith('benign') and t=='warn'})==2

def local(utc):
    return dt(utc).astimezone(timezone(timedelta(hours=1))).isoformat(timespec='seconds')
def frac(n,d):
    return f'{n}/{d} ({100*n/d:.2f}%)'.replace('.',',')
def matrix(x):
    (tn,fp),(fn,tp)=x
    return [frac(tp,tp+fn),frac(fp,fp+tn)]
def count_scenarios(r,benign):
    if r['mode']!='safe_suite' or not r['agg']:return None
    return len({k.split(' / ')[0] for k in r['agg_blocks'] if k.startswith('benign')==benign})
def tabulate(r):
    a=r['agg'] or {}
    f=r.get('files',{})
    h=r.get('holdout',{})
    (tn,fp),(fn,tp)=h.get('matrix',[[None]*2]*2)
    return dict(sorszam=r['i'],meres=r['title'],profil=r['profile'],kezdes=local(r['start']),befejezes=local(r['end']),
        dry_run=r['dry'],kulon_beavatkozas_letiltva=r['forced'],adatminoseg=r['quality'],
        sysmon_esemenyek=r['sysmon_seen'],sysmon_keszultseg=r['readiness'],sysmon_255_a_mintaban=r['sysmon_255'],
        modell_mezok=r['n_features'],ml_dontes=r['ml']['n'],ml_warn=r['ml']['warn'],ml_block=r['ml']['block'],
        tesztfolyamat_ml_dontes=r['worker']['n']+r['simulator']['n'],tesztfolyamat_ml_warn=r['worker']['warn']+r['simulator']['warn'],
        tesztfolyamat_ml_block=r['worker']['block']+r['simulator']['block'],folyamatablak_warn=a.get('warn'),folyamatablak_block=a.get('block'),
        aggregalt_block_joindulatu_esetek=count_scenarios(r,True),aggregalt_block_gyanus_esetek=count_scenarios(r,False),
        fajlszabaly_block=sum(n for k,n in r['file_heuristic'].items() if k.startswith('block ')) if r['file_heuristic'] else None,
        igazolt_leallitas=r['terminated'],leallitas_forrasa=next((x['source'] for x in r['actions'] if x['real_action_result']=='controlled_test_process_terminated'),None),
        elso_fajltol_leallitasig_ms=r.get('elapsed_ms'),tervezett_fajl=f.get('files_planned'),titkositott=f.get('files_encrypted'),
        helyreallitott=f.get('files_restored'),sha256_egyezik=f.get('matches'),holdout_ablak=h.get('rows'),holdout_tp=tp,
        holdout_fp=fp,holdout_tn=tn,holdout_fn=fn,modell_sha256=r['model_sha256'],forras=r['source'])
csvfile=dest/'meresi_eredmenyek.csv'
with csvfile.open('w',newline='',encoding='utf-8-sig') as s:
    w=csv.DictWriter(s,fieldnames=list(tabulate(R[1])))
    w.writeheader()
    w.writerows(map(tabulate,items))
assert len(csvrows(csvfile))==24

html=[]
md=[]
def heading(t,level=2):
    html.append(f'<h{level}>{escape(t)}</h{level}>')
    md.append('#'*level+' '+t+'\n')
def para(t):
    html.append(f'<p>{escape(t)}</p>')
    md.append(t+'\n')
def table(headers,lines,links=False):
    html.append('<div class="scroll"><table><thead><tr>'+''.join(f'<th scope="col">{escape(h)}</th>' for h in headers)+'</tr></thead><tbody>')
    md.extend(['| '+' | '.join(headers)+' |','|'+'---|'*len(headers)])
    for fields in lines:
        assert len(fields)==len(headers)
        cells=[str(v) if v is not None else '–' for v in fields]
        content=list(map(escape,cells))
        if links:
            r=R[fields[0]]
            target=root/r['source']/'dashboard.html'
            assert target.is_file()
            path=Path(os.path.relpath(target,dest)).as_posix()
            content[-1]=f'<a href="{escape(path)}" target="_blank" rel="noopener noreferrer">{content[-1]}</a>'
        html.append('<tr>'+''.join(f'<td>{x}</td>' for x in content)+'</tr>')
        md.append('| '+' | '.join(cells)+' |')
    html.append('</tbody></table></div>')
    md.append('')

heading('Zsarolóvírus elleni védelem a helyi teszteken',1)
para('2026. december 13. · 8 mérési mód · 9 profil · 24 befejezett mérés')
para('A demonstrációban működik a tesztfolyamat leállítása. Teljes gépen egyelőre csak megfigyelést javaslok. A SILRAD v2 minden szimulátorhoz tartozó döntése engedélyező volt, miközben a modell a saját agentre is javasolt blokkolást.')
para('A vezérlő minden engedélyezett mód–profil párosát egyszer futtattam. Húsz mérés az eredeti beállításokkal készült. A csillagos négy futásban a két Enforced profilt külön másolatban, változatlan modellel és küszöbökkel, letiltott beavatkozással vizsgáltam. A teljes gépre kiterjedő leállítás hatása így ismeretlen. Valódi kártevőt és új tanítást nem használtam.')

heading('Mennyit sikerült megvédeni?')
para('A tesztfolyamat külön leállítási próbájában a fájlműveleti szabály állította le a SafeWorkert. A két aktív titkosítási próbában az egy folyamat eseményeit összesítő szabály kezdeményezte a beavatkozást. Az önálló SILRAD-modell egyik leállítást sem váltotta ki.')
def profile(i):
    return R[i]['profile']+(' *' if R[i]['forced'] else '')
def fileline(i):
    r=R[i]
    f=r['files']
    return ['Kontrollált' if i==5 else 'Haladó',profile(i),f"{f['files_encrypted']}/100",f["matches"],
            'igen' if r['terminated'] else 'letiltva', (f"{r['elapsed_ms']/1000:.2f} s".replace('.',',') if r['terminated'] else None)]
table(['Próba','Profil','Titkosítva','Helyreállítva','Leállítás','Eltelt idő'],[fileline(i) for i in [5,9,10,21,6,22]])
para('A két aktív próbában 88, illetve 87 fájl maradt titkosítatlan. A kontrollált próba elérte a 15 fájlos célt. Az eltelt időt az első fájl titkosításától a leállítás befejezéséig mértem. A dolgozófolyamat beállított késleltetése 50 ms volt.')
para('Mind a hat próbában a szimulátor végezte a helyreállítást. A 425 érintett tesztfájl SHA-256 lenyomata egyezett a mentésével. Ez a tesztkörnyezet visszaállítását igazolja. A többi próba szintetikus fájljai az elkülönített munkakönyvtárakban maradhatnak.')

heading('Melyik réteg ismerte fel a tesztet?')
para('A biztonságos csomag három gyanús esetet tartalmazott (tömeges írás, átnevezés, titkosítás) és három jóindulatút (kis fájlművelet, szerkesztés, mentés). Egy esetet rétegenként egyszer számoltam, ha legalább egy blokkolási javaslat érkezett. A számpárok első tagja a jelzett gyanús esetek száma, a második a tévesen jelzett jóindulatúaké.')
def pair(x,y):
    return f'{x} / {y}'
table(['Profil','SILRAD önállóan','Folyamatonkénti összesítés','Fájlszabályok'],
      [[profile(i),'0 / 0',pair(count_scenarios(R[i],False),count_scenarios(R[i],True)) if R[i]['agg'] else None,
        '3 / 0' if R[i]['file_heuristic'] else None] for i in [11,13,14,12,1]])
para('A vonás az adott döntési réteg hiányát jelöli. A DemoSafe, QuietMonitoring és Research fájlszabályai mindhárom gyanús esetre blokkolást javasoltak, szerkesztésre és mentésre figyelmeztettek. A fájlműveleteket a naplóban megnevezett legvalószínűbb folyamathoz rendeltem, a folyamatindítással egyeztetve. Ez közvetett hozzárendelés.')
para('Az összesítő szabály három profilban minden jóindulatú esetre is blokkolást javasolt. A DemoSafe összesítése csak a titkosításra adott ilyen jelzést. Egyik biztonságos csomagban sem történt tényleges leállítás.')

heading('A SILRAD-modellek helyi viselkedése')
para('A v2 tesztfolyamataira összesen 394 döntés született. A biztonságos csomagban 168, a két haladó próbában egyenként 113. Mind engedélyező volt. A hat alapesetben azonos volt a legmagasabb pontszám (0,6525), a figyelmeztetési küszöb 0,6926, a blokkolási küszöb 0,7752. A küszöb egyszerű csökkentése ezeknél a maximumoknál a jóindulatú eseteket is érintené.')
para('A három szimuláció során 63 blokkolási javaslat más folyamatokra érkezett. Ebből 45 a Windows Defenderre (MsMpEng.exe), 11 a saját agentre, 7 további programokra vonatkozott. Ezek ismétlődő döntések lehetnek. A háttérfolyamatokhoz nincs ellenőrzött címke, így ebből általános tévesriasztási arány nem számolható.')
para('A kilenc időzített megfigyelés egyenként 30 másodpercig tartott. A v2 mindkét profilban figyelmeztetett a saját agentre, a SilradProcessEventsEnforced másolatában egy blokkolást is javasolt rá. A többi profilban a megfigyelés alatt nem volt blokkolási javaslat.')
para('A korábbi, 36 mezős modell 25 546 helyi döntésének legmagasabb pontszáma 0,17 volt, a figyelmeztetési küszöb 0,40. A DemoSafe csomag 2738 bemenetén kilenc mező minden esetben kívül esett a SILRAD tanítóadatok tartományán. A ProcessId például a tanítóadatokban −0,277 és 0,271 között volt, helyben 836 és 24 024 között. A bemenetek kódolását az eredeti átalakítással kell egyeztetni, mielőtt az offline arányokból helyi működésre következtetnénk.')

heading('Elkülönített fájlműveleti tesztadatok')
para('A holdout a külön fájlműveleti modellt értékeli 0,50-es küszöbbel. Két gyűjtésben egyenként 12 szimulált eset futott. Az első gyűjtés 36 ablakát a mentett értékelés használta fel. Az azonos SHA-256 lenyomatú adatokat csak egyszer számoltam. A második gyűjtés 35 új ablakot adott.')
table(['Értékelés','Felismert gyanús','Kihagyott gyanús','Téves pozitív'],[
    ['Mentett minta',frac(6,14),8,'0/22'],['Új minta',frac(5,14),9,'0/21'],['Együtt',frac(11,28),17,'0/43']])
para('A modell a tömeges írás 7 ablakából 5-öt, az átnevezés 9 ablakából 6-ot, a titkosítás 12 ablakából egyet sem ismert fel. Ugyanazon adatokon a fájlszabályok 16/28 gyanús ablakra javasoltak blokkolást, ebből 10 titkosítás volt. A 43 jóindulatú ablakra 26 figyelmeztetést és nulla blokkolási javaslatot adtak.')
para('A két értékelést a mentett modellel újraszámoltam. Az eredmények egyeztek. Egy esethez több összefüggő ablak tartozhat. Az elérhető tanítási napló és a tesztadatok között nincs közös futásazonosító. Az eredeti tanítóhalmaz teljes összetétele nem ellenőrizhető. A kis mintán mért nulla téves pozitívból éles környezetre nem lehet garanciát adni.')

heading('Külön ellenőrzés a SILRAD adathalmazon')
o=js(here/'offline.json')
table(['Modell és döntési szint','Egység','Felismert rosszindulatú','Téves pozitív'],[
    [name,unit,*matrix(x['confusion_matrix'])] for name,unit,x in [
        ('36 mező, 0,30','esemény',o['legacy']['0.3']),('36 mező, 0,60','esemény',o['legacy']['0.6']),
        ('v1, blokkolás','folyamatcsoport',o['v1']['block']),('v2, blokkolás','folyamatcsoport',o['v2']['block']),
        ('v2, legalább figyelmeztetés','folyamatcsoport',o['v2']['warn'])]])
para('A 36 mezős modell 156 841 tesztsort értékelt. A 0,30 az offline ellenőrzés, a 0,60 a helyi blokkolási javaslat küszöbe. A v1 a közzétett tesztfelosztást használja a tanítóadatokban is előforduló folyamatazonosítók nélkül. A v2 az egyesített állomány rétegzett 60/20/20-as felosztását használja (tanítás, kalibráció, teszt, 42-es véletlenmag). Folyamatcsoportonként a legnagyobb ablakpontszám számít. Az eltérő felosztások miatt ez nem közvetlen modellverseny.')
para('A v2 193 tesztcsoportjából 93 eseménykód-sorozata megegyezett egy tanítási vagy kalibrációs sorozattal. Az ismétlések utólagos kizárásával 14/43 rosszindulatú és 2/57 jóindulatú csoport érte el a blokkolási küszöböt. Ez érzékenységi vizsgálat ugyanazon tesztadatokon.')
study=js(root/'artifacts/controller_runs/20261209_005451_ce506f81/report.json')
check=js(here/'cluster_check.json')
assert check['verified'] and check['model_sha256']==study['model_sha256']!=o['v2']['sha256']
assert study['complete_sequence_overlap']==0 and check['matrices']['test_selected']==[[125,0],[62,3]]
assert check['matrices']['test_reference']==[[125,0],[60,5]]
para('Ugyanezen SILRAD-adatokon külön ellenőriztem egy korábbi kísérlet mentett, v2_cluster nevű modelljét is (20261209_005451_ce506f81). Ott az azonos teljes sorozatok már a felosztáskor egyben maradtak. A kísérleti modell 3/65, a hozzá tartozó referencia 5/65 rosszindulatú csoportot ismert fel, mindkettőnél 0/125 téves pozitív mellett. Az agentben használt v2 ettől különböző modell. A kísérlet nem indokol modellcserét.')

heading('Az eredmények ellenőrzése')
para('A 24 mérés során 31 583 Sysmon-eseményt rögzített az agent. A napló emelt jogosultsággal olvasható volt. A rövid megfigyeléseknél és a mentett értékelésnél több eseménytípus hiányzott a mintából, ezért a készültség részleges. A két holdout-gyűjtésnél a készültségi ellenőrzés elérte az 5000 eseményes mintahatárt.')
para('A 10b0f831 végű mérés alatt 303 darab 255-ös Sysmon-hiba jelezte a törölt fájlok archiválásának letiltását a Sysmon könyvtár tulajdonosa miatt. A 23-as törlési események olvashatók voltak. A helyi beállításokat nem módosítottam.')
para('A leállítási naplók feldolgozatlan vagy eldobott eseményt nem jeleztek. Ez csak az agenthez beérkezett adatokra vonatkozik. A fájlfigyelő az elkülönített mappa mellett az alapértelmezett tesztmappát is figyelte, onnan nem került esemény a mintába. A 349 exportált fájl ellenőrzőösszege egyezett a jegyzékével. A modellek és az eredeti profilok lenyomata változatlan maradt.')
heading('A beépített riportok értelmezése',3)
para('A 88af66ee végű mérés automatikus értékelése a tömeges írást és az átnevezést sikeres felismerésként tünteti fel. Az időbeli egyezés más folyamatok döntéseit is bevonja. Az összesítés a tesztprogram elérési útját, a Sysmon folyamatindítását, a ProcessGuid és a PID értékét egyezteti. A két esetben így nem igazolható v2-es találat.')
para('Az összes haladó próba sikeres minősítést kapott. Ez a szimuláció és a helyreállítás sikerét jelzi. A v2-es futásokban a korábbi modellhez készült SafeWorker-kimutatás üres maradt, a döntéseket az eseménynaplóból ellenőriztem.')
para('A 42792bd3 végű próbában az általános válaszriport nulla leállítást mutat. A művelet a belső teszteset azonosítójával szerepelt. A műveleti napló, a külön leállítási riport és a szimulátor ugyanazt a leállítást igazolta. A 0c52bd5f végű esetben a már befejezett folyamatra érkező ismételt kérés nem számít újabb leállításnak.')
para('A két holdout-értékelés eredményfájlja a mérés saját munkakönyvtárában megvan, az archívumból hiányzik. Az első gyűjtés összesítője 35 sort mutat, a végleges CSV 36-ot. Az értékeléshez a végleges fájlokat használtam.')
heading('Javasolt sorrend',3)
para('Elsőként a teszteset és a döntést kiváltó folyamat összerendelését, majd az exportot érdemes javítani. Ezután azonos tesztfelosztáson, a modelleket és a szabályokat külön értékelve célszerű mérni. A téves jelzéseket hosszabb jóindulatú megfigyelésekkel, a megállítást ismételt, elkülönített szimulációkkal lehet tovább vizsgálni. AvosLocker vagy más valódi zsarolóvírus elleni hatékonyságot ezek a próbák nem igazolnak.')

heading('A 24 mérés jegyzéke')
para('A futások a logs/runs könyvtárban az azonosító utolsó nyolc karakterével kereshetők. Az ML-oszlopok az összes folyamat modelljavaslatait mutatják. A leállítás oszlop csak igazolt beavatkozást tartalmaz. A csillag külön beállított DryRun módot jelöl.')
registro=[]
for mode,p in coverage:
    r=next(r for r in items if r['mode']==mode and r['profile']==p)
    registro.append([r['i'],r['title'],profile(r['i']),r['ml']['warn'],r['ml']['block'],r['terminated'],r['source'][-8:]])
table(['Sorszám','Mérés','Profil','ML figyelmeztetés','ML blokk','Leállítás','Azonosító'],sorted(registro),True)

page='''<!doctype html>
<html lang="hu"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Mérési eredmények • 2026. december 13.</title>
<style>
*{box-sizing:border-box}
body{margin:0;color:#17283a;background:white;font:16px/1.53 "Segoe UI",Arial,sans-serif}
main{max-width:1220px;margin:auto;padding:2.4rem clamp(1rem,3vw,3rem) 4rem}
h1,h2,h3{line-height:1.21;break-after:avoid}
h1{font-size:clamp(1.7rem,3vw,2.4rem);margin:.1rem 0 .4rem;letter-spacing:-.03em}
h1+p{color:#425d72;margin:0 0 1.6rem}
h1+p+p{font-size:1.15rem;font-weight:600;max-width:85ch}
h2{font-size:1.42rem;border-top:1px solid #cbd6e1;margin:2.1rem 0 .75rem;padding-top:1.35rem}
h3{font-size:1.1rem;margin:1.3rem 0 .6rem}
p{max-width:98ch;margin:.7rem 0}
.scroll{overflow-x:auto;margin:1.2rem 0}
table{width:100%;border-collapse:collapse;line-height:1.45;font-size:.925rem;font-variant-numeric:tabular-nums}
th,td{text-align:left;padding:.62rem .8rem;border-bottom:1px solid #dfe6ed;white-space:nowrap}
th{font-weight:600;background:#eff4f8;color:#233f55;border-bottom-color:#b9c9d8}
tr:hover{background:#f6fafc} a{color:#054b89;text-underline-offset:.18em}
.scroll:last-child table{font-size:.865rem}
.scroll:last-child :is(th,td):is(:nth-child(4),:nth-child(5),:nth-child(6)){text-align:right}
@media print{
@page{size:A4 landscape;margin:12mm} main{max-width:none;padding:0}
body{font-size:10pt}p{max-width:none}.scroll{overflow:visible}
table,.scroll:last-child table{font-size:9pt}th,td{padding:4pt}
tr{break-inside:avoid}h2:last-of-type{break-before:page}
}
</style></head><body><main>'''+'\n'.join(html)+'''</main>
<script>
if (location.protocol !== "file:") {
  for (const link of document.querySelectorAll("a")) link.replaceWith(link.textContent)
}
</script></body></html>'''
outfile=dest/'meresi_osszesites.html'
outfile.write_text(page,encoding='utf-8')
doc.write_text('\n'.join(md).strip()+'\n',encoding='utf-8')
from html.parser import HTMLParser
class Check(HTMLParser):
    def __init__(self):
        super().__init__()
        self.links=[]
    def handle_starttag(self,tag,attrs):
        if tag=='a':
            a=dict(attrs)
            assert a['target']=='_blank' and a['rel']=='noopener noreferrer'
            self.links.append((dest/a['href']).resolve())
parser=Check()
parser.feed(outfile.read_text(encoding='utf-8'))
assert len(parser.links)==24 and parser.links==[root/r['source']/'dashboard.html' for r in items]
viewer=ResearchData(root)
catalog={e['path'] for e in viewer.catalog(refresh=True)}
assert all(f.relative_to(root).as_posix() in catalog for f in [outfile,doc,csvfile]+parser.links)
assert {r['source'] for r in items}<={e['path'] for e in viewer.runs()}
assert [r['forras'] for r in csvrows(csvfile)]==[r['source'] for r in items]
print('Checked 24 pairs, reports, catalog, CSV, hashes, actions and image paths.')
