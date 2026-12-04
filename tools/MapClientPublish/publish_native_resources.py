"""Install missing catalog objects and the saved native map into the selected client."""
from pathlib import Path
import argparse,json,hashlib,os,re,datetime,xml.etree.ElementTree as ET
import pymysql
import typessw=types.ModuleType('publish_import20_live')_helper=Path(__file__).with_name('publish_import20.py')exec(compile(_helper.read_bytes(),str(_helper),'exec'),sw.__dict__)def object_override(library,gfx_id): root=Path(library)/'XML/ObjectPlacements';profile_path=root/(str(gfx_id)+'.json') if not profile_path.exists():return None profile=json.loads(profile_path.read_text(encoding='utf-8-sig'));required=('RenderAnchorX','RenderAnchorY','Width','Height','Revision') assert all(k in profile for k in required),'Perfil de colocacion incompleto: '+str(gfx_id) assert int(profile['Width'])>0 and int(profile['Height'])>0,'Perfil de colocacion invalido: '+str(gfx_id) revision=str(profile['Revision']).replace('-','').lower();assert re.fullmatch(r'[0-9a-f]{32}',revision),'Revision de colocacion invalida: '+str(gfx_id) image=root/(str(gfx_id)+'-'+revision+'.png');assert image.is_file(),'Falta imagen renderizada del anclaje '+str(gfx_id) from PIL import Image with Image.open(image) as rendered:assert rendered.size==(int(profile['Width']),int(profile['Height'])),'Dimensiones del anclaje no coinciden: '+str(gfx_id) animation_path=root/(str(gfx_id)+'.animation.json') animation=None if animation_path.exists():  animation=json.loads(animation_path.read_text(encoding='utf-8-sig'))  assert int(animation['sourceCharacterId'])>0,'ID de animacion invalido: '+str(gfx_id) return dict(image=image,anchor=(int(profile['RenderAnchorX']),int(profile['RenderAnchorY'])),offset=(int(profile.get('OffsetX',0)),int(profile.get('OffsetY',0))),animation=animation)

def install(library,clips,map_id,dry_run=False):
 lib=Path(library);clips=Path(clips)
 project=lib/'Maps'/str(map_id)
 saved=(project/(str(map_id)+'.rufmap')).read_bytes()
 doc=json.loads(saved)['map'];data=doc['mapData']
 assert (project/(str(map_id)+'_MapData.txt')).read_text().strip()==data
 settings=json.loads((Path(os.environ['LOCALAPPDATA'])/'RufusMapEditor/settings.json').read_text(encoding='utf-8-sig'))
 cfg=settings['Database'];assert re.fullmatch(r'\w+',cfg['Table'])
 db=pymysql.connect(host=cfg['Host'],port=cfg['Port'],user=cfg['User'],password=sw.secret(cfg['PasswordProtectedBase64']),database=cfg['Database'],cursorclass=pymysql.cursors.DictCursor,connect_timeout=10)
 try:
  with db.cursor() as q:
   q.execute('SELECT mapData,fecha,`key` FROM `'+cfg['Table']+'` WHERE id=%s',(map_id,));row=q.fetchone()
 finally:db.close()
 assert row and row['mapData']==data,'Publica primero las celdas guardadas en BD'
 assert not row['key'],'Mapa cifrado: requiere su codificador'
 rootfile=clips/'objects.swf';rootraw=rootfile.read_bytes()
 names=sw.native_names(rootfile)|set(sw.exports(rootraw))
 ids={c.get(k,0)for c in doc['cells']for k in ('object1','object2')}-{0} overrides={gid:object_override(lib,gid) for gid in ids};overrides={gid:value for gid,value in overrides.items() if value is not None}
 owned_bank=clips/'gfx/editor/maps'/str(map_id)/'objects.swf'
 owned=set(sw.exports(owned_bank.read_bytes())) if owned_bank.exists() else set()
 missing=sorted(i for i in ids if str(i)not in names or str(i)in owned or i in overrides)
 anchors={int(n.findtext('ID')):(int(n.findtext('X')),int(n.findtext('Y')))for n in ET.fromstring((lib/'XML/objects.xml').read_bytes().split(b'\0',1)[0])}
 catalog=json.loads((lib/'Dofus20/catalog.json').read_text())
 canonical={int(v['id']):v for v in catalog['assets'].values()}
 hd=json.loads((lib/'ClientHD/index.json').read_text())if(lib/'ClientHD/index.json').exists()else{}
 items=[]
 for gid in missing:  if gid in overrides:   override=overrides[gid];items.append((gid,override['image'],override['anchor']));continue
  entry=canonical.get(gid)
  if entry:
   image=lib/entry['preview'];sw.CLIENT_PLACEMENTS[str(gid)]=entry['clientGeometry']
  elif str(gid)in catalog.get('aliases',{}):
   image=lib/catalog['assets'][catalog['aliases'][str(gid)]['asset']]['preview']
  else:
   matches=list((lib/'Images/objects').rglob(str(gid)+'.png'))
   assert len(matches)==1,'Recurso ambiguo o ausente: '+str(gid)
   image=matches[0]
  assert image.is_file() and gid in anchors,'Falta imagen/anclaje '+str(gid)
  metadata=image.with_suffix('.hd.json')
  if metadata.exists():
   layout=json.loads(metadata.read_text())
   from PIL import Image
   assert Image.open(image).size==(layout['sourcePixelWidth'],layout['sourcePixelHeight'])
   sw.CLIENT_PLACEMENTS[str(gid)]={'size':[layout['logicalWidth']*53/52,layout['logicalHeight']*27/26],'anchor':[anchors[gid][0]*53/52,anchors[gid][1]*27/26]}

  if str(gid)in hd:sw.HD_ASSETS[str(gid)]=dict(hd[str(gid)],resolvedFile=str(lib/hd[str(gid)]['file']))
  profile=lib/'ClientHD/placements'/(str(map_id)+'.json')
  if profile.exists():
   placements=json.loads(profile.read_text())
   assert placements['mapId']==map_id
   if str(gid)in placements['objects']:sw.CLIENT_PLACEMENTS[str(gid)]=placements['objects'][str(gid)]
  items.append((gid,image,anchors[gid]))
 installs={}
 if items:
  url='clips/gfx/editor/maps/'+str(map_id)+'/objects.swf'
  installs[clips.parent/url]=sw.build(items,'[EditorMap'+str(map_id)+']')
  installs[rootfile]=sw.register_inline(rootraw,url,items,force_replace=overrides)
 mapswf=(project/(str(map_id)+'_AME.swf')).read_bytes()
 assert data.encode()in sw.body(mapswf)
 filename=str(map_id)+'_'+str(row['fecha'])+'.swf'
 assert '/'not in filename and '\\'not in filename
 installs[clips.parent/'data/maps'/filename]=mapswf
 previous={p:p.read_bytes()if p.exists()else None for p in installs}
 assert (project/(str(map_id)+'.rufmap')).read_bytes()==saved
 if not dry_run:
  backup=Path.home()/'Desktop/RUFUS/back ups RUFUS'/('editor-mapa-'+str(map_id)+'-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f'))
  backup.mkdir(parents=True)
  for i,(p,old)in enumerate(previous.items()):
   if old is not None:(backup/(str(i)+'.bak')).write_bytes(old)
  (backup/'files.json').write_text(json.dumps([str(p)for p in previous]))
  try:
   for p,value in installs.items():
    assert (p.read_bytes()if p.exists()else None)==previous[p],'Cambio concurrente '+str(p)
    p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(value)
    assert p.read_bytes()==value
  except BaseException:
   for p,old in previous.items():
    if old is None:p.unlink(missing_ok=True)
    else:p.write_bytes(old)
   raise
 return dict(mapId=map_id,missingInstalled=missing,anchorOverrides=sorted(overrides),files=len(installs),dryRun=dry_run)

if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--map-id',type=int,required=True);p.add_argument('--library',required=True);p.add_argument('--clips',required=True);p.add_argument('--dry-run',action='store_true');a=p.parse_args()
 result=install(a.library,a.clips,a.map_id,a.dry_run)
 if not a.dry_run:
  import subprocess,sys
  subprocess.run([sys.executable,str(Path(__file__).with_name('publish_trigger_map.py')),'--map-id',str(a.map_id),'--library',a.library,'--clips',a.clips],check=True)
  result['remoteMapPublished']=True
 print(json.dumps(result))
