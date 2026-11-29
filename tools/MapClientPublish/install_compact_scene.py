"""Local compact resources only. No SQL, network, core changes or restart."""
from pathlib import Path
import io,json,struct,hashlib,xml.etree.ElementTree as ET
import publish_import20 as sw
from compile_scene20_stream import compile_stream

def parse(raw):
 b=sw.body(raw);ts=list(sw.tags(b));return b[:ts[0][0]],[(c,d)for _,c,d,_ in ts]

def prepare(scene,clips,map_id):
 scene=Path(scene);clips=Path(clips);raw=scene.read_bytes();doc=json.loads(raw)
 assert doc['destinationMapId']==map_id,'La escena pertenece a otro mapa'
 bank=clips/'gfx'/('o_banco_'+str(map_id)+'.swf')
 assert bank.is_file(),'El mapa no tiene cargador compacto instalado. No se modifica core automaticamente.'
 _,existing=parse(bank.read_bytes());actions=[d for c,d in existing if c==12 and b's20BankCreate'in d]
 assert len(actions)==1,'Cargador compacto no reconocido'
 mem=scene.parent/'__COMPACT_RAM_ONLY__';captured={};wb,wt,md=Path.write_bytes,Path.write_text,Path.mkdir
 def capture(p,data):
  assert p.is_relative_to(mem);captured[p.name]=bytes(data);return len(data)
 def text(p,data,encoding=None,errors=None,**kw):return capture(p,data.encode(encoding or 'utf8'))
 def mkdir(p,*a,**kw):assert p.is_relative_to(mem)
 try:
  Path.write_bytes,Path.write_text,Path.mkdir=capture,text,mkdir
  manifest=compile_stream(scene,mem,'clips/gfx/o_'+str(map_id)+'_assets.swf')
 finally:Path.write_bytes,Path.write_text,Path.mkdir=wb,wt,md
 manifest=json.loads(captured['STREAMING.json'])
 symbols={};sprites=[];exports=[];cells={};nextid=1;header=None
 for binding in manifest['bindings']:
  gfx=binding['virtualGfxId'];header,tags=parse(captured[str(gfx)+'.swf'])
  imports=[d for c,d in tags if c==57];assert len(imports)==1
  imp=imports[0];pos=imp.index(0)+1;n=struct.unpack_from('<H',imp,pos)[0];pos+=2;mapping={}
  for _ in range(n):
   cid=struct.unpack_from('<H',imp,pos)[0];pos+=2;end=imp.index(0,pos);name=imp[pos:end];pos=end+1
   if name not in symbols:symbols[name]=nextid;nextid+=1
   mapping[cid]=symbols[name]
  content=[]
  for code,data in tags:
   if code==57:continue
   if code==26:
    assert data[0]&2
    old=struct.unpack_from('<H',data,3)[0];data=data[:3]+sw.u16(mapping[old])+data[5:]
   assert code in (0,1,9,12,26,69)
   if code not in (9,69):content.append((code,data))
  cells[gfx]=content
 for gfx,content in sorted(cells.items()):
  sid=nextid;nextid+=1;sprites.append(sw.tag(39,sw.u16(sid)+sw.u16(1)+b''.join(sw.tag(c,d)for c,d in content)));exports.append((sid,'s20Cell_'+str(gfx)))
 imp=('clips/gfx/o_'+str(map_id)+'_assets.swf').encode()+b'\0'+sw.u16(len(symbols))+b''.join(sw.u16(cid)+name+b'\0'for name,cid in symbols.items())
 packed=sw.swf(header+sw.tag(57,imp)+b''.join(sprites)+sw.tag(56,sw.u16(len(exports))+b''.join(sw.u16(cid)+name.encode()+b'\0'for cid,name in exports))+sw.tag(12,actions[0])+sw.tag(1,b'')+sw.tag(0,b''))
 installs={bank:packed,clips/'gfx'/('o_'+str(map_id)+'_assets.swf'):captured['assets.swf']}
 natives=json.loads(captured['NATIVE-RESOURCES.json'])
 # Native imports keep canonical URL until a separate animation conversion is performed.
 for digest,file in natives['files'].items():
  data=Path(file).read_bytes();assert hashlib.sha256(data).hexdigest()==digest
  installs[clips/'map20/animations'/(digest+'.swf')]=data
 registry=clips/'gfx/rufus_maps.xml';before=registry.read_bytes();root=ET.fromstring(before)
 entry=next((n for n in root if n.get('id')==str(map_id)),None)
 assert entry is not None and entry.get('path')=='clips/gfx/o_'+str(map_id)+'_','Registro compacto no reconocido'
 heights=natives['heights']
 if heights:entry.set('heights',','.join(str(k)+':'+str(v)for k,v in sorted(heights.items(),key=lambda x:int(x[0]))))
 else:entry.attrib.pop('heights',None)
 installs[registry]=ET.tostring(root,encoding='utf8',xml_declaration=True)
 assert scene.read_bytes()==raw,'La escena cambio durante la preparacion'
 return installs,captured['MapData-candidato.txt'].decode()

def install(scene,clips,map_id,library,dry_run=False):
 installs,mapdata=prepare(scene,clips,map_id)
 project=Path(library)/'Maps'/str(map_id)/(str(map_id)+'.rufmap');project_raw=project.read_bytes();doc=json.loads(project_raw)['map']
 # The editor preserves current cell flags while copying compiled object IDs.
 # Compare those IDs and keep the saved map as the authority for cell metadata.
 alphabet='abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_'
 def object_ids(value):
  assert len(value)==5950,'Longitud de MapData no valida'
  rows=[]
  for offset in range(0,len(value),10):
   n=[alphabet.index(char) for char in value[offset:offset+10]]
   rows.append((((n[0]&4)<<11)|((n[4]&1)<<12)|(n[5]<<6)|n[6],((n[0]&2)<<12)|((n[7]&1)<<12)|(n[8]<<6)|n[9]))
  return rows
 assert object_ids(doc['mapData'])==object_ids(mapdata),'Los objetos del mapa guardado y la escena no coinciden; guarda la escena antes de instalar recursos.'
 mapdata=doc['mapData']
 mapfile=project.with_name(str(map_id)+'_AME.swf');mapswf=mapfile.read_bytes();assert mapdata.encode() in sw.body(mapswf)
 filename=str(map_id)+'_'+doc['dateMap']+'.swf';assert '/' not in filename and '\\' not in filename
 installs[Path(clips).parent/'data/maps'/filename]=mapswf
 previous={p:p.read_bytes()if p.exists()else None for p in installs}
 if not dry_run:
  assert project.read_bytes()==project_raw
  try:
   for p,data in installs.items():
    assert (p.read_bytes()if p.exists()else None)==previous[p],'Cambio concurrente: '+str(p)
    p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(data);assert p.read_bytes()==data
  except BaseException:
   for p,old in previous.items():
    if old is not None:p.write_bytes(old)
    elif p.exists():p.unlink()
   raise
 return {'mapId':map_id,'compact':True,'localOnly':True,'dryRun':dry_run,'files':len(installs),'serverPublished':False,'coreModified':False}
