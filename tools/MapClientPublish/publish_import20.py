"""Complete local imported-map client resources + publish its exact DB-revision SWF.
No SQL writes. Credentials stay in memory. Scope: Import20_* resource folders.
"""
from pathlib import Path
import argparse,json,struct,zlib,hashlib,shutil,re,ctypes,base64,os,posixpath,io
from datetime import datetime
from xml.etree import ElementTree as ET
from PIL import Image
import pymysql,paramiko
HD_ASSETS={}
CLIENT_PLACEMENTS={}
def u16(n):return struct.pack('<H',n)
def u32(n):return struct.pack('<I',n)
def bits(v,n):return format(v&((1<<n)-1),'0%db'%n)
def pack(s):return int(s+'0'*((-len(s))%8),2).to_bytes((len(s)+7)//8,'big')
def rect(v):
 n=max(abs(x).bit_length()+1 for x in v);return pack(bits(n,5)+''.join(bits(x,n) for x in v))
def tag(c,p):return (u16(c<<6|len(p)) if len(p)<63 else u16(c<<6|63)+u32(len(p)))+p
def body(r):return zlib.decompress(r[8:]) if r[:3]==b'CWS' else r[8:]
def swf(b,version=7):return b'CWS'+bytes([version])+u32(8+len(b))+zlib.compress(b,9)
def tags(b):
 p=(5+4*(b[0]>>3)+7)//8+4
 while p<len(b):
  st=p;v=struct.unpack_from('<H',b,p)[0];p+=2;c=v>>6;n=v&63
  if n==63:n=struct.unpack_from('<I',b,p)[0];p+=4
  yield st,c,b[p:p+n],p+n;p+=n
  if c==0:break
def exports(r):
 out={}
 for _,c,p,_ in tags(body(r)):
  if c!=56:continue
  n=struct.unpack_from('<H',p)[0];i=2
  for _ in range(n):
   cid=struct.unpack_from('<H',p,i)[0];i+=2;en=p.index(0,i);out[p[i:en].decode('latin1')]=cid;i=en+1
 return out
def export(cid,name):return tag(56,u16(1)+u16(cid)+str(name).encode()+b'\0')

def native_names(rootfile):
 """Inventory actual shared client libraries, not only editor thumbnails."""
 names=set()
 for _,code,p,_ in tags(body(rootfile.read_bytes())):
  if code not in (57,71):continue
  url=p.split(b'\0',1)[0].decode('latin1')
  if 'import20_' in url:continue
  leaf=rootfile.parent.parent/url
  assert leaf.is_file(),'Missing shared graphic library: '+url
  names.update(exports(leaf.read_bytes()))
 return names
def matrix(tx,ty,sx=20,sy=20):
 a=round(sx*65536);b=round(sy*65536);n=max(abs(a).bit_length(),abs(b).bit_length())+1;t=max(abs(tx).bit_length(),abs(ty).bit_length(),1)+1
 return pack('1'+bits(n,5)+bits(a,n)+bits(b,n)+'0'+bits(t,5)+bits(tx,t)+bits(ty,t))
def symbol(im,anchor,bid,sid,spid,name):
 # Resolve editor logical geometry before converting the texture to RGBA.
 source_path=getattr(im,'filename',None)
 sidecar=Path(source_path).with_suffix('.hd.json') if source_path else None
 if str(name) not in CLIENT_PLACEMENTS and sidecar and sidecar.is_file():
  layout=json.loads(sidecar.read_text(encoding='utf-8-sig'))
  assert im.size==(layout['sourcePixelWidth'],layout['sourcePixelHeight']),'HD source dimensions changed'
  assert layout['logicalWidth']>0 and layout['logicalHeight']>0
  CLIENT_PLACEMENTS[str(name)]={'size':[layout['logicalWidth']*53/52,layout['logicalHeight']*27/26],'anchor':[anchor[0]*53/52,anchor[1]*27/26]}

 im=im.convert('RGBA');logicalw,logicalh=im.size
 if str(name) in HD_ASSETS:
  hd=HD_ASSETS[str(name)]
  assert tuple(hd['logicalSize'])==im.size,'HD logical dimensions no longer match editor preview'
  p=Path(hd['resolvedFile'])
  assert p.is_file(),'Falta la textura HD registrada: '+str(name)
  assert hashlib.sha256(p.read_bytes()).hexdigest()==hd['sha256'],'La textura HD ha cambiado: '+str(name)
  im=Image.open(p).convert('RGBA')
  assert tuple(hd['nativeSize'])==im.size,'La resolución HD no coincide con el registro'
  if str(name) not in CLIENT_PLACEMENTS and 'clientGeometry' in hd:
   CLIENT_PLACEMENTS[str(name)]=hd['clientGeometry']
 if str(name) in CLIENT_PLACEMENTS:
  placement=CLIENT_PLACEMENTS[str(name)];logicalw,logicalh=placement['size'];anchor=placement['anchor']
 w,h=im.size;rgba=im.tobytes();argb=bytearray(len(rgba))
 for i in range(0,len(rgba),4):
  r,g,b,a=rgba[i:i+4];argb[i:i+4]=bytes((a,(r*a+127)//255,(g*a+127)//255,(b*a+127)//255))
 bitmap=tag(36,u16(bid)+b'\x05'+u16(w)+u16(h)+zlib.compress(argb,9));x,y=round(-anchor[0]*20),round(-anchor[1]*20);tw,th=round(logicalw*20),round(logicalh*20);bounds=rect((x,x+tw,y,y+th));n=max(abs(x).bit_length(),abs(y).bit_length(),1)+1
 s='000011'+bits(n,5)+bits(x,n)+bits(y,n)+'1'
 for dx,dy in ((tw,0),(0,th),(-tw,0),(0,-th)):
  amount=dx or dy
  while amount:
   step=max(-16000,min(16000,amount));amount-=step;nb=abs(step).bit_length()+1;s+='11'+bits(nb-2,4)+('00' if dx else '01')+bits(step,nb)
 s+='000000';shape=tag(32,u16(sid)+bounds+b'\x01\x41'+u16(bid)+matrix(x,y,20*logicalw/w,20*logicalh/h)+b'\0\x10'+pack(s));sprite=tag(39,u16(spid)+u16(1)+tag(26,b'\x06'+u16(1)+u16(sid)+b'\0')+tag(1,b'')+tag(0,b''))
 return bitmap+shape+sprite+export(spid,name)
def build(items,link):
 t=b'';n=1
 for name,p,anchor in items:t+=symbol(Image.open(p),anchor,n,n+1,n+2,name);n+=3
 t+=tag(39,u16(n)+u16(1)+tag(1,b'')+tag(0,b''))+export(n,link)+tag(1,b'')+tag(0,b'');out=swf(rect((0,0,0,0))+b'\0\x0c'+u16(1)+t)
 assert all(str(name) in exports(out) for name,_,_ in items);return out

def shared_symbol(im,anchor,bid,sid,spid,name,bitmap_cache):
 """Scene banks share bitmap payloads even when shape pivots differ."""
 im=im.convert('RGBA');key=hashlib.sha256(u32(im.width)+u32(im.height)+im.tobytes()).digest()
 cached=bitmap_cache.get(key);raw=symbol(im,anchor,bid,sid,spid,name)
 if cached is None:bitmap_cache[key]=bid;return raw
 chunks=[];offset=0
 while offset<len(raw):
  header=struct.unpack_from('<H',raw,offset)[0];offset+=2;code=header>>6;length=header&63
  if length==63:length=struct.unpack_from('<I',raw,offset)[0];offset+=4
  payload=raw[offset:offset+length];offset+=length
  if code==36:continue
  if code==32:
   rect_length=(5+4*(payload[2]>>3)+7)//8;at=2+rect_length
   assert payload[at:at+2]==b'\x01\x41';at+=2
   payload=payload[:at]+u16(cached)+payload[at+2:]
  chunks.append(tag(code,payload))
 return b''.join(chunks)
def register(raw,url,link):
 b=body(raw)
 if url.encode()+b'\0' in b:return raw
 used=[];ts=list(tags(b));defs={2,6,7,10,11,14,20,21,22,32,33,34,35,36,37,39,46,48,60,75,83,84,87,90,91}
 for _,c,p,_ in ts:
  if c in defs and len(p)>=2:used.append(struct.unpack_from('<H',p)[0])
  if c in (57,71):
   i=p.index(0)+1+(2 if c==71 else 0);count=struct.unpack_from('<H',p,i)[0];i+=2
   for _ in range(count):used.append(struct.unpack_from('<H',p,i)[0]);i=p.index(0,i+2)+1
 local=max(used,default=0)+1;assert local<65536;at=next(st for st,c,p,en in ts if c in (39,1,0));p=url.encode()+b'\0'+u16(1)+u16(local)+link.encode()+b'\0';return swf(b[:at]+tag(57,p)+b[at:])
def register_symbols(raw,url,images):
 """Explicit local linkage for every imported symbol, not only the empty link clip.
 ImportAssets dependencies do not expose their other exports to attachMovie.
 """
 b=body(raw);ts=list(tags(b));names={str(name) for name,_,_ in images};local_exports=exports(raw)
 # Rebuild only our ImportAssets / re-export pair on repeated publication.
 own_ids=set();chunks=[b[:ts[0][0]]]
 for st,c,p,en in ts:
  if c==57 and p.split(b'\0',1)[0]==url.encode():
   at=p.index(0)+1;n=struct.unpack_from('<H',p,at)[0];at+=2
   for _ in range(n):own_ids.add(struct.unpack_from('<H',p,at)[0]);at=p.index(0,at+2)+1
   continue
  if c==56:
   at=2;entries=[]
   for _ in range(struct.unpack_from('<H',p)[0]):
    cid=struct.unpack_from('<H',p,at)[0];start=at;at=p.index(0,at+2)+1;name=p[start+2:at-1].decode('latin1')
    if name in names and cid in own_ids:continue
    entries.append(p[start:at])
   if entries:chunks.append(tag(56,u16(len(entries))+b''.join(entries)))
   continue
  chunks.append(b[st:en])
 b=b''.join(chunks);ts=list(tags(b));existing=exports(swf(b));assert not(names&set(existing)), 'A graphic linkage is already owned by another root definition'
 defs={2,6,7,10,11,14,20,21,22,32,33,34,35,36,37,39,46,48,60,75,83,84,87,90,91};used=[]
 for _,c,p,_ in ts:
  if c in defs and len(p)>=2:used.append(struct.unpack_from('<H',p)[0])
  if c in (57,71):
   at=p.index(0)+1+(2 if c==71 else 0);n=struct.unpack_from('<H',p,at)[0];at+=2
   for _ in range(n):used.append(struct.unpack_from('<H',p,at)[0]);at=p.index(0,at+2)+1
 first=max(used,default=0)+1;assert first+len(images)<65536
 entries=b''.join(u16(first+i)+str(name).encode()+b'\0' for i,(name,_,_) in enumerate(images));imported=tag(57,url.encode()+b'\0'+u16(len(images))+entries);exported=tag(56,u16(len(images))+entries)
 at=next(st for st,c,p,en in ts if c in (39,1,0));out=swf(b[:at]+imported+exported+b[at:]);assert names<=set(exports(out));return out
def register_inline(raw,url,images,force_replace=None):
 """Keep imported scenery definitions in the same timeline as attachMovie."""
 b=body(raw);ts=list(tags(b));own=set();inline_defs=set();preserved=set();names={str(n) for n,_,_ in images};force_specs={str(k):v for k,v in (force_replace or {}).items()};force_replace=set(force_specs)
 for _,c,p,_ in ts:
  if c==57 and p.split(b'\0',1)[0]==url.encode():
   i=p.index(0)+1;n=struct.unpack_from('<H',p,i)[0];i+=2
   for _ in range(n):own.add(struct.unpack_from('<H',p,i)[0]);i=p.index(0,i+2)+1
 current=exports(raw);by_id={(c,struct.unpack_from('<H',p)[0]):p for _,c,p,_ in ts if c in (32,36,39,83) and len(p)>=2}
 for name in names&set(current):
  cid=current[name]
  if cid in own:continue
  sprite=by_id.get((39,cid));simple=sprite is not None and ((83,cid-1) in by_id or (32,cid-1) in by_id) and (36,cid-2) in by_id  if simple:simple=sprite[4:6]==tag(26,b'\x06'+u16(1)+u16(cid-1)+b'\0')[:2] and struct.unpack_from('<H',sprite,9)[0]==cid-1  if not simple:   if name in force_replace:own.add(cid)   else:preserved.add(name)   continue
  inline_defs.update((cid,cid-1,cid-2));own.add(cid)
 chunks=[b[:ts[0][0]]]
 for st,c,p,en in ts:
  if c==57 and p.split(b'\0',1)[0]==url.encode():continue
  if c in (32,36,39,83) and struct.unpack_from('<H',p)[0] in inline_defs:continue
  if c==56:
   i=2;entries=[]
   for _ in range(struct.unpack_from('<H',p)[0]):
    start=i;cid=struct.unpack_from('<H',p,i)[0];i=p.index(0,i+2)+1;name=p[start+2:i-1].decode('latin1')
    if cid in own and name in names:continue
    entries.append(p[start:i])
   if entries:chunks.append(tag(56,u16(len(entries))+b''.join(entries)))
  else:chunks.append(b[st:en])
 b=b''.join(chunks);ts=list(tags(b));replace=names-preserved;assert not(replace&set(exports(swf(b)))), 'Existing inline symbols require a recorded backup before replacement'
 used=[];defs={2,6,7,10,11,14,20,21,22,32,33,34,35,36,37,39,46,48,60,75,83,84,87,90,91}
 for _,c,p,_ in ts:
  if c in defs and len(p)>=2:used.append(struct.unpack_from('<H',p)[0])
  if c in (57,71):
   i=p.index(0)+1+(2 if c==71 else 0);n=struct.unpack_from('<H',p,i)[0];i+=2
   for _ in range(n):used.append(struct.unpack_from('<H',p,i)[0]);i=p.index(0,i+2)+1
 replacements=[item for item in images if str(item[0]) in replace];cid=max(used,default=0)+1;assert cid+3*len(replacements)<65536;add=b''
 for name,p,anchor in replacements:  spec=force_specs.get(str(name),{});animation=spec.get('animation') if isinstance(spec,dict) else None  if animation:   source=int(animation['sourceCharacterId']);assert (39,source) in by_id,'No existe el simbolo animado origen '+str(source)   dx,dy=spec['offset'];placed=tag(26,b'\x06'+u16(1)+u16(source)+matrix(dx*20,dy*20)+b'\0')   add+=tag(39,u16(cid)+u16(1)+placed+tag(1,b'')+tag(0,b''))+export(cid,name);cid+=1  else:add+=symbol(Image.open(p),anchor,cid,cid+1,cid+2,name);cid+=3
 at=next(st for st,c,p,en in ts if c==1);out=swf(b[:at]+add+b[at:],raw[3]);assert names<=set(exports(out));return out
class Blob(ctypes.Structure):_fields_=[('size',ctypes.c_uint32),('data',ctypes.POINTER(ctypes.c_char))]
def secret(s):
 raw=base64.b64decode(s);buf=ctypes.create_string_buffer(raw);a=Blob(len(raw),ctypes.cast(buf,ctypes.POINTER(ctypes.c_char)));b=Blob()
 if not ctypes.windll.crypt32.CryptUnprotectData(ctypes.byref(a),None,None,None,None,0,ctypes.byref(b)):raise RuntimeError('Cannot unlock connection')
 try:return ctypes.string_at(b.data,b.size).decode()
 finally:ctypes.windll.kernel32.LocalFree(b.data)
def main():
 ap=argparse.ArgumentParser();ap.add_argument('--map-id',type=int,required=True);ap.add_argument('--library',required=True);ap.add_argument('--clips',required=True);ap.add_argument('--publish',action='store_true');a=ap.parse_args();lib=Path(a.library);clips=Path(a.clips);assert clips.name.lower()=='clips';stamp=datetime.now().strftime('%Y%m%d_%H%M%S');work=Path(os.environ['LOCALAPPDATA'])/'RufusMapEditor'/'map-client-publish'/f'{a.map_id}_{stamp}';work.mkdir(parents=True)
 s=json.loads((Path(os.environ['LOCALAPPDATA'])/'RufusMapEditor/settings.json').read_text(encoding='utf-8-sig'));d=s['Database'];assert re.fullmatch(r'\w+',d['Table']);db=pymysql.connect(host=d['Host'],port=d['Port'],user=d['User'],password=secret(d['PasswordProtectedBase64']),database=d['Database'],connect_timeout=10,cursorclass=pymysql.cursors.DictCursor)
 try:
  with db.cursor() as q:q.execute('SELECT * FROM `'+d['Table']+'` WHERE id=%s',(a.map_id,));row=q.fetchone()
 finally:db.close()
 assert row,'Destination map absent in DB';project=lib/'Maps'/str(a.map_id);m=json.loads((project/f'{a.map_id}.rufmap').read_text(encoding='utf-8-sig'))['map'];txt=(project/f'{a.map_id}_MapData.txt').read_text().strip();assert row['mapData']==txt,'Saved map differs from DB; save/publish it first';assert not row['key'],'Encrypted map requires explicit encoder'
 anchors={}
 for name in ['objects','grounds']:
  root=ET.fromstring((lib/'XML'/f'{name}.xml').read_bytes().split(b'\0',1)[0]);anchors[name]={int(e.findtext('ID')):(int(e.findtext('X')),int(e.findtext('Y'))) for e in root}
 objectids={c.get(k,0) for c in m['cells'] for k in ['object1','object2']} - {0};items=[]
 registryfile=lib/'Dofus20/catalog.json'
 registry=json.loads(registryfile.read_text()) if registryfile.exists() else {'assets':{},'aliases':{}}
 canonical={str(v['id']):v for v in registry['assets'].values()}
 for gid in sorted(objectids):
  entry=canonical.get(str(gid))
  if entry:
   items.append((gid,lib/entry['preview'],anchors['objects'][gid]));CLIENT_PLACEMENTS[str(gid)]=entry['clientGeometry'];continue
  alias=registry['aliases'].get(str(gid))
  if alias:
   entry=registry['assets'][alias['asset']];items.append((gid,lib/entry['preview'],anchors['objects'][gid]));continue
  matches=list((lib/'Images/objects').glob(f'Import20_*/{gid}.png'))
  if not matches:continue
  assert len(matches)==1 and gid in anchors['objects'];items.append((gid,matches[0],anchors['objects'][gid]))
 assert items,'No imported 2.0 objects in this map';bg=m['backgroundId'];bgimg=lib/'Images/backgrounds'/f'{bg}.png';assert bgimg.exists()
 for rootname,ids in [('objects',{str(i[0]) for i in items}),('ground',{str(bg)})]:
  collisions=ids&native_names(clips/(rootname+'.swf'))
  assert not collisions,'Imported IDs collide with native client graphics; reassign before publishing: '+','.join(sorted(collisions))
  assert (clips/(rootname+'.swf')).read_bytes()[3]==7,'Shared container must use the verified native SWF 7 format before publication'
 hdindex=lib/'ClientHD/index.json'
 if hdindex.exists():
  for gid,hd in json.loads(hdindex.read_text()).items():
   if int(gid) in objectids:HD_ASSETS[gid]=dict(hd,resolvedFile=str(lib/hd['file']))
 placementfile=lib/'ClientHD/placements'/f'{a.map_id}.json'
 if placementfile.exists():
  profile=json.loads(placementfile.read_text());assert profile['mapId']==a.map_id
  CLIENT_PLACEMENTS.update(profile['objects'])
 packs=[('objects',f'o_import20_{a.map_id}.swf',items),('ground',f'g_import20_{a.map_id}.swf',[(bg,bgimg,(0,0))])];installs=[]
 for base,filename,images in packs:
  link=f'[Link_import20_{a.map_id}_{base}]';data=build(images,link);(work/filename).write_bytes(data);rootfile=clips/(base+'.swf');assert rootfile.exists();patched=register_inline(rootfile.read_bytes(),'clips/gfx/'+filename,images);installs.extend([(clips/'gfx'/filename,data),(rootfile,patched)])
 name=f"{a.map_id}_{row['fecha']}.swf";assert '/' not in name and '\\' not in name;mapswf=(project/f'{a.map_id}_AME.swf').read_bytes();assert mapswf[:3] in (b'FWS',b'CWS');installs.append((clips.parent/'data/maps'/name,mapswf))
 # Stage and verify every asset before touching the client.
 for target,data in installs:
  if target.exists():shutil.copy2(target,work/(target.name+'.bak'))
  target.parent.mkdir(exist_ok=True,parents=True);tmp=target.with_name(target.name+'.tmp_import20');tmp.write_bytes(data);tmp.replace(target);assert target.read_bytes()==data
 remote=None
 if a.publish:
  cfg=s['LangSftp'];ssh=paramiko.SSHClient();ssh.load_system_host_keys();ssh.set_missing_host_key_policy(paramiko.AutoAddPolicy());ssh.connect(cfg['Host'],port=cfg['Port'],username=cfg['User'],password=secret(cfg['PasswordProtectedBase64']),timeout=15,look_for_keys=False,allow_agent=False)
  try:
   ftp=ssh.open_sftp();directory=posixpath.join(posixpath.dirname(cfg['LangRemotePath'].rstrip('/')),'maps');ftp.stat(directory);remote=posixpath.join(directory,name)
   try:
    with ftp.open(remote,'rb') as f:(work/(name+'.remote.bak')).write_bytes(f.read())
   except FileNotFoundError:pass
   tmp=remote+'.tmp_import20';ftp.putfo(io.BytesIO(mapswf),tmp)
   with ftp.open(tmp,'rb') as f:assert f.read()==mapswf
   try:ftp.posix_rename(tmp,remote)
   except OSError:ftp.rename(tmp,remote)
   ftp.close()
  finally:ssh.close()
 report=dict(mapId=a.map_id,revision=row['fecha'],objects=len(items),hdTextures=len(HD_ASSETS),background=bg,clientClips=str(clips),remoteMap=remote,backups=str(work),sqlModified=False,clientRestartRequired=True,installed=[str(p) for p,_ in installs]);(work/'RESULTADO.json').write_text(json.dumps(report,indent=2));print(json.dumps(report))
if __name__=='__main__':
 try:main()
 except Exception as e:print('ERROR:',type(e).__name__,str(e));raise SystemExit(1)
