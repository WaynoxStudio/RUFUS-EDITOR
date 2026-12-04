# Read-only native preview probe. No client copies, sockets to game, accounts or shared objects.
from pathlib import Path
import ast,ctypes,secrets,subprocess,struct,zlib,json,threading,http.server,urllib.parse,time,hashlib,collections,argparse,re
from PIL import Image
REPO=Path(__file__).resolve().parents[2];CLIENT=Path('C:/Users/rubez/Desktop/RufusRetro/cliente/resources/app/retroclient');WS=Path('C:/Users/rubez/.codex/.chatgpt-projects/g-p-6829e25336708191b99e0191c454131c')
CLOCK_START=time.monotonic();OUT=Path(__file__).parent;ARGS=argparse.ArgumentParser();ARGS.add_argument('--timeout',type=int,default=50);ARGS.add_argument('--runid',default=time.strftime('%Y%m%d_%H%M%S'));ARGS=ARGS.parse_args();assert 1<=ARGS.timeout<=300 and re.fullmatch(r'[A-Za-z0-9_-]+',ARGS.runid);TOKEN=secrets.token_hex(20);events=[];requests=[];results=[];images={};done=threading.Event();commands=collections.deque();revision=0;active=None;current=None;captures=[];body=10;phase='setup';errors=[];extras={}
def tags(raw):
 b=raw[:8]+(zlib.decompress(raw[8:])if raw[:3]==b'CWS'else raw[8:]);q=8+(5+4*(b[8]>>3)+7)//8+4
 while q+2<=len(b):
  h=struct.unpack_from('<H',b,q)[0];q+=2;c=h>>6;n=h&63
  if n==63:n=struct.unpack_from('<I',b,q)[0];q+=4
  d=b[q:q+n];q+=n;yield c,d
  if c==0:break
def tag(c,d):return struct.pack('<H',(c<<6)|len(d))+d if len(d)<63 else struct.pack('<HI',(c<<6)|63,len(d))+d
def rect(w,h):
 vals=[0,w*20,0,h*20];n=max(v.bit_length()+1 for v in vals);bits=f'{n:05b}'+''.join(f'{v:0{n}b}'for v in vals);bits+='0'*((-len(bits))%8);return int(bits,2).to_bytes(len(bits)//8,'big')
lt=list(tags((CLIENT/'loader.swf').read_bytes()));assert lt[804][0]==59
bootbody=rect(512,480)+struct.pack('<HH',25*256,1)+tag(9,b'\xff\xff\xff')+tag(12,lt[804][1][2:])+tag(12,(OUT/'assets/NativeWearablePreview.action').read_bytes())+tag(1,b'')+tag(0,b'')
BOOT=b'FWS\x08'+struct.pack('<I',len(bootbody)+8)+bootbody
cases=collections.deque((b,p,d)for b in [10,11]for p in ['static','walk','run']for d in range(8))
def enqueue(action,**kw):commands.append(dict(action=action,**kw))
for slot,gfx in [(1,'16_1'),(2,'17_1'),(3,'18_1')]:enqueue('accessory',slot=slot,gfx=gfx)
enqueue('view',x=256,y=360,zoom=300)
enqueue('body',body='clips/sprites/10.swf')
def get_raster(values):
 raw=bytearray()
 for part in values['argbRle'][0].split(','):
  n,h=part.split(':');value=int(h,16)&0xffffffff;raw.extend(bytes([(value>>16)&255,(value>>8)&255,value&255,(value>>24)&255])*int(n,36))
 assert len(raw)==512*480*4
 return bytes(raw)
def process(values):
 global active,current,phase,body
 kind=values.get('kind',[''])[0];payload=urllib.parse.parse_qs(values.get('payload',[''])[0]);events.append({'elapsedMs':round((time.monotonic()-CLOCK_START)*1000),'kind':kind,'payload':payload,'keyrev':values.get('keyrev',[''])[0]})
 if kind in ['bodyError','draftError','missingPose']:errors.append(events[-1])
 if kind=='command':active=None
 if kind=='bodyReady' and phase=='setup':phase='cases';next_case()
 if kind=='capture':
  rgba=get_raster(values);seq=int(values['frameSequence'][0]);alpha=sum(rgba[i]>0 for i in range(3,len(rgba),4));entry={'seq':seq,'alphaPixels':alpha,'sha256':hashlib.sha256(rgba).hexdigest(),'phase':phase,'case':current,'keyrev':values.get('keyrev',[''])[0],'anchors':{k:v for k,v in values.items()if k.startswith('anchor')},'nativeMetrics':payload};captures.append(entry)
  captureBeforeCommandAck=active is not None and active.get('action')=='capture' and str(active.get('keyrev'))==values.get('keyrev',[''])[0]
  if values.get('keyrev',[''])[0]!=str(revision) or commands or (active is not None and not captureBeforeCommandAck) or alpha<=100 or float(payload.get('poseAge',['0'])[0])<100:return
  if phase=='cases' and current:
   anchors=entry['anchors']
   if not all(float(anchors.get('anchor'+str(slot)+'_artWidth',['0'])[0])>0 for slot in [1,2]):return
   expectedBody='clips/sprites/'+str(current[0])+'.swf'
   if payload.get('body')!=[expectedBody] or payload.get('animation')!=[current[1]] or payload.get('direction')!=[str(current[2])]:return
   results.append(entry);images[str(current)]=rgba
   if len(results)%8==0:print('NATIVE_CASES',len(results),flush=True)
   next_case()
  elif phase=='playing':
   extras.setdefault('playing',[]).append(entry)
   if len(extras['playing'])==2:
    phase='pause';enqueue('play',play='false');enqueue('capture')
  elif phase=='pause':
   extras.setdefault('paused',[]).append(entry)
   if len(extras['paused'])>=2:
    phase='transform';enqueue('transform',slot=1,x=12,y=-8,scaleX=110,scaleY=110,rotation=7)
   else:enqueue('capture')
  elif phase=='transform':
   extras['transformed']=entry;images['transformed']=rgba;phase='inherited';enqueue('pose',name='static',direction=2)
  elif phase=='inherited':
   extras['inherited']=entry;images['inherited']=rgba;phase='reset';enqueue('transform',slot=1,x=0,y=0,scaleX=100,scaleY=100,rotation=0)
  elif phase=='reset':
   extras['reset']=entry;images['reset']=rgba;phase='finalImage';enqueue('view',x=256,y=360,zoom=500);enqueue('capture')
  elif phase=='finalImage':
   extras['finalImage']=entry;images['finalImage']=rgba;phase='done';done.set()

def next_case():
 global current,phase,body
 if not cases:
  phase='playing';current=None;body=10;enqueue('body',body='clips/sprites/10.swf');enqueue('pose',name='walk',direction=1);enqueue('play',play='true');return
 current=cases.popleft();b,p,d=current
 if body!=b:body=b;enqueue('body',body=f'clips/sprites/{b}.swf')
 enqueue('pose',name=p,direction=d)
class Handler(http.server.BaseHTTPRequestHandler):
 def log_message(self,*a):pass
 def respond(self,data,ctype='application/x-www-form-urlencoded'):
  self.send_response(200);self.send_header('Content-Type',ctype);self.send_header('Content-Length',str(len(data)));self.end_headers();self.wfile.write(data)
 def do_GET(self):
  global revision,active
  u=urllib.parse.urlsplit(self.path);requests.append(u.path)
  if u.path=='/boot.swf':self.respond(BOOT,'application/x-shockwave-flash');return
  if u.path=='/poll':
   if urllib.parse.parse_qs(u.query).get('token')!=[TOKEN]:self.send_error(403);return
   if active is None and commands:
    revision+=1;active=commands.popleft();active['keyrev']=revision
   self.respond(urllib.parse.urlencode(active or {'keyrev':revision,'action':'none'}).encode());return
  if u.path.startswith('/clips/'):
   p=(CLIENT/u.path.lstrip('/')).resolve()
   if not p.is_relative_to(CLIENT)or not p.is_file():self.send_error(404);return
   self.respond(p.read_bytes(),'application/x-shockwave-flash');return
  self.send_error(404)
 def do_POST(self):
  u=urllib.parse.urlsplit(self.path)
  if u.path!='/event'or urllib.parse.parse_qs(u.query).get('token')!=[TOKEN]:self.send_error(403);return
  try:process(urllib.parse.parse_qs(self.rfile.read(int(self.headers['Content-Length'])).decode()));self.respond(b'ack=1')
  except Exception as e:errors.append(str(e));self.respond(b'ack=0');done.set()
server=http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler);threading.Thread(target=server.serve_forever,daemon=True).start()
src=(WS/'probar_tymador_combate_real_dos_exe.py').read_text();tree=ast.parse(src);node=next(n for n in tree.body if isinstance(n,ast.ClassDef)and n.name=='NativeProjector');code=ast.get_source_segment(src,node).replace('subprocess.list2cmdline([str(exe)])','subprocess.list2cmdline([str(exe),URL])');scope={'ctypes':ctypes,'secrets':secrets,'subprocess':subprocess,'URL':f'http://127.0.0.1:{server.server_port}/boot.swf?token={TOKEN}'};exec(compile(code,'native-private-projector','exec'),scope)
player=None;started=time.time()
try:
 player=scope['NativeProjector'](Path('C:/Program Files (x86)/Adobe Flash CS6/Players/FlashPlayer.exe'),REPO)
 done.wait(ARGS.timeout)
finally:
 if player:
  if player.poll() is None:player.terminate()
  player.close()
 server.shutdown();server.server_close()
 raw={'finished':done.is_set(),'seconds':time.time()-started,'results':results,'extras':extras,'captures':captures,'events':events,'requests':requests,'errors':errors,'playerClosed':True,'clientWrites':0,'sourceActionSHA':hashlib.sha256((OUT/'assets/NativeWearablePreview.action').read_bytes()).hexdigest()};(OUT/('native_probe_'+raw['sourceActionSHA'][:12]+'_'+ARGS.runid+'_raw.json')).write_text(json.dumps(raw,ensure_ascii=False,indent=2))
paused=extras.get('paused',[])
def slot_matrix(entry):return {k:v for k,v in entry['anchors'].items() if k.startswith('anchor1_') and k.split('_')[-1] in ['a','b','c','d','tx','ty','sourcePath']}
checks={'all48':len(results)==48,'allHatsCapes':len(results)==48 and all(all(float(x['anchors'].get('anchor'+str(slot)+'_artWidth',['0'])[0])>0 for slot in [1,2])for x in results),'playingChanges':len(extras.get('playing',[]))==2 and extras['playing'][0]['sha256']!=extras['playing'][1]['sha256'],'pausedStable':len(paused)>=2 and paused[-1]['sha256']==paused[-2]['sha256'],'transformChangesRaster':bool(paused) and 'transformed'in extras and paused[-1]['sha256']!=extras['transformed']['sha256'],'nativeAnchorUnchangedByTransform':bool(paused) and 'transformed'in extras and slot_matrix(paused[-1])==slot_matrix(extras['transformed']),'inheritedTransformChangesRasterOnReset':'inherited'in extras and 'reset'in extras and extras['inherited']['sha256']!=extras['reset']['sha256'],'finalNativeZoom500':extras.get('finalImage',{}).get('nativeMetrics',{}).get('rootA')==['5'],'noErrors':not errors}
passed=all(checks.values())
print(json.dumps({'passed':passed,'checks':checks,'cases':len(results),'nonempty':sum(x['alphaPixels']>100 for x in results),'pausedCaptures':len(paused),'pauseIdentical':len(paused)>=2 and paused[-1]['sha256']==paused[-2]['sha256'],'errors':errors,'requests':len(requests),'events':len(events),'playerClosed':True,'seconds':time.time()-started,'raw':str(OUT/('native_probe_'+raw['sourceActionSHA'][:12]+'_'+ARGS.runid+'_raw.json'))},ensure_ascii=False),flush=True)
if 'finalImage' in images:
 Image.frombytes('RGBA',(512,480),images['finalImage']).save(OUT/('native_preview_final_'+raw['sourceActionSHA'][:12]+'_'+ARGS.runid+'.png'))
if images:
 sheet=Image.new('RGBA',(8*160,7*160),'white')
 for i,(key,rgba) in enumerate(images.items()):
  im=Image.frombytes('RGBA',(512,480),rgba);im.thumbnail((160,160));sheet.alpha_composite(im,((i%8)*160,(i//8)*160))
 sheet.save(OUT/'native_probe_sheet.png')
