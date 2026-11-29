"""Compile independent scene pieces to a map-local SWF bank. Never deploys."""
from pathlib import Path
from PIL import Image
import argparse,json,hashlib,collections,math
import publish_import20 as sw
from scene20_affine import matrix as affine_matrix,offset as anchor_offset
from scene20_animation import placement_name,cxform,cell_driver

def compile_scene(path,output):
 path=Path(path).resolve();output=Path(output).resolve();source_bytes=path.read_bytes();d=json.loads(source_bytes.decode('utf-8'))
 assert d['format']=='rufus.scene20' and d['version']==1
 assert len({p['id'] for p in d['pieces']})==len(d['pieces'])
 output.mkdir(parents=True,exist_ok=True);definitions=b'';nextid=1;symbols={};bitmap_cache={};groups=collections.OrderedDict()
 def sprite(cid,parts):return sw.tag(39,sw.u16(cid)+sw.u16(1)+parts+sw.tag(1,b'')+sw.tag(0,b''))
 def place(cid,depth,x,y,name,transform=None,tint=None):
  color=cxform(tint) if tint and tint!=[1,1,1,1] else b''
  return sw.tag(26,bytes([0x2e if color else 0x26])+sw.u16(depth)+sw.u16(cid)+affine_matrix(round(x*20),round(y*20),transform)+color+name.encode()+b'\0')
 pieces=sorted(d['pieces'],key=lambda p:(p['layer'],p.get('nativeCell') if p.get('nativeCell') is not None else p['sourceCell'],p['order']))
 for p in pieces:
  assert all(math.isfinite(p[k]) for k in ('x','y','width','height')) and p['width']>0 and p['height']>0
  key=(p['asset'],p['width'],p['height'],p.get('renderAnchorX',0),p.get('renderAnchorY',0))
  if key not in symbols:
   a=d['assets'][p['asset']];assetpath=(path.parent/a['file']).resolve()
   assert assetpath.is_relative_to(path.parent) and not Path(a['file']).is_absolute()
   raw=assetpath.read_bytes();assert hashlib.sha256(raw).hexdigest().lower()==a['sha256'].lower()
   name='asset_'+str(len(symbols));sw.CLIENT_PLACEMENTS[name]={'size':[p['width'],p['height']],'anchor':[p.get('renderAnchorX',0),p.get('renderAnchorY',0)]}
   if a.get('nativeFile'):
    nf=(path.parent/a['nativeFile']).resolve();assert nf.is_relative_to(path.parent) and hashlib.sha256(nf.read_bytes()).hexdigest()==a['nativeSha256'].lower()
    url='clips/map20/animations/'+a['nativeSha256']+'.swf';definitions+=sw.tag(57,url.encode()+b'\0'+sw.u16(1)+sw.u16(nextid)+a['nativeExport'].encode()+b'\0');symbols[key]=nextid;nextid+=1
   else:definitions+=sw.shared_symbol(Image.open(assetpath),(0,0),nextid,nextid+1,nextid+2,name,bitmap_cache);symbols[key]=nextid+2;nextid+=3
  cell=p.get('nativeCell') if p.get('nativeCell') is not None else p['sourceCell']
  groups.setdefault((p['layer'],cell),[]).append((p,symbols[key]))
 groupdefs=b'';scene=b'';bindings=[]
 for depth,((layer,cell),children) in enumerate(groups.items(),1):
  # Bank-local exports, not globally reserved native GFX IDs.
  name=f'cell_{layer}_{cell}';parts=b''
  if children[0][0].get('nativeCell') is not None:
   row,off=divmod(cell,29);odd=off>=15;col=off-15 if odd else off;x=col*53+(26.5 if odd else 0);y=row*27+(13.5 if odd else 0)
  else:
   row,col=divmod(cell,14);x=col*53+(26.5 if row%2 else 0);y=row*13.5
  if layer not in (0,2):x=y=0
  for subdepth,(p,cid) in enumerate(children,1):
   ax,ay=anchor_offset(p);m=list(p.get('transform',[1,0,0,1]));a=d['assets'][p['asset']]
   if a.get('nativeFile'):
    sx=p['width']/a['width']*a.get('previewScale',1);sy=p['height']/a['height']*a.get('previewScale',1);m=[m[0]*sx,m[1]*sx,m[2]*sy,m[3]*sy]
   parts+=place(cid,subdepth,p['x']-x+ax,p['y']-y+ay,placement_name(p,a),m,p.get('tint'))
  if any(d['assets'][p['asset']].get('nativeFile') for p,_ in children):parts+=sw.tag(12,Path(__file__).with_name('scene20_driver.bin').read_bytes())
  groupdefs+=sprite(nextid,parts)+sw.export(nextid,name)
  scene+=place(nextid,depth,x,y,name);bindings.append({'layer':layer,'sourceCell':cell,'export':name,'pieces':[p['id'] for p,_ in children]});nextid+=1
 sceneid=nextid;nextid+=1;assert nextid<65536
 scenecontent=definitions+groupdefs+sprite(sceneid,scene)+sw.export(sceneid,'scene')+sw.tag(1,b'')+sw.tag(0,b'')
 header=sw.rect((0,round(d['width']*20),0,round(d['height']*20)))+b'\0\x0c'+sw.u16(1)
 result=sw.swf(header+scenecontent,7);dst=output/f"{d['sourceMapId']}.bank.swf";dst.write_bytes(result)
 manifest={'sourceMapId':d['sourceMapId'],'sourceSceneSha256':hashlib.sha256(source_bytes).hexdigest(),'bankSha256':hashlib.sha256(result).hexdigest(),'pieces':len(pieces),'sharedAppearanceSymbols':len(symbols),'groups':len(groups),'bindings':bindings,'sourceCells':d['sourceCells'],'background':d['background'],'readyForGame':False,'note':'Local bank compiler. Requires scene-aware editor and client map-bank loader; not a native .rufmap or DB publication.'}
 (output/f"{d['sourceMapId']}.bank.json").write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding='utf-8')
 return {k:v for k,v in manifest.items() if k not in ('bindings','sourceCells')}

if __name__=='__main__':
 a=argparse.ArgumentParser();a.add_argument('scene');a.add_argument('--output',required=True);v=a.parse_args();print(json.dumps(compile_scene(v.scene,v.output),indent=2))
