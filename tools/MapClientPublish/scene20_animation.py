"""Lossless timeline bridge for script-free Dofus graphic symbols to AVM1."""
import struct,hashlib,json,subprocess,re
from pathlib import Path
import publish_import20 as sw

def rawtags(data,offset=0):
 while offset<len(data):
  value=struct.unpack_from('<H',data,offset)[0];offset+=2;size=value&63;kind=value>>6
  if size==63:size=struct.unpack_from('<I',data,offset)[0];offset+=4
  yield kind,data[offset:offset+size];offset+=size

def convert_timeline(raw,target_fps=None,allow_frame_drop=False):
 body=sw.body(raw);tags=list(sw.tags(body));header=body[:tags[0][0]];fps=struct.unpack_from('<H',header,len(header)-4)[0]/256
 def convert(kind,payload):
  if kind in (72,76,82,86):return b''
  if kind==69:payload=sw.u32(struct.unpack_from('<I',payload)[0]&~8)
  if kind==70:
   flags,flags2=payload[0],payload[1]
   if flags2&8 or (flags2&16 and flags&2):
    end=payload.index(0,4)+1;payload=bytes([flags,flags2&~24])+payload[2:4]+payload[end:]
  if kind==39:
   cid,count=struct.unpack_from('<HH',payload);parts=[];frame=0;total=0
   for c,p in rawtags(payload,4):
    if c==1:
     repeat=1 if target_fps is None else max(0 if allow_frame_drop else 1,round((frame+1)*target_fps/fps)-round(frame*target_fps/fps));frame+=1;total+=repeat;parts.extend([sw.tag(1,b'')]*repeat)
    else:parts.append(convert(c,p))
   payload=sw.u16(cid)+sw.u16(total)+b''.join(parts)
  return sw.tag(kind,payload)
 definitions=[];root=[];ids=[]
 definition_codes={2,6,7,10,11,14,20,21,22,32,33,34,35,36,37,39,46,48,60,75,83,84,87,90,91}
 for _,c,p,_ in tags:
  if c in definition_codes:
   ids.append(struct.unpack_from('<H',p)[0]);definitions.append(convert(c,p))
  elif c not in (0,1,9,69,76,82,86,72):root.append(convert(c,p))
 return b''.join(definitions),b''.join(root),max(ids,default=0)+1,header,fps

def compile_action(script,folder,java,ffdec,stub):
 folder=Path(folder);source=folder/'scripts/frame_1';source.mkdir(parents=True,exist_ok=True)
 (source/'DoAction.as').write_text(script,encoding='utf-8');dest=folder/'action.swf'
 result=subprocess.run([str(java),'-jar',str(ffdec),'-importScript',str(stub),str(dest),str(source.parent)],capture_output=True,text=True)
 if result.returncode or 'SEVERE' in result.stderr:raise RuntimeError(result.stderr)
 return next(p for _,c,p,_ in sw.tags(sw.body(dest.read_bytes())) if c==12)

def clock_driver(fps):
 return '''function tickTree(mc,now,freeze,depth){
if(mc==undefined||depth>24)return;if(mc.s20Born==undefined)mc.s20Born=now;
if(mc._totalframes>1&&!freeze){var frame=1+Math.floor((now-mc.s20Born)*SOURCEFPS/1000)%mc._totalframes;if(mc._currentframe!=frame)mc.gotoAndStop(frame);else mc.stop();}else{if(mc._currentframe!=1)mc.gotoAndStop(1);else mc.stop();}
for(var key in mc){var child=mc[key];if(typeof(child)=="movieclip"&&child._parent==mc)tickTree(child,now,false,depth+1);}
}
'''.replace('SOURCEFPS',str(fps))

def entity_wrapper(bone,has_start,start_ms,idle_name,start_name,fps=25):
 return clock_driver(fps)+'''stop();
var cfg=this._name.split("__s20__")[1];var parts=cfg==undefined?[0,0,0,0]:cfg.split("_");
this.s20Play=Number(parts[0])==1;this.s20Static=Number(parts[1])==1;
this.s20Min=Number(parts[2]);this.s20Max=Number(parts[3]);this.s20Events=0;
function idle(){if(this.visual!=undefined)this.visual.removeMovieClip();this.visual=this.attachMovie(IDLE,"visual",1);if(!this.s20Static||!this.s20Play)this.visual.gotoAndStop(1);this.s20State="idle";}
function active(){if(this.visual!=undefined)this.visual.removeMovieClip();this.visual=this.attachMovie(START,"visual",1);this.s20Started=getTimer();this.s20Events++;this.s20State="active";}
function schedule(){this.s20Next=getTimer()+this.s20Min+Math.random()*Math.max(0,this.s20Max-this.s20Min);}
idle();schedule();
if(this.s20Play&&HASSTART&&this.s20Max<=0)active();
this.onEnterFrame=function(){var now=getTimer();if(this.s20Play&&HASSTART){if(this.s20State=="active"){
 if(now-this.s20Started>=DURATION){if(this.s20Max>0){idle();}else{active();}}
}else if(now>=this.s20Next){schedule();active();}}
tickTree(this.visual,now,this.s20State=="idle"&&(!this.s20Static||!this.s20Play),0);};
'''.replace('HASSTART','true' if has_start else 'false').replace('IDLE',json.dumps(idle_name)).replace('START',json.dumps(start_name)).replace('DURATION',str(start_ms))

def placement_name(piece,asset=None):
 config=piece.get('animation')
 if not asset or not asset.get('nativeFile'):return piece['id']
 config=config or {'playAnimation':True,'playAnimStatic':True,'minDelaySeconds':0,'maxDelaySeconds':0}
 values=[2 if asset.get('nativeKind')=='graphic' else 1,int(config['playAnimation']),int(config['playAnimStatic']),round(config['minDelaySeconds']*1000),round(config['maxDelaySeconds']*1000),asset['sourceFps'],asset.get('startDurationMs',0),int(asset.get('hasStart',False))]
 return piece['id']+'__s20__'+'_'.join(map(str,values))

def cell_driver():
 return '''function s20Drive(mc,now,fps,freeze,depth){
if(mc==undefined||depth>24)return;if(mc.s20Born==undefined)mc.s20Born=now;
var frame=freeze?1:1+Math.floor((now-mc.s20Born)*fps/1000)%mc._totalframes;
if(mc._currentframe!=frame)mc.gotoAndStop(frame);else mc.stop();
for(var key in mc){var child=mc[key];if(typeof(child)=="movieclip"&&child._parent==mc)s20Drive(child,now,fps,false,depth+1);}}
function s20Reset(mc,now,depth){if(mc==undefined||depth>24)return;mc.s20Born=now;mc.gotoAndStop(1);for(var key in mc){var child=mc[key];if(typeof(child)=="movieclip"&&child._parent==mc)s20Reset(child,now,depth+1);}}
function s20Idle(mc,now){mc.s20State="idle";mc.s20Idle._visible=true;mc.s20Active._visible=false;s20Reset(mc.s20Idle,now,0);}
function s20Active(mc,now){mc.s20State="active";mc.s20Events++;mc.s20Started=now;mc.s20Idle._visible=false;mc.s20Active._visible=true;s20Reset(mc.s20Active,now,0);mc.s20Next=now+mc.s20Min+Math.random()*Math.max(0,mc.s20Max-mc.s20Min);}
this.s20Clips=[];this.s20DriverVersion=2;function s20Collect(){var now=getTimer();
for(var key in this){var mc=this[key];if(typeof(mc)!="movieclip"||mc._parent!=this||mc._name.indexOf("__s20__")<0||mc.s20Initialized)continue;
var cfg=mc._name.split("__s20__")[1].split("_");mc.s20Kind=Number(cfg[0]);mc.s20Play=Number(cfg[1])==1;mc.s20Static=Number(cfg[2])==1;mc.s20Min=Number(cfg[3]);mc.s20Max=Number(cfg[4]);mc.s20Fps=Number(cfg[5]);mc.s20Duration=Number(cfg[6]);mc.s20HasStart=Number(cfg[7])==1;mc.s20Events=0;
if(mc.s20Kind==1&&mc.s20Idle==undefined)continue;if(mc.s20Kind==2&&mc.s20Graphic==undefined)continue;mc.s20Initialized=true;
if(mc.s20Kind==1){mc.s20Idle._alpha=100;mc.s20Active._alpha=100;s20Idle(mc,now);mc.s20Next=now+mc.s20Min+Math.random()*Math.max(0,mc.s20Max-mc.s20Min);if(mc.s20Play&&mc.s20HasStart&&mc.s20Max<=0)s20Active(mc,now);}
this.s20Clips.push(mc);}}
s20Collect();this.onEnterFrame=function(){s20Collect();var now=getTimer();for(var i=0;i<this.s20Clips.length;i++){
var mc=this.s20Clips[i];if(mc.s20Kind==2){s20Drive(mc.s20Graphic,now,mc.s20Fps,false,0);continue;}
if(mc.s20Play&&mc.s20HasStart){if(mc.s20State=="active"){if(now-mc.s20Started>=mc.s20Duration){if(mc.s20Max>0)s20Idle(mc,now);else s20Active(mc,now);}}else if(now>=mc.s20Next)s20Active(mc,now);}
if(mc.s20State=="active")s20Drive(mc.s20Active,now,mc.s20Fps,false,0);else s20Drive(mc.s20Idle,now,mc.s20Fps,!mc.s20Static||!mc.s20Play,0);
}};'''

def cxform(tint):
 values=[round(v*256) for v in tint];n=max(abs(v).bit_length()+1 for v in values)
 return sw.pack('01'+sw.bits(n,4)+''.join(sw.bits(v,n) for v in values))

