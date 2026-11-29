// Isolated AS2 bank lifecycle. Not installed in the game core.
// A failed/stale bank never replaces the last valid scene.
_global.RufusScene20BankLoader = function(host) {
 var owner = {host:host,serial:0,active:undefined,pending:undefined};
 owner.cancel = function() {
  this.serial++;
  if(this.pending!=undefined) {
   var p=this.pending;this.pending=undefined;
   _global.clearInterval(p.timer);p.loader.removeListener(p.listener);p.loader.unloadClip(p.clip);p.clip.removeMovieClip();
  }
 };
 owner.load = function(url,done) {
  this.cancel();
  var ticket=this.serial;
  var depth=this.active==undefined?1:(this.active.getDepth()==1?2:1);
  var clip=this.host.createEmptyMovieClip("bank_"+ticket,depth);clip._visible=false;
  var state={clip:clip,loader:new MovieClipLoader(),listener:{},ticket:ticket};
  var manager=this;this.pending=state;
  state.listener.onLoadInit=function(mc) {
   _global.clearInterval(state.timer);
   if(manager.serial!=ticket) { mc.removeMovieClip();return; }
   var scene=mc.attachMovie("scene","scene",1);
   if(scene==undefined) {
    state.loader.removeListener(state.listener);mc.removeMovieClip();manager.pending=undefined;
    done(false,"missing_scene");return;
   }
   if(manager.active!=undefined)manager.active.removeMovieClip();
   manager.active=mc;manager.pending=undefined;mc._visible=true;
   state.loader.removeListener(state.listener);done(true,"ready");
  };
  state.listener.onLoadError=function(mc,code,status) {
   _global.clearInterval(state.timer);
   state.loader.removeListener(state.listener);mc.removeMovieClip();
   if(manager.serial==ticket) { manager.pending=undefined;done(false,code); }
  };
  state.timer=_global.setInterval(function() {
   state.listener.onLoadError(clip,"timeout",0);state.loader.unloadClip(clip);
  },8000);
  state.loader.addListener(state.listener);
  if(!state.loader.loadClip(url,clip))state.listener.onLoadError(clip,"load_rejected",0);
 };
 owner.dispose=function() {
  this.cancel();if(this.active!=undefined)this.active.removeMovieClip();this.active=undefined;
 };
 return owner;
};
