"""Experimental native per-cell streaming package, using map-local object IDs.
No game installation, database writes or native global constant changes.
"""
from pathlib import Path,PurePosixPath
from PIL import Image
import argparse,json,hashlib,collections,math,re
import publish_import20 as sw
from scene20_affine import matrix as affine_matrix,offset as anchor_offset
from scene20_animation import placement_name,cxform,cell_driver
from scene20_placement import placement_action

def compile_stream(scene_path,output,asset_url):
 scene_path=Path(scene_path).resolve();output=Path(output).resolve();rawscene=scene_path.read_bytes();d=json.loads(rawscene.decode('utf-8'))
 assert d['format']=='rufus.scene20' and d['version']==1 and len(d['sourceCells'])==560
 assert sorted(c['id'] for c in d['sourceCells'])==list(range(560))
 assert re.fullmatch(r'[A-Za-z0-9_./-]+',asset_url) and '..' not in PurePosixPath(asset_url).parts
 output.mkdir(parents=True,exist_ok=True);symbols={};bitmap_cache={};defs=b'';nextid=1;groups=collections.defaultdict(list)
 def target(cid):
  row,col=divmod(cid,14);return (row//2)*29+(15 if row%2 else 0)+col
 def center(cid):
  row,off=divmod(cid,29);odd=off>=15;col=off-15 if odd else off
  return col*53+(26.5 if odd else 0),row*27+(13.5 if odd else 0)-heights.get(cid,0)
 heights={target(c['id']):round(c.get('floor',0)*27/43*20)/20 for c in d['sourceCells'] if c.get('floor') not in (0,-1280)}
 def add_symbol(im,size,anchor,name):
  nonlocal defs,nextid
  sw.CLIENT_PLACEMENTS[name]={'size':size,'anchor':anchor};defs+=sw.shared_symbol(im,(0,0),nextid,nextid+1,nextid+2,name,bitmap_cache);nextid+=3
 def placement(local,depth,x,y,name):
  tint=tints.get(name,[1,1,1,1]);color=cxform(tint) if tint!=[1,1,1,1] else b''
  return sw.tag(26,bytes([0x2e if color else 0x26])+sw.u16(depth)+sw.u16(local)+affine_matrix(round(x*20),round(y*20),transforms.get(name))+color+name.encode()+b'\0')
 transforms={};tints={};native_files={}
 existing=bool(d.get('nativeCells'));original_ids={}
 if existing:assert len(d['nativeCells'])==595
 for p in sorted(d['pieces'],key=lambda p:(p['layer'],p['sourceCell'],p['order'])):
  assert p['layer'] in (-1000,0,2,1000) and 0<=p['sourceCell']<560
  if existing:assert type(p['nativeCell']) is int and 0<=p['nativeCell']<595
  assert all(math.isfinite(p[k]) for k in ['x','y','width','height'])
  key=(p['asset'],p['width'],p['height'],p.get('renderAnchorX',0),p.get('renderAnchorY',0))
  asset=d['assets'][p['asset']];native=bool(asset.get('nativeFile'))
  if key not in symbols:
   file=(scene_path.parent/asset['file']).resolve()
   assert file.is_relative_to(scene_path.parent) and hashlib.sha256(file.read_bytes()).hexdigest()==asset['sha256'].lower()
   name=f'appearance_{len(symbols)}';symbols[key]=name
   if native:
    nf=(scene_path.parent/asset['nativeFile']).resolve();assert nf.is_relative_to(scene_path.parent) and hashlib.sha256(nf.read_bytes()).hexdigest()==asset['nativeSha256'].lower()
    native_files[asset['nativeSha256']]=str(nf);url='clips/map20/animations/'+asset['nativeSha256']+'.swf'
    defs+=sw.tag(57,url.encode()+b'\0'+sw.u16(1)+sw.u16(nextid)+asset['nativeExport'].encode()+b'\0')+sw.export(nextid,name);nextid+=1
   else:add_symbol(Image.open(file),[p['width'],p['height']],[key[3],key[4]],name)
  layer=1 if p['layer']<=0 else 2;cid=p['nativeCell'] if existing else (0 if p['layer']==-1000 else 594 if p['layer']==1000 else target(p['sourceCell']))
  if existing:
   assert p['nativeGfxId']==d['nativeCells'][cid]['object'+str(layer)]
   original_ids[(layer,cid)]=p['nativeGfxId']
  x,y=center(cid);ax,ay=anchor_offset(p);runtime_name=placement_name(p,asset);m=list(p.get('transform',[1,0,0,1]))
  if native:
   sx=p['width']/asset['width']*asset.get('previewScale',1);sy=p['height']/asset['height']*asset.get('previewScale',1);m=[m[0]*sx,m[1]*sx,m[2]*sy,m[3]*sy]
  transforms[runtime_name]=m;tints[runtime_name]=p.get('tint',[1,1,1,1]);groups[(layer,cid)].append({'name':runtime_name,'symbol':symbols[key],'x':p['x']-x+ax,'y':p['y']-y+ay,'native':native,'selfTimed':asset.get('nativeKind')=='selfTimed'})
 # Solid background is generated once, not a flattened scene.
 if not existing:
  bg=d['background'];add_symbol(Image.new('RGBA',(d['width'],d['height']),((bg>>16)&255,(bg>>8)&255,bg&255,255)),[d['width'],d['height']],[0,0],'scene_background')
  groups[(1,0)].insert(0,{'name':'scene_background','symbol':'scene_background','x':0,'y':0})
 header=sw.rect((0,0,0,0))+b'\0\x0c'+sw.u16(1)
 assets=sw.swf(header+defs+sw.tag(1,b'')+sw.tag(0,b''),7);(output/'assets.swf').write_bytes(assets)
 cells=d['nativeCells'] if existing else [{'active':True,'los':False,'movement':0,'ground':0,'object1':0,'object2':0,'level':7,'slope':1,'io':False} for _ in range(595)]
 if existing:
  assert all(c['level']==7 and c['ground']==0 and c['slope']==1 and not c.get('io') and not c.get('flipG') and not c.get('rotG') and not c.get('flipO1') and not c.get('flipO2') and c.get('rotO1',0)==0 for c in cells)
 else:
  for source in d['sourceCells']:
   c=cells[target(source['id'])];c['los']=source.get('los',False);c['movement']=4 if source.get('mov',False) and not source.get('nonWalkableDuringRP',False) and not source.get('absent',False) else 0
   if source.get('floor') not in (0,-1280):c['level']=max(0,min(15,7+round(source['floor']*27/43/20)))
 bindings=[];emitted={}
 for (layer,cid),parts in sorted(groups.items()):
  virtual_id=original_ids[(layer,cid)] if existing else cid+1+(595 if layer==2 else 0);cells[cid]['object'+str(layer)]=virtual_id
  assert type(virtual_id) is int and 0<virtual_id<16384
  names=list(dict.fromkeys(p['symbol'] for p in parts));local={name:i+1 for i,name in enumerate(names)}
  imports=asset_url.encode()+b'\0'+sw.u16(len(names))+b''.join(sw.u16(local[name])+name.encode()+b'\0' for name in names)
  timeline=sw.tag(57,imports)
  for depth,p in enumerate(parts,1):timeline+=placement(local[p['symbol']],depth,p['x'],p['y'],p['name'])
  if any(p.get('native') and not p.get('selfTimed') for p in parts):
   driver=Path(__file__).with_name('scene20_driver.bin').read_bytes();meta=json.loads(Path(__file__).with_name('scene20_driver.json').read_text())
   assert hashlib.sha256(driver).hexdigest()==meta['bytecodeSha256'] and hashlib.sha256(cell_driver().encode()).hexdigest()==meta['sourceSha256'],'Animation driver is stale'
   timeline+=sw.tag(12,driver)
  x,y=center(cid);timeline+=sw.tag(12,placement_action(x,y))
  data=sw.swf(header+timeline+sw.tag(1,b'')+sw.tag(0,b''),7);file=output/f'{virtual_id}.swf'
  if virtual_id in emitted:assert emitted[virtual_id]==data,'Repeated native GFX ID needs a different placement; cannot preserve existing MapData'
  emitted[virtual_id]=data
  file.write_bytes(data)
  x,y=center(cid);bindings.append({'layer':layer,'cell':cid,'virtualGfxId':virtual_id,'x':x,'y':y,'pieceNames':[p['name'] for p in parts],'sha256':hashlib.sha256(data).hexdigest()})
 alphabet='abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_'
 def encode(c):
  g,a,b=c['ground'],c['object1'],c['object2'];n=[0]*10;n[0]=(32 if c['active'] else 0)|int(c['los'])|((g&0x600)>>6)|((a&0x2000)>>11)|((b&0x2000)>>12)
  n[1]=c['level'];n[2]=(c['movement']<<3)|((g>>6)&7);n[3]=g&63;n[4]=(c['slope']<<2)|((a>>12)&1);n[5]=(a>>6)&63;n[6]=a&63;n[7]=(b>>12)&1;n[8]=(b>>6)&63;n[9]=b&63
  return ''.join(alphabet[i] for i in n)
 mapdata=''.join(encode(c) for c in cells);(output/'MapData-candidato.txt').write_text(mapdata,encoding='ascii')
 (output/'NATIVE-RESOURCES.json').write_text(json.dumps({'files':native_files,'heights':heights},indent=2),encoding='utf-8')
 manifest={'placementFinalizer':'canonical-root-after-fullLoaded-v1','sourceMapId':d['sourceMapId'],'destinationMapId':d.get('destinationMapId'),'existingMapDataPreserved':existing,'sourceSceneSha256':hashlib.sha256(rawscene).hexdigest(),'assetsSha256':hashlib.sha256(assets).hexdigest(),'assetUrl':asset_url,'cells':cells,'bindings':bindings,'pieceCount':len(d['pieces']),'groups':len(bindings),'sharedAppearanceSymbols':len(symbols),'sharedTextureBitmaps':len(bitmap_cache),'sourceCellsPreserved':d['sourceCells'],'nativeGlobalsChanged':False,'readyForGame':False,'nativeLoaderIntegrationPending':True}
 (output/'STREAMING.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding='utf-8')
 return {k:v for k,v in manifest.items() if k not in ('cells','bindings','sourceCellsPreserved')}

if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('scene');p.add_argument('--output',required=True);p.add_argument('--asset-url',required=True);a=p.parse_args();print(json.dumps(compile_stream(a.scene,a.output,a.asset_url),indent=2))
