"""Idempotent shared 2.0 asset catalog. No game, server or SQL changes.
Legacy placement IDs remain internal compatibility aliases, never palette entries.
"""
from pathlib import Path
import argparse,json,hashlib,struct,zlib,re,shutil,os
from datetime import datetime
from PIL import Image
from xml.etree import ElementTree as ET

def pixels(path):
 im=Image.open(path).convert('RGBA')
 return hashlib.sha256(struct.pack('<II',*im.size)+im.tobytes()).hexdigest()

def native_ids(clips):
 from publish_import20 import exports
 ids=set()
 for path in sorted((clips/'gfx').glob('*.swf')):
  if 'import20_' in path.name:continue
  ids.update(int(n) for n in exports(path.read_bytes()) if n.isdigit())
 return ids

def _import_catalog(library,clips,source,positions_path,map_id,apply=False):
 library=Path(library).resolve();source=Path(source);positions=json.loads(Path(positions_path).read_text())
 root=library/'Dofus20';manifest=root/'catalog.json'
 catalog=json.loads(manifest.read_text()) if manifest.exists() else {'version':1,'assets':{},'aliases':{}}
 assert catalog['version']==1
 reserved=native_ids(Path(clips))
 for p in (library/'Images').rglob('*'):
  if p.is_file() and p.stem.isdigit():reserved.add(int(p.stem))
 for p in (library/'XML').glob('*.xml'):reserved.update(map(int,re.findall(rb'<ID>\s*(\d+)\s*</ID>',p.read_bytes())))
 reserved.update(a['id'] for a in catalog['assets'].values())
 free=iter(i for i in range(10000,16384) if i not in reserved)
 hdindex_path=library/'ClientHD/index.json';hdindex=json.loads(hdindex_path.read_text())
 xmlpath=library/'XML/objects.xml';xml=ET.fromstring(xmlpath.read_bytes().split(b'\0',1)[0])
 anchors={int(e.findtext('ID')):[int(e.findtext('X')),int(e.findtext('Y'))] for e in xml}
 instances=json.loads((source/'instancias-gfx-2.0.json').read_text());placements=[];writes=[];legacy=set();new=0;reused=0
 for i,p in enumerate(positions):
  gid=str(p['gfx']);old=catalog['aliases'].get(gid)
  preview=library/p['file']
  if not preview.exists() and old:preview=library/catalog['assets'][old['asset']]['preview']
  hd=hdindex.get(gid);native=library/hd['file'] if hd else preview
  for oldfile in [preview,native]:
   if oldfile.is_relative_to(library) and any(part.startswith('Import20_') for part in oldfile.relative_to(library).parts):legacy.add(oldfile)
  # True appearance identity, independent of PNG metadata, old IDs and placement.
  key=pixels(native);preview_hash=pixels(preview)
  if key not in catalog['assets']:
   cid=next(free);reserved.add(cid);new+=1
   if i<len(instances) and instances[i]['definition']['type']==0:
    d=instances[i]['definition'];anchor=[round(d['ox']*52/86),round(d['oy']*52/86)]
    source_gfx=d['gfx']
   else:
    w,h=Image.open(preview).size;anchor=[w//2,h//2];source_gfx=None
   low=f'Images/objects/Dofus20/{cid}.png';high=f'Dofus20/HD/{key}.png'
   w,h=Image.open(preview).size;nw,nh=Image.open(native).size
   asset={'id':cid,'preview':low,'hd':high,'pixelHash':key,'fileSha256':hashlib.sha256(native.read_bytes()).hexdigest(),'previewPixelHash':preview_hash,'anchor':anchor,'sourceGfxIds':[],'clientGeometry':{'size':[nw*53/86,nh*27/43],'anchor':[anchor[0]*53/52,anchor[1]*27/26]}}
   catalog['assets'][key]=asset;writes.extend([(preview,library/low),(native,library/high)])
   node=ET.SubElement(xml,'Pos')
   for tag,value in zip(['ID','X','Y'],[cid,*anchor]):ET.SubElement(node,tag).text=str(value)
   hdindex[str(cid)]={'file':high,'logicalSize':[w,h],'nativeSize':[nw,nh],'sha256':hashlib.sha256(native.read_bytes()).hexdigest()}
  else:reused+=1
  asset=catalog['assets'][key]
  assert asset['previewPixelHash']==preview_hash,'Preview transform differs; cannot collapse this variant safely'
  if hd:
   hdindex[gid]=dict(hd,file=asset['hd'],sha256=asset['fileSha256'])
  if i<len(instances) and instances[i]['definition']['type']==0:
   sg=instances[i]['definition']['gfx']
   if sg not in asset['sourceGfxIds']:asset['sourceGfxIds'].append(sg)
  alias={'asset':key,'anchor':anchors[int(gid)]}
  if old:assert old==alias,'Existing placement ID points to different content; allocate another internal ID'
  catalog['aliases'][gid]=alias
  placements.append({'asset':key,'gfxId':asset['id'],'legacyGfxId':int(gid),'cell':p['targetCell'],'sourceCell':p['originalCell'],'slot':p['slot'],'editorTopLeft':[p['x'],p['y']],'editorAnchor':anchors[int(gid)],'source':p['source']})
 scene={'version':1,'mapId':map_id,'placements':placements,'compatibility':'Legacy placement IDs preserved; canonical asset references are independent of map positions.'}
 summary={'assets':len(catalog['assets']),'placements':len(placements),'added':new,'reused':reused,'internalAliases':len(catalog['aliases']),'apply':apply}
 if not apply:return summary
 root.mkdir(exist_ok=True);backup=root/'Backups'/datetime.now().strftime('%Y%m%d_%H%M%S_%f');backup.mkdir(parents=True)
 for path in [manifest,xmlpath,hdindex_path,root/'Maps'/f'{map_id}.json']:
  if path.exists():shutil.copy2(path,backup/path.name)
 for src,dst in writes:
  dst.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(src,dst)
 def save(path,text):
  path.parent.mkdir(parents=True,exist_ok=True);tmp=path.with_suffix(path.suffix+'.tmp');tmp.write_text(text,encoding='utf-8');os.replace(tmp,path)
 save(hdindex_path,json.dumps(hdindex,indent=2));save(xmlpath,ET.tostring(xml,encoding='unicode'))
 save(root/'Maps'/f'{map_id}.json',json.dumps(scene,indent=2));save(manifest,json.dumps(catalog,indent=2))
 # Archive legacy physical copies only after the catalog and HD references exist.
 referenced={str((library/v['file']).resolve()) for v in hdindex.values()}
 for oldfile in sorted(legacy):
  if not oldfile.exists() or str(oldfile.resolve()) in referenced:continue
  target=backup/'LegacyCopies'/oldfile.relative_to(library)
  assert target.resolve().is_relative_to(backup.resolve())
  target.parent.mkdir(parents=True,exist_ok=True);shutil.move(str(oldfile),str(target))
 return summary

def import_catalog(library,clips,source,positions_path,map_id,apply=False):
 if not apply:return _import_catalog(library,clips,source,positions_path,map_id,False)
 import msvcrt
 root=Path(library)/'Dofus20';root.mkdir(exist_ok=True)
 with (root/'.import.lock').open('a+b') as lock:
  lock.seek(0);lock.write(b'0');lock.flush();lock.seek(0)
  try:msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
  except OSError:raise RuntimeError('Another 2.0 import is running; retry when it finishes')
  try:return _import_catalog(library,clips,source,positions_path,map_id,True)
  finally:lock.seek(0);msvcrt.locking(lock.fileno(),msvcrt.LK_UNLCK,1)

if __name__=='__main__':
 ap=argparse.ArgumentParser();ap.add_argument('--library',required=True);ap.add_argument('--clips',required=True);ap.add_argument('--source',required=True);ap.add_argument('--placements',required=True);ap.add_argument('--map-id',type=int,required=True);ap.add_argument('--apply',action='store_true');a=ap.parse_args()
 print(json.dumps(import_catalog(a.library,a.clips,a.source,a.placements,a.map_id,a.apply),indent=2))
