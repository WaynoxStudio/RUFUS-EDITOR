"""Publish only the exact saved native map SWF; no SQL or shared graphics writes."""
from pathlib import Path
import argparse,json,os,re,io,posixpath,datetime,hashlib
import pymysql,paramiko
from publish_import20 import secret,body

def prepare(library,map_id,row):
 project=Path(library)/'Maps'/str(map_id);data=(project/(str(map_id)+'_MapData.txt')).read_text().strip()
 if not row or row['mapData']!=data:raise ValueError('El mapa guardado no coincide con BD.')
 if row.get('key'):raise ValueError('Este mapa usa cifrado; no se publica un SWF plano sobre el cifrado.')
 raw=(project/(str(map_id)+'_AME.swf')).read_bytes()
 if data.encode() not in body(raw):raise ValueError('El SWF no contiene las celdas guardadas.')
 name=str(map_id)+'_'+row['fecha']+'.swf'
 if '/' in name or '\\' in name:raise ValueError('Revision de mapa no valida.')
 return name,raw

def main():
 p=argparse.ArgumentParser();p.add_argument('--map-id',type=int,required=True);p.add_argument('--library',required=True);p.add_argument('--clips',required=True);a=p.parse_args()
 settings=json.loads((Path(os.environ['LOCALAPPDATA'])/'RufusMapEditor/settings.json').read_text(encoding='utf-8-sig'));d=settings['Database'];assert re.fullmatch(r'\w+',d['Table'])
 db=pymysql.connect(host=d['Host'],port=d['Port'],user=d['User'],password=secret(d['PasswordProtectedBase64']),database=d['Database'],cursorclass=pymysql.cursors.DictCursor,connect_timeout=10)
 try:
  with db.cursor() as q:q.execute('SELECT * FROM `'+d['Table']+'` WHERE id=%s',(a.map_id,));row=q.fetchone()
 finally:db.close()
 name,raw=prepare(a.library,a.map_id,row);work=Path(os.environ['LOCALAPPDATA'])/'RufusMapEditor/map-client-publish'/('trigger-'+str(a.map_id)+'-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f'));work.mkdir(parents=True)
 clips=Path(a.clips);assert clips.name.lower()=='clips' and (clips/'objects.swf').exists()
 cfg=settings['LangSftp'];ssh=paramiko.SSHClient();ssh.load_system_host_keys();ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy());ssh.connect(cfg['Host'],port=cfg['Port'],username=cfg['User'],password=secret(cfg['PasswordProtectedBase64']),timeout=15,look_for_keys=False,allow_agent=False)
 try:
  ftp=ssh.open_sftp();directory=posixpath.join(posixpath.dirname(cfg['LangRemotePath'].rstrip('/')),'maps');ftp.stat(directory);remote=posixpath.join(directory,name)
  try:
   with ftp.open(remote,'rb') as f:(work/'remote-before.swf').write_bytes(f.read())
  except FileNotFoundError:pass
  tmp=remote+'.trigger-map-tmp';ftp.putfo(io.BytesIO(raw),tmp)
  with ftp.open(tmp,'rb') as f:assert f.read()==raw
  target=clips.parent/'data/maps'/name;target.parent.mkdir(parents=True,exist_ok=True)
  if target.exists():(work/'local-before.swf').write_bytes(target.read_bytes())
  temp=target.with_name(target.name+'.trigger-tmp');temp.write_bytes(raw);temp.replace(target)
  try:ftp.posix_rename(tmp,remote)
  except OSError:ftp.rename(tmp,remote)
  with ftp.open(remote,'rb') as f:assert f.read()==raw
 finally:ssh.close()
 (work/'RESULTADO.json').write_text(json.dumps({'mapId':a.map_id,'local':str(target),'remote':remote,'sha256':hashlib.sha256(raw).hexdigest(),'sqlWrites':0,'sharedGraphicsChanged':False,'coreChanged':False},indent=2),encoding='utf-8');print(str(work))
if __name__=='__main__':main()
