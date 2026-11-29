"""Publish a saved editable Scene20 bank. Never writes SQL, core or world/minimap."""
from pathlib import Path
import argparse,json,os,re,datetime,hashlib,shutil,io,posixpath,xml.etree.ElementTree as ET
import pymysql,paramiko
from publish_import20 import secret,body

def install_local(bank,clips,map_id,mapswf,filename,work):
 registry=clips/'map20/registry.xml';original=registry.read_bytes();root=ET.fromstring(original)
 entry=next((n for n in root if n.tag=='map' and n.get('id')==str(map_id)),None)
 expected='clips/map20/'+str(map_id)+'/'
 if entry is not None and entry.get('path')!=expected:raise ValueError('La ID tiene otro banco grafico registrado.')
 if entry is None:entry=ET.SubElement(root,'map',{'id':str(map_id),'path':expected})
 natives=json.loads((bank/'NATIVE-RESOURCES.json').read_text(encoding='utf-8'));heights=natives['heights']
 if heights:entry.set('heights',','.join(str(k)+':'+str(v) for k,v in sorted(heights.items(),key=lambda a:int(a[0]))))
 else:entry.attrib.pop('heights',None)
 installs=[(clips/'map20'/str(map_id)/p.name,p.read_bytes()) for p in bank.glob('*.swf')]
 for digest,file in natives['files'].items():
  raw=Path(file).read_bytes();assert hashlib.sha256(raw).hexdigest()==digest
  dest=clips/'map20/animations'/(digest+'.swf')
  if dest.exists():assert dest.read_bytes()==raw
  else:installs.append((dest,raw))
 installs.append((clips.parent/'data/maps'/filename,mapswf))
 installs.append((registry,ET.tostring(root,encoding='utf-8',xml_declaration=True)))
 backups=[]
 for i,(target,raw) in enumerate(installs):
  old=target.read_bytes() if target.exists() else None
  if old is not None:(work/(str(i)+'.bak')).write_bytes(old)
  backups.append((target,old))
 (work/'FILES.json').write_text(json.dumps([{'target':str(p),'backup':str(i)+'.bak' if old is not None else None} for i,(p,old) in enumerate(backups)],indent=2),encoding='utf-8')
 assert registry.read_bytes()==original,'Registro modificado durante la preparacion'
 try:
  for target,raw in installs:
   target.parent.mkdir(parents=True,exist_ok=True);temp=target.with_name(target.name+'.editor-tmp');temp.write_bytes(raw);temp.replace(target);assert target.read_bytes()==raw
 except BaseException:
  for target,old in reversed(backups):
   if old is None:target.unlink(missing_ok=True)
   else:target.write_bytes(old)
  raise
 return len(installs)

def main():
 p=argparse.ArgumentParser();p.add_argument('--map-id',required=True,type=int);p.add_argument('--library',required=True);p.add_argument('--clips',required=True);p.add_argument('--scene');p.add_argument('--dry-run',action='store_true');a=p.parse_args();lib=Path(a.library);clips=Path(a.clips)
 if (clips/'gfx/rufus_maps.xml').is_file():
  from install_compact_scene import install
  if a.scene:scene=Path(a.scene)
  else:
   candidates=list((lib/'Dofus20').glob('*.scene20.json'))+list(lib.parent.parent.glob('*/*.scene20.json'))
   scenes=[]
   for candidate in candidates:
    try:
     if json.loads(candidate.read_text(encoding='utf-8-sig')).get('destinationMapId')==a.map_id:scenes.append(candidate.resolve())
    except (OSError,ValueError):continue
   scenes=list(dict.fromkeys(scenes))
   if len(scenes)!=1:raise ValueError('No se encuentra una escena unica del mapa. Guarda y vuelve a abrir la escena actual.')
   scene=scenes[0]
  print(json.dumps(install(scene,clips,a.map_id,lib,a.dry_run)));return
 assert clips.name.lower()=='clips' and (clips/'map20/registry.xml').is_file()
 scene=lib/'Dofus20'/(str(a.map_id)+'.scene20.json');doc=json.loads(scene.read_text(encoding='utf-8-sig'));assert doc['destinationMapId']==a.map_id
 bank=scene.parent/'EditorBuild'/str(a.map_id);assert bank.is_dir(),'Guardar el mapa antes de publicar'
 manifest=json.loads((bank/'STREAMING.json').read_text(encoding='utf-8'));assert manifest['sourceSceneSha256']==hashlib.sha256(scene.read_bytes()).hexdigest(),'Escena cambiada despues de guardar'
 settings=json.loads((Path(os.environ['LOCALAPPDATA'])/'RufusMapEditor/settings.json').read_text(encoding='utf-8-sig'));d=settings['Database'];assert re.fullmatch(r'\w+',d['Table'])
 db=pymysql.connect(host=d['Host'],port=d['Port'],user=d['User'],password=secret(d['PasswordProtectedBase64']),database=d['Database'],connect_timeout=10,cursorclass=pymysql.cursors.DictCursor)
 try:
  with db.cursor() as q:q.execute('SELECT * FROM `'+d['Table']+'` WHERE id=%s',(a.map_id,));row=q.fetchone()
 finally:db.close()
 assert row and not row['key'],'Falta el mapa publicado o usa cifrado no compatible'
 project=lib/'Maps'/str(a.map_id);mapdata=(project/(str(a.map_id)+'_MapData.txt')).read_text().strip();assert row['mapData']==mapdata
 mapswf=(project/(str(a.map_id)+'_AME.swf')).read_bytes();assert mapdata.encode() in body(mapswf)
 filename=str(a.map_id)+'_'+row['fecha']+'.swf';assert '/' not in filename and '\\' not in filename
 work=Path(os.environ['LOCALAPPDATA'])/'RufusMapEditor/map-client-publish'/('scene-'+str(a.map_id)+'-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f'));work.mkdir(parents=True)
 cfg=settings['LangSftp'];ssh=paramiko.SSHClient();ssh.load_system_host_keys();ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy());ssh.connect(cfg['Host'],port=cfg['Port'],username=cfg['User'],password=secret(cfg['PasswordProtectedBase64']),timeout=15,look_for_keys=False,allow_agent=False)
 try:
  ftp=ssh.open_sftp();directory=posixpath.join(posixpath.dirname(cfg['LangRemotePath'].rstrip('/')),'maps');ftp.stat(directory);remote=posixpath.join(directory,filename)
  try:
   with ftp.open(remote,'rb') as f:(work/'remote-before.swf').write_bytes(f.read())
  except FileNotFoundError:pass
  tmp=remote+'.scene-editor-tmp';ftp.putfo(io.BytesIO(mapswf),tmp)
  with ftp.open(tmp,'rb') as f:assert f.read()==mapswf
  count=install_local(bank,clips,a.map_id,mapswf,filename,work)
  try:ftp.posix_rename(tmp,remote)
  except OSError:ftp.rename(tmp,remote)
  with ftp.open(remote,'rb') as f:assert f.read()==mapswf
 finally:ssh.close()
 report={'mapId':a.map_id,'installed':count,'backup':str(work),'remote':remote,'databaseModified':False,'coreModified':False,'worldMapModified':False,'serverRestarted':False};(work/'RESULTADO.json').write_text(json.dumps(report,indent=2),encoding='utf-8');print(json.dumps(report))
if __name__=='__main__':main()
