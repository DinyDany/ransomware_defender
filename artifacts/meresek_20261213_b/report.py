from verify import *
from html import escape
from datetime import datetime, timedelta, timezone
import os

out=root/'logs/controller/exports/20261213_220706_meresi_osszesites'
doc=root/'docs/meresi_eredmenyek_20261213_esti.md'
D={x['i']:x for x in js(here/'validated.json')}
replay=read(25,'silrad_replay_report')
scores=js(here/'offline.json')
extra=js(here/'cluster_check.json')
sim=[1,6,22]
active=[4,5,9]
suites=[11,13,14,12,1]
adv=[5,9,10,21,6,22]
observations=[15,17,18,19,20,16,23,7,24]
def pct(x,y,prec=2):
    if not y:return '–'
    return ('%.*f'%(prec,x*100/y)).replace('.',',')+'%'
def frac(x,y):
    return f'{x}/{y} ({pct(x,y)})'
def dec(x,dig=2):
    return ('%.*f'%(dig,x)).replace('.',',')
def ts(s):
    return dt(s).astimezone(timezone(timedelta(hours=1))).strftime('%H:%M:%S')
def label(i):
    return runs[i]['profile']+(' *' if runs[i].get('forced_dry') else '')
def simval(r,key):
    return sum(r[z][key] for z in ('worker','simulator'))
def source(i):
    return next((a['source'] for a in D[i]['actions'] if a['real_action_result']=='controlled_test_process_terminated'),'')
def safehits(i,key):
    r=D[i]
    if key=='agg' and not r['agg'] or key=='file' and not r['file_heuristic']:return '–'
    rows=r['suite']
    flags={s: (t['ml'].get('block',0) if key=='ml' else t['aggregate_block' if key=='agg' else 'file_block'])>0 for s,t in rows.items()}
    for b in [True,False]:assert sum(s.startswith('benign')==b for s in rows)==3
    return ' / '.join(str(sum(val for s,val in flags.items() if s.startswith('benign')==b)) for b in (False,True))

def mat(a):
    (tn,fp),(fn,tp)=a
    return [frac(tp,tp+fn),str(fn),frac(fp,fp+tn)]
def plus(matrices):
    return [[sum(m[i][j] for m in matrices) for j in (0,1)] for i in (0,1)]
def csvfile(name,data):
    with (out/name).open('w',encoding='utf-8-sig',newline='') as f:
        writer=csv.DictWriter(f,fieldnames=data[0].keys(),delimiter=';')
        writer.writeheader()
        writer.writerows(data)
def record(i):
    d=folder(i)
    m=read(i,'run_metadata')
    c=read(i,'controller_measurement')
    r=D.get(i,{})
    a=r.get('agg') or {}
    h=r.get('holdout',{})
    f=r.get('files',{})
    p=read(i,'silrad_replay_report') if i>=25 else {}
    (tn,fp),(fn,tp)=h.get('matrix',p.get('block_matrix',[[None,None],[None,None]]))
    return dict(sorszam=i,mod=c['mode'],profil=c['profile'],kezdes=m['started_at'],vege=m['finished_at'],
        dry_run=m['dry_run'],kulon_letiltva=r.get('forced',False),adatminoseg=m['data_quality'],sysmon_esemeny=r.get('sysmon_seen'),
        sysmon_keszultseg=r.get('readiness'),sysmon_255=r.get('sysmon_255'),modell=c['representation'],
        ml_osszes=r.get('ml',{}).get('n'),ml_warn=r.get('ml',{}).get('warn'),ml_block=r.get('ml',{}).get('block'),
        szimulator_ml_osszes=simval(r,'n') if r else None,szimulator_ml_warn=simval(r,'warn') if r else None,
        szimulator_ml_block=simval(r,'block') if r else None,osszesito_warn=a.get('warn'),osszesito_block=a.get('block'),
        fajlszabaly_block=sum(n for k,n in r.get('file_heuristic',{}).items() if k.startswith('block ')) if r.get('file_heuristic') else None,
        igazolt_leallitas=r.get('terminated',0),riport_leallitas=r.get('report_terminations'),
        leallitas_forrasa=source(i) if r else '',elso_fajltol_leallasig_ms=r.get('elapsed_ms'),
        tervezett_fajl=f.get('files_planned'),titkositott=f.get('files_encrypted'),helyreallitott=f.get('files_restored'),sha256_egyezik=f.get('matches'),
        holdout_ablak=h.get('rows'),holdout_sha256=h.get('sha256'),visszajatszas_csoport=p.get('selected_group'),
        csoportok=p.get('groups'),esemenyek=p.get('events'),ablakok=p.get('windows'),tp=tp,fp=fp,tn=tn,fn=fn,
        modell_sha256=c['model_sha256'],forras=runs[i]['source'],meresazonosito=d.name)
html=[]
md=[]
def title(text,level=2):
    html.append(f'<h{level}>{escape(text)}</h{level}>')
    md.extend(['#'*level+' '+text,''])
def para(text):
    html.append('<p>'+escape(text)+'</p>')
    md.extend([text,''])
def table(head,data,links=False):
    html.append('<div class="scroll"><table><thead><tr>'+''.join('<th scope="col">'+escape(s)+'</th>' for s in head)+'</tr></thead><tbody>')
    md.extend(['| '+' | '.join(head)+' |','|'+'---|'*len(head)])
    for item in data:
        assert len(item)==len(head)
        vals=[str(v) for v in item]
        cells=['<td>'+escape(v)+'</td>' for v in vals]
        if links:
            i=int(item[0])
            file=folder(i)/'dashboard.html'
            assert file.is_file()
            url=Path(os.path.relpath(file,out)).as_posix()
            cells[-1]=f'<td><a href="{escape(url)}" target="_blank" rel="noopener noreferrer">{escape(vals[-1])}</a></td>'
            vals[-1]=f'[{vals[-1]}](../{runs[i]["source"]}/dashboard.html)'
        html.append('<tr>'+''.join(cells)+'</tr>')
        md.append('| '+' | '.join(vals)+' |')
    html.append('</tbody></table></div>')
    md.append('')
def resultrow(i):
    x=record(i)
    suffix=x['meresazonosito'][-8:] if i<25 else x['meresazonosito'].split('_')[2]
    text=read(i,'run_metadata')['measurement_type']
    if i>=25:text='SILRAD · '+(x['visszajatszas_csoport'] or 'teljes')
    return [i,ts(runs[i]['at']),text,label(i),x['adatminoseg'],x['igazolt_leallitas'],suffix]
def check():
    assert len(D)==24 and len(runs)==27
    assert len({r["source"] for r in runs.values()})==27
    assert all(r['data_quality']=='complete' for r in map(lambda i:read(i,'run_metadata'),runs))
    assert all(not x['issues'] and x['quiescent']=='drained' for x in D.values())
    assert all(D[i]['files']['matches']==D[i]['files']['files_encrypted']==D[i]['files']['files_restored'] for i in adv)
    assert all(x['dry'] or i in active+ [19,20] for i,x in D.items())
    assert all(x['terminated']==int(i in active) for i,x in D.items())
    assert all(D[i]['terminated']==0 for i in observations)
    assert all(D[i]['files']['files_planned']==100 for i in adv)
    assert source(4)=='FILE_ACTIVITY_HEURISTIC'
    assert all(source(i)=='SILRAD_PROCESS_WINDOW_AGGREGATION' for i in [5,9])
    assert all(D[i]['ml']['block']==sum(b['block'] for b in D[i]['background'].values()) for i in sim)
    assert all(simval(D[i],'allow')==simval(D[i],'n') and simval(D[i],'n') for i in sim)
    assert all(not D[i]['holdout']['overlap'] for i in [2,3,8])
    assert all(D[i]['suite'].keys()==D[i]['scenario_ml'].keys() for i in suites)
    assert all(not D[i]['file_per_scenario'].get('unknown') for i in suites)
    assert all(D[i]['ml']['unavailable']==0 for i in D)

def compose():
    check()
    out.mkdir(parents=True,exist_ok=True)
    order=[25,26,27]+suites+[2,3,8,4]+adv+observations
    assert len(set(order))==len(order)==27
    csvfile('meresi_eredmenyek.csv',[record(i) for i in order])
    csvfile('tesztesetek.csv',[dict(profil=label(i),forgatokonyv=k,riport_allapot=t['verdict'],
        idoszak_block=t['reported_block'],szimulator_ml_dontes=t['ml']['n'],szimulator_ml_warn=t['ml']['warn'],szimulator_ml_block=t['ml']['block'],
        szimulator_maximum=t['ml']['maximum'],osszesito_block=t['aggregate_block'] if D[i]['agg'] else None,
        fajlszabaly_block=t['file_block'] if D[i]['file_heuristic'] else None,meres=folder(i).name) for i in suites for k,t in D[i]['suite'].items()])
    csvfile('holdout_ertekeles.csv',[dict(meres=folder(i).name,forgatokonyv=k,tn=m[0][0],fp=m[0][1],fn=m[1][0],tp=m[1][1]) for i in (3,8) for k,m in D[i]['holdout']['by_scenario'].items()])
    for i in (3,8):
        f=root/D[i]['runtime']/'logs/file_activity_model_holdout_report.json'
        assert js(f)['measurement_id']==folder(i).name
        (out/f'holdout_{i}.json').write_bytes(f.read_bytes())
    title('A védelem mérési eredményei',1)
    para('2026. december 13. 23:07–23:41 · 9 mérési mód · 9 profil · 25 mód–profil párosítás · 27 futás')
    para('A teljes gépen az automatikus folyamatleállítást kikapcsolva hagynám. A SILRAD v2 66 címkézett rosszindulatú csoportból 25-re javasolt blokkolást, 127 jóindulatúból kettőre tévesen. A helyi tesztfolyamatok sikeres leállítását a fájlműveleti és az összesítő szabályok indították.')
    para('Minden futás befejeződött. A két teljes gépes Enforced profil négy, csillaggal jelölt mérésénél külön másolatban letiltottam a beavatkozást. A teljes gépes leállítás hatása ezért ismeretlen. A másik 21 párosítás eredeti profilbeállításokkal futott. Két további mérésben egyenként ismételtem meg egy rosszindulatú és egy jóindulatú csoport visszajátszását. Valódi kártevőt nem futtattam.')
    title('Mi állította le a tesztfolyamatot?')
    para('A külön leállítási próbában a fájlrendszer eseményeit értékelő szabály állította le a SafeWorkert. A két beavatkozással futó titkosítási próbában a folyamat eseményeit időablakban összesítő szabály adta a leállítási döntést. Ezt a műveleti napló, a tesztfolyamat azonosítója és a szimulátor eredménye alapján ellenőriztem.')
    table(['Próba','Profil','Titkosítva','Helyreállítva','Leállítás','Idő az első fájltól'],[
        ['Kontrollált' if i==5 else 'Haladó',label(i),str(D[i]['files']['files_encrypted'])+'/100',D[i]['files']['matches'],
         'igen' if D[i]['terminated'] else 'letiltva',dec(D[i]['elapsed_ms']/1000)+' s' if D[i].get('elapsed_ms') else '–'] for i in adv])
    para(f"Mindkét aktív titkosítási próbában 100-ból {100-D[5]['files']['files_encrypted']} tesztfájl maradt titkosítatlan. A kontrollált próba elérte a legfeljebb 15 fájlos célt. A beállított késleltetés 50 ms volt. Az időt az első fájl titkosításától a leállítás befejezéséig mértem.")
    para(f"A fenti hat próbában a szimulátor állította vissza az érintett {sum(D[i]['files']['matches'] for i in adv)} tesztfájlt. Mindegyik SHA-256 lenyomata egyezett a hozzá tartozó mentéssel. A helyreállítás a szimulátor mentéseire épült, ebből az agent önálló adatmentési képessége nem következik.")
    sets=js(here/'suite_artifacts.json')
    assert all(x['generated']==x['backups']==x['metadata'] for x in sets)
    para(f"Az öt biztonságos csomag és a két holdout-gyűjtés külön munkakönyvtáraiban további {sum(x['generated'] for x in sets)} szintetikus tesztfájl maradt a hozzájuk tartozó mentésekkel. Ezek a forgatókönyvek nem futtatnak automatikus helyreállítást. Felhasználói dokumentumok nem voltak a teszt célkönyvtáraiban.")
    para('A haladó szimulációban az IsolatedLabObserveOnly a 13. fájl után, az IsolatedLabEnforced külön másolata a 12. fájl után javasolt először blokkolást. A beavatkozás mindkét esetben le volt tiltva. Ezeket a jelzéseket nem számoltam sikeres leállításnak.')
    title('SILRAD v2 a címkézett teszthalmazon')
    para(f"A {replay['source_file']} állományból a mentett felosztás {replay['groups']} tesztcsoportját játszottam vissza, összesen {replay['events']:,} eseménnyel. A C# agent döntése mind a {replay['windows']:,} ablakban egyezett az offline kiértékelés eredményével. Csoportonként a legmagasabb döntési szint számít. Az egyedi próbákat kihagytam az összesített arányokból.".replace('49,916','49 916').replace('6,169','6 169'))
    table(['Döntési szint','Küszöb','Felismert rosszindulatú','Kihagyott','Téves pozitív'],[
        ['Legalább figyelmeztetés',dec(replay['warn_threshold'],4),*mat(replay['signal_matrix'])],
        ['Blokkolási javaslat',dec(replay['block_threshold'],4),*mat(replay['block_matrix'])]])
    para('A 66 rosszindulatú csoportból 25 elérte a blokkolási szintet, további 18 csak figyelmeztetést kapott, 23 jelzés nélkül maradt. A 27 blokkolási javaslatból 25 volt helyes (92,59%). A külön visszajátszott T001 rosszindulatú csoport figyelmeztetést kapott, a jóindulatú T003 engedélyezést. A két téves blokkolás a T104 és a T168 csoporthoz tartozott.')
    para('A helyesen blokkolásra javasolt 25 csoportból 23 az első értékelési ponton, a 8. eseménynél, kettő a 16. eseménynél érte el a küszöböt. A két téves blokkolás is a 8. eseménynél jelentkezett. Az eseménysorszámokból nem számolható ki a leállításig eltelt idő vagy a megóvott fájlok száma.')
    para('A v2 az adatokat rétegzett felosztással 60% tanító-, 20% kalibrációs és 20% tesztadatra bontja. A véletlenmag értéke 42. Azonosító szerint különálló csoportoknak is lehet azonos eseménykód-sorozatuk. A 193 tesztcsoportból 93 esetben ugyanaz az eseménysorozat előfordult a tanító- vagy a kalibrációs részben is. Ezeket kizárva 14/43 rosszindulatú (32,56%) és 2/57 jóindulatú (3,51%) csoport érte el a blokkolási küszöböt. Ez utólagos részhalmazvizsgálat.')
    para('A T166 csoport egymaga 5 076 ablakot adott a 6 169-ből. Az ablakok számával súlyozott találati arányt ezért egyetlen hosszú folyamat erősen befolyásolná. A v2 modell adatlapja szerint az adatok korábbi v1-értékelésben is szerepeltek. A visszajátszás az eredmény megismételhetőségét ellenőrzi.')
    title('Helyi tesztek és háttérfolyamatok')
    total=sum(simval(D[i],'n') for i in sim)
    outside=sum(D[i]['ml']['block'] for i in sim)
    own=sum(D[i]['background'].get('agent',{}).get('block',0) for i in sim)
    defender=sum(D[i]['background'].get('MsMpEng.exe',{}).get('block',0) for i in sim)
    para(f"A v2 biztonságos tesztcsomagjában és a két haladó v2 mérésben összesen {total} döntés vonatkozott a szimulátor és a tesztfolyamat eseményeire. Mind engedélyező volt. A {outside} blokkolási javaslat más folyamatokra érkezett, ebből {defender} a Windows Defenderre és {own} a saját agentre. A javaslatok ismétlődhetnek. Címkézetlen háttérforgalomból tévespozitív-arányt nem számoltam.")
    table(['Profil','SILRAD-modell','Folyamatonkénti összesítés','Fájlszabályok'],[[label(i),safehits(i,'ml'),safehits(i,'agg'),safehits(i,'file')] for i in suites])
    para('A számpárok bal oldalán a három gyanús tesztesetből blokkolásra javasolt esetek száma áll, jobb oldalán a három jóindulatúból tévesen blokkolásra javasoltaké. A vonás hiányzó döntési réteget jelöl. Minden forgatókönyvet egyszer számoltam. A fájlszabályoknál a legvalószínűbb folyamatot a Sysmon folyamatindításával egyeztettem, így a hozzárendelés közvetett.')
    para('A DemoSafe, QuietMonitoring és Research profilok fájlszabályai mindhárom gyanús esetet eltalálták. A szerkesztés és a mentés figyelmeztetést kapott. A QuietMonitoring, Research és IsolatedLabObserveOnly összesítő szabálya mindhárom jóindulatú tesztre is blokkolást javasolt. A DemoSafe összesítése csak a kontrollált titkosításra jelzett blokkolást.')
    para('A v2 tesztcsomagban a tömeges írásra és az átnevezésre sikeres, a kontrollált titkosításra részleges eredményt írt az alapriport. A forgatókönyvekkel egy időben más programok is futottak. A szimulátor és a SafeWorker saját döntései alapján a modell a három gyanús esetből egyet sem jelzett. Mind a hat eset legnagyobb pontszáma 0,6525 volt. Ebből a hat maximumból egyetlen alacsonyabb küszöbbel sem választhatók szét a gyanús és a jóindulatú esetek.')
    legacy=[r for r in D.values() if r['n_features']==36]
    para(f"A 36 mezős SILRAD-modell 25 511 helyi döntésének legmagasabb pontszáma {dec(max(r['ml']['maximum'] or 0 for r in legacy))}. A profilok figyelmeztetési küszöbe {dec(legacy[0]['warn_cut'])}. A teljes gépes és a mappára korlátozott profilok eltérő eseményhalmazokat figyelnek.")
    ranges=js(here/'distribution.json')
    missing=sum(x['out_of_range']==ranges['local'] for x in ranges['features'].values())
    pid=ranges['features']['ProcessId']
    para(f"A DemoSafe csomag {ranges['local']} bemenetét a 36 mezős modell {ranges['train']} soros tanítóállományával vetettem össze. {missing} mező minden helyi értéke a tanítási tartományon kívül volt. A ProcessId például a tanításkor {dec(pid['train_min'],3)} és {dec(pid['train_max'],3)}, helyben {int(pid['local_min'])} és {int(pid['local_max'])} közé esett. Az eredeti vektorizálás egyezését ellenőrizni kell. Az eltérés önmagában nem bizonyítja az alacsony pontszámok okát.")
    title('Időzített megfigyelés')
    table(['Profil','Sysmon-esemény','ML-döntés','Figyelmeztetés','Blokkolási javaslat','Leállítás'],[[label(i),D[i]['sysmon_seen'],D[i]['ml']['n'],D[i]['ml']['warn'],D[i]['ml']['block'],D[i]['terminated']] for i in observations])
    para('Mindegyik profilban 30 másodperc volt a megfigyelési idő. Az egyes időszakok háttérterhelése eltért. A SilradProcessEvents megfigyelése alatt a saját agentre egy figyelmeztetés és két blokkolási javaslat érkezett. Ezek pontozási eredmények. A folyamatleállítás további ellenőrzéseken múlik.')

    assert D[24]['sysmon_seen']==1 and D[24]['ml']['n']==0 and js(root/'config/silrad_process_events_v2.json')['min_events']==8
    para('A 24. mérésben a SilradProcessEventsEnforced másolata egyetlen Sysmon-eseményt kapott. A v2 modell egy folyamathoz legalább nyolc eseményt igényel. Ez a próba az adatfogadást igazolja, felismerési eredménye nem értékelhető.')
    title('Külön fájlműveleti modell')
    hold=[D[i]['holdout'] for i in [3,8]]
    summed=plus([a['matrix'] for a in hold])
    para(f"A két gyűjtésben egyenként 12 teszteset futott. Az első gyűjtés {hold[0]['rows']} ablakát a mentett értékelés változatlanul használta fel. A második {hold[1]['rows']} új ablakot adott. Az adatok SHA-256 lenyomatát és a futásazonosítókat ellenőriztem. Az értékelés a külön fájlműveleti modellre vonatkozik, 0,50-es küszöb mellett.")
    table(['Értékelés','Felismert gyanús','Kihagyott','Téves pozitív'],[['Mentett holdout',*mat(hold[0]['matrix'])],['Új holdout',*mat(hold[1]['matrix'])],['Együtt',*mat(summed)]])
    breakdown={k:plus([a['by_scenario'][k] for a in hold]) for k in ('suspicious-mass-write','suspicious-rename','controlled-real-encryption')}
    def hits(k):
        x=breakdown[k][1]
        return f'{x[1]}/{sum(x)}'
    para(f"A tömeges írásnál {hits('suspicious-mass-write')}, átnevezésnél {hits('suspicious-rename')}, kontrollált titkosításnál {hits('controlled-real-encryption')} volt a felismert gyanús ablakok aránya. Egy forgatókönyvhöz több, egymással összefüggő ablak tartozhat.")
    hs={j:sum((Counter(a['heuristic'][j]) for a in hold),Counter()) for j in ('0','1')}
    para(f"Ugyanezen ablakok közül a fájlszabályok {hs['1']['block']}/{sum(hs['1'].values())} gyanúsra és {hs['0']['block']}/{sum(hs['0'].values())} jóindulatúra javasoltak blokkolást. A jóindulatú ablakok közül {hs['0']['warn']} figyelmeztetést kapott. A mintaméret és az ablakok közötti függés miatt az éles tévesriasztási arány ebből nem becsülhető megbízhatóan.")
    para('A két holdout eredményét újraszámoltam a mentett modellel. Mindkét hibamátrix egyezik az eredetivel. A helyi tanítási napló 20 és 26 mezős sorokat is tartalmaz. Az átfedésvizsgálat ezért a közös run_id oszlopból dolgozott. Az elérhető naplóban nem volt egyezés a két új gyűjtés azonosítóival. Ez az ellenőrzés az eredeti tanítóhalmaz teljes összetételét nem igazolja.')
    title('Korábbi modellek ellenőrzése')
    table(['Modell','Egység','Felismert rosszindulatú','Kihagyott','Téves pozitív'],[
        ['36 mező, 0,30','esemény',*mat(scores['legacy']['0.3']['confusion_matrix'])],
        ['36 mező, 0,60','esemény',*mat(scores['legacy']['0.6']['confusion_matrix'])],
        ['v1, blokkolás','folyamatcsoport',*mat(scores['v1']['block']['confusion_matrix'])],
        ['Klaszterezett kísérlet','folyamatcsoport',*mat(extra['matrices']['test_selected'])],
        ['Kísérleti referencia','folyamatcsoport',*mat(extra['matrices']['test_reference'])]])
    para('A 36 mezős modell tesztje 156 841 eseménysort használt. A 0,30 a korábbi offline beállítás, a 0,60 a helyi blokkolási küszöb. A v1 a közzétett tesztadatokban szereplő, tanításkor nem látott folyamatazonosítókat használja. A 20261209_005451_ce506f81 kísérlet az azonos sorozatokat már a felosztáskor együtt tartotta. A mentett eredményeket újra ellenőriztem. A különböző felosztások és értékelési egységek miatt ezek az arányok közvetlen rangsorolásra nem alkalmasak.')
    title('Adatminőség és riporteltérések')
    statuses=Counter(r['readiness'] for r in D.values())
    para(f"A 24 helyi mérés során az agent összesen 31 531 Sysmon-eseményt fogadott és dolgozott fel. A készültség {statuses['ready']} esetben teljes, {statuses['partial']} esetben részleges, {statuses['insufficient']} esetben elégtelen volt a mérés időtartama alatt látott eseménytípusok alapján. Az agent mind a 24 esetben kiürítette a feldolgozási sorokat. Az agent számlálói szerint egyetlen beérkezett esemény sem veszett el, és puffer-túlcsordulás sem történt. A készültség és a beérkezett adatok feldolgozása két külön mutató.")
    para('Az első v2 tesztcsomag időszakában mind a 211 darab 255-ös Sysmon-esemény a törölt fájlok archiválásának letiltását jelezte a könyvtár tulajdonosa miatt. A 211 darab 23-as törlési esemény elérhető volt. A gép beállításait változatlanul hagytam.')
    para('A forgatókönyvek automatikus értékelése időtartományt használ, így a háttérfolyamatok döntéseit is beszámíthatja. Az összesítés a tesztfolyamatokat a munkakönyvtár, a Sysmon folyamatindítási esemény, a folyamat GUID-ja és a PID alapján különíti el. A helyi tesztcsomagban szereplő „sikeres” állapot önmagában nem igazolja a célfolyamat felismerését.')
    para('A 4. mérésben a SafeWorker leállítását a részletes műveleti napló a teszteset azonosítójával mentette. Az összesítő a fő mérés azonosítójával szűrt, így nulla leállítást mutatott. A tényleges leállítást a célfolyamat azonosítója, a művelet eredménye, a szimulátor és a kontrollált leállítás jelentése együtt igazolja.')
    missing=[i for i in (3,8) if not D[i]['holdout']['archived']]
    if missing:
        assert missing==[3,8]
        para('A 3. és a 8. mérésnél a holdout eredményfájl elkészült a munkakönyvtárban, de a futtató kihagyta az archívumból. A mérésazonosító és a bemeneti CSV lenyomatának ellenőrzése után külön mellékletbe másoltam mindkettőt (holdout_3.json és holdout_8.json).')
    suppressed=Counter(k for x in D.values() for k in x['excluded'])
    if suppressed:
        para('Az exportjegyzékben kizárt egyes fájlok a mérési időhatár vagy a méréshez rendelés ellenőrzésén akadtak fenn. A részletes okokat az egyes mérések export_manifest.json fájlja tartalmazza.')
        table(['Kizárt fájl','Érintett mérések száma'],[[s,n] for s,n in sorted(suppressed.items())])
    para('A modellfájlok és a profilbeállítások SHA-256 lenyomata a teljes sorozat előtt és után egyezett. A szimulátor adatai kizárólag értékelésre szolgáltak. Újratanítás nem történt.')
    para('A CSV-fájlban az élő méréseknél a modell döntései és a tényleges leállítások külön oszlopokban szerepelnek. A TP, FP, TN és FN oszlopok a holdout-értékeléseknél fájlműveleti ablakokat, a SILRAD-visszajátszásnál folyamatcsoportokat számolnak. A TP helyes jelzést, az FP téves jelzést, a TN helyes engedélyezést, az FN kihagyott esetet jelent. Az egyedi visszajátszások ismétlések.')
    title('Következtetés')
    para('A következő lépés a forgatókönyvek folyamathoz kötött értékelése és a leállítási, illetve holdout-riportok javítása. Ezután a SILRAD-modellt azonos eseménysorozatoktól elkülönített tesztcsoportokon és hosszabb, címkézett jóindulatú terhelés mellett érdemes újraértékelni. A megfigyelt háttérjelzések és kihagyások mellett nem javaslok automatikus leállítást az egész gépen.')
    title('A mérések jegyzéke')
    para('A sorszámok a mérési tervet követik. A befejezés ideje budapesti idő szerint szerepel. A csillagos profilok külön másolatban, kikapcsolt folyamatleállítással futottak. Az azonosító alapján a teljes jelentés a vezérlő Riportok nézetében kereshető.')
    table(['#','Befejezés','Mérés','Profil','Adatgyűjtés','Leállítás','Azonosító'],[resultrow(i) for i in order],links=True)
    save()

def save():
    content=''.join(html)
    css="""
    :root{color:#17283b;background:#fff;font:16px/1.58 system-ui,"Segoe UI",sans-serif}
    *{box-sizing:border-box}main{max-width:1160px;margin:auto;padding:30px clamp(14px,4vw,48px) 60px}
    h1,h2{line-height:1.24;letter-spacing:-.02em;text-wrap:balance}
    h1{font-size:clamp(1.7rem,4vw,2.4rem);margin:.5rem 0 0}
    h1+p{font-size:.92rem;color:#406079;margin:.5rem 0 1.5rem}
    h1+p+p{font-size:1.1rem;font-weight:600;max-width:80ch}
    h2{margin-top:2.1rem;border-top:1px solid #cad7e0;padding-top:1.3rem;font-size:1.35rem}
    p{max-width:86ch;margin:.8rem 0;overflow-wrap:break-word}
    .scroll{overflow-x:auto;margin:1.05rem 0;max-width:100%}table{border-collapse:collapse;font-size:.9rem;width:100%;font-variant-numeric:tabular-nums}
    th,td{padding:9px 13px;border-bottom:1px solid #dee5eb;white-space:nowrap;text-align:right}
    th{font-weight:600;color:#2d4d69;background:#edf3f7}
    th:first-child,td:first-child,td:nth-child(2){text-align:left}th:nth-child(2){text-align:left}
    td:first-child{font-weight:500}tr:hover{background:#f4f9fb}
    a{color:#075987;text-underline-offset:.18em}
    @media print{main{max-width:none;padding:0}body{margin:0}table{width:100%;font-size:8pt}th,td{padding:4px;white-space:normal}tr,h2{break-inside:avoid}h2{break-after:avoid}.scroll{overflow:visible}}
    """
    header='<!doctype html><html lang="hu"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Mérési eredmények · 2026. december 13.</title><style>'+css+'</style></head><body><main>'
    footer='</main></body></html>'
    content=content.replace('<div class="scroll"><table>','<div class="scroll" tabindex="0"><table>')
    import re
    # In a controller preview the document sandbox disallows opening other tabs.
    # Make the identifiers copyable there; file and Markdown views keep the links.
    content=content.replace('<a href=', '<a class="source" href=')
    page=header+content+"""<script>if(location.protocol!=='file:'){document.querySelectorAll('a.source').forEach(link=>link.replaceWith(document.createTextNode(link.textContent)))}</script>"""+footer
    (out/'meresi_osszesites.html').write_text(page,encoding='utf-8')
    doc.write_text('\n'.join(md),encoding='utf-8')
    manifests=[]
    for i in sorted(runs):
        m=read(i,'export_manifest')
        manifests.append({'i':i,'measurement_id':folder(i).name,'path':runs[i]['source'],
            'model':read(i,'controller_measurement')['model_sha256'],
            'dry_run':read(i,'run_metadata')['dry_run'],'override':runs[i].get('forced_dry',False),
            'verified_files':sum(f['status']=='included' for f in m['files'].values()),
            'excluded':{name:f['reason'] for name,f in m['files'].items() if f['status']=='excluded'},
            'dashboard_sha256':digest(folder(i)/'dashboard.html'),'manifest_sha256':digest(folder(i)/'export_manifest.json')})
    put(out/'ellenorzes.json',{'runs':manifests,'model_and_config_unchanged':js(here/'before.json')==js(here/'after.json'),
        'source_sha256':replay['source_sha256'],'replay_verified':replay['offline_verified'],
        'holdout_recalculated':[js(here/f'holdout_verified_{i}.json')['confusion_matrix'] for i in [3,8]],
        'summary_hashes':{q.name:digest(q) for q in out.iterdir() if q.suffix in ('.html','.csv') or q.name.startswith('holdout_')},
        'markdown_sha256':digest(doc)})
    assert all((out/url).is_file() for url in re.findall('href="([^"]+)"',page))
    assert content.count('href=')==27
    print(out,doc)
if __name__=='__main__':compose()
