// Private preview runtime only. Requires the unchanged loader.swf DoInitAction 804 first.
// The character and its moving attachment anchors come from real body SWFs, not PNGs.
// No game API, account, socket, catalogue mutation or SharedObject is used here.
var RWP = _global.RufusWearablePreview = {};
RWP.notify = function(kind, value) {
    if (typeof(_root.previewEvent) == "function") _root.previewEvent(kind, value);
};
RWP.acceptPath = function(url) {
    return typeof(url) == "string" && url.length > 0 && url.length < 1024 &&
        url.indexOf(":") < 0 && url.indexOf("..") < 0 && url.indexOf("\\") < 0 && url.indexOf("//") < 0;
};
RWP.isAlias = function(name) {
    if (typeof(name) != "string" || name.length < 1 || name.length > 96) return false;
    for (var i = 0; i < name.length; i++) {
        var c = name.charCodeAt(i);
        if (!(c >= 48 && c <= 57 || c >= 65 && c <= 90 || c >= 97 && c <= 122 || c == 95)) return false;
    }
    return true;
};
RWP.isGfx = function(value) {
    if (typeof(value) != "string") return false;
    var parts = value.split("_");
    if (parts.length != 2) return false;
    for (var p = 0; p < 2; p++) {
        if (parts[p].length < 1) return false;
        for (var i = 0; i < parts[p].length; i++) {
            var c = parts[p].charCodeAt(i);
            if (c < 48 || c > 57) return false;
        }
    }
    return true;
};
RWP.isClip = function(value) { return typeof(value) == "movieclip"; };
RWP.root = _root.createEmptyMovieClip("rufusWearableScene", 12001);
RWP.actor = RWP.root.createEmptyMovieClip("actor", 1);
RWP.body = RWP.actor.createEmptyMovieClip("body", 1);
RWP.bodyReady = false;
RWP.playing = true;
RWP.generation = 0;
RWP.bodyGeneration = 0;
RWP.attachments = {};
RWP.drafts = {};
RWP.transforms = {};
RWP.poseAt = 0;
RWP.currentName = "static";
RWP.currentDirection = 2;
RWP.data = {sequencer:{onActionEnd:function(){}}, id:"private-preview", mc:RWP.actor, animation:"static", direction:2,
    color1:-1, color2:-1, color3:-1, accessories:[], bAnimLoop:false};
if (ank.battlefield.Constants == undefined) ank.battlefield.Constants = {};
ank.battlefield.Constants.USE_STREAMING_FILES = false;
ank.battlefield.Constants.STREAMING_METHOD = "compact";
_global.GAC = new ank.battlefield[String.fromCharCode(13,22)]();
RWP.gac = _global.GAC;
RWP.gac.addSprite(RWP.actor, RWP.data);
RWP.gac.setAccessoriesRoot("clips/sprites/accessories/");
RWP.actor.setAnim = function(name) { _global.RufusWearablePreview.setPose(name, _global.RufusWearablePreview.currentDirection); };
RWP.actor.saveLastAnimation = function(name) { this.rufusLastAnimation = name; };
RWP.actor.onAnimationEnd = function() { _global.RufusWearablePreview.notify("animationEnd", _global.RufusWearablePreview.currentName); };
RWP.side = function(direction) {
    switch (direction) {
        case 0: case 4: return "S";
        case 1: case 3: return "R";
        case 2: return "F";
        case 5: case 7: return "L";
        case 6: return "B";
    }
};
RWP.applyDraftTransform = function(clip, slot) {
    if (!this.isClip(clip)) return;
    var t = this.transforms[String(slot)];
    if (t == undefined) return;
    // Snapshot the native clip transform once, never accumulate the adjustment on redraw.
    if (clip.rufusNativeMatrix == undefined) clip.rufusNativeMatrix = (new flash.geom.Transform(clip)).matrix.clone();
    var m = clip.rufusNativeMatrix.clone();
    var adjust = new flash.geom.Matrix();
    adjust.scale(t.scaleX / 100, t.scaleY / 100);
    adjust.rotate(t.rotation * Math.PI / 180);
    adjust.translate(t.x, t.y);
    m.concat(adjust);
    var nativeTransform = new flash.geom.Transform(clip);
    nativeTransform.matrix = m;
};
RWP.previousApplyAccessory = RWP.gac.applyAccessory;
RWP.gac.applyAccessory = function(slotClip, slot, side, hide, mirror) {
    var state = _global.RufusWearablePreview;
    var owner = this.getSpriteData(slotClip);
    if (owner !== state.data) return state.previousApplyAccessory.apply(this, arguments);
    state.attachments[String(slot)] = slotClip;
    var draft = state.drafts[String(slot)];
    if (draft == undefined) {
        var value = state.previousApplyAccessory.apply(this, arguments);
        state.applyDraftTransform(slotClip.clip, slot);
        state.notify("attachment", {slot:slot, side:side, clip:slotClip.clip._target});
        return value;
    }
    // Preserve the native slot/mirroring contract while supplying an uninstalled draft SWF.
    if (state.isClip(slotClip.clip)) slotClip.clip.removeMovieClip();
    if (mirror === true && (owner.direction == 3 || owner.direction == 4 || owner.direction == 7)) slotClip._x = -slotClip._x;
    if (hide != undefined) hide.gotoAndStop(2);
    var target = slotClip.createEmptyMovieClip("clip", 10);
    target.rufusDraftReady = false;
    var token = state.generation;
    var loader = new MovieClipLoader();
    var listener = {};
    listener.onLoadInit = function(mc) {
        var s = _global.RufusWearablePreview;
        if (s.generation != token || mc._target == undefined || slotClip.clip !== mc) return;
        mc.gotoAndStop(side);
        mc.rufusDraftReady = true;
        s.applyDraftTransform(mc, slot);
        if (!s.playing) s.stopTree(mc);
        s.notify("draftReady", {slot:slot, side:side, target:mc._target});
    };
    listener.onLoadError = function(mc, error) {
        var s = _global.RufusWearablePreview;
        if (s.generation == token) s.notify("draftError", {slot:slot, error:error});
    };
    target.rufusDraftLoader = loader;
    target.rufusDraftListener = listener;
    loader.addListener(listener);
    loader.loadClip(draft.url, target);
};
RWP.setPose = function(name, direction) {
    if (!this.isAlias(name) ||
        direction < 0 || direction > 7 || Math.floor(direction) != direction) return false;
    this.poseAt = getTimer();
    this.attachments = {};
    this.currentName = name;
    this.currentDirection = direction;
    this.data.direction = direction;
    this.data.animation = name;
    this.generation++;
    if (!this.bodyReady) return true;
    if (this.isClip(this.body.pose)) this.body.pose.removeMovieClip();
    this.actor._xscale = direction == 3 || direction == 4 || direction == 7 ? -100 : 100;
    this.actor._yscale = 100;
    var alias = name + this.side(direction);
    var pose = this.body.attachMovie(alias, "pose", 1);
    if (!this.isClip(pose)) { this.notify("missingPose", alias); return false; }
    if (!this.playing) this.stopTree(pose);
    this.notify("pose", {name:name, direction:direction, alias:alias, generation:this.generation});
    return true;
};
RWP.loadBody = function(url) {
    if (!this.acceptPath(url)) return false;
    this.generation++;
    this.bodyGeneration++;
    this.bodyReady = false;
    this.data.gfxFile = url;
    var fileParts = url.split("/");
    this.data.gfxFileName = fileParts[fileParts.length - 1].split(".")[0];
    this.body.unloadMovie();
    var body = this.body;
    var token = this.bodyGeneration;
    var loader = new MovieClipLoader();
    var listener = {};
    listener.onLoadInit = function(mc) {
        var s = _global.RufusWearablePreview;
        if (s.bodyGeneration != token || mc !== s.body) return;
        s.bodyReady = true;
        s.notify("bodyReady", {url:url, bytes:mc.getBytesLoaded()});
        s.setPose(s.currentName, s.currentDirection);
    };
    listener.onLoadError = function(mc, error) {
        var s = _global.RufusWearablePreview;
        if (s.bodyGeneration == token) s.notify("bodyError", {url:url, error:error});
    };
    this.bodyLoader = loader;
    this.bodyListener = listener;
    loader.addListener(listener);
    loader.loadClip(url, body);
    return true;
};
RWP.setAccessory = function(slot, gfx, frame) {
    if (slot != 1 && slot != 2 && slot != 3) return false;
    if (gfx != null && (!this.isGfx(gfx))) return false;
    delete this.drafts[String(slot)];
    if (gfx == null) delete this.data.accessories[slot];
    else this.data.accessories[slot] = {gfx:gfx, frame:frame};
    return this.setPose(this.currentName, this.currentDirection);
};
RWP.setDraft = function(slot, url) {
    if (slot != 1 && slot != 2 && slot != 3 || !this.acceptPath(url)) return false;
    this.drafts[String(slot)] = {url:url};
    return this.setPose(this.currentName, this.currentDirection);
};
RWP.setTransform = function(slot, x, y, scaleX, scaleY, rotation) {
    if (slot != 1 && slot != 2 && slot != 3) return false;
    var values = [x,y,scaleX,scaleY,rotation];
    for (var i = 0; i < values.length; i++) if (typeof(values[i]) != "number" || !isFinite(values[i])) return false;
    if (scaleX <= 0 || scaleY <= 0 || scaleX > 1600 || scaleY > 1600) return false;
    this.transforms[String(slot)] = {x:x,y:y,scaleX:scaleX,scaleY:scaleY,rotation:rotation};
    this.applyDraftTransform(this.attachments[String(slot)].clip, slot);
    return true;
};
RWP.setColors = function(color1, color2, color3) {
    this.data.color1 = color1;
    this.data.color2 = color2;
    this.data.color3 = color3;
    return this.setPose(this.currentName, this.currentDirection);
};
RWP.setView = function(x, y, zoom) {
    if (!isFinite(x) || !isFinite(y) || !isFinite(zoom) || zoom <= 0 || zoom > 1600) return false;
    // Zoom the outer container; changing Sprite scale would corrupt native mirroring.
    this.root._x = x;
    this.root._y = y;
    this.root._xscale = zoom;
    this.root._yscale = zoom;
    return true;
};
RWP.stopTree = function(mc) {
    mc.stop();
    for (var key in mc) {
        var child = mc[key];
        if (child instanceof MovieClip && child._parent === mc) this.stopTree(child);
    }
};
RWP.setPlaying = function(playing) {
    this.playing = playing === true;
    if (this.playing) return this.setPose(this.currentName, this.currentDirection);
    if (this.isClip(this.body.pose)) this.stopTree(this.body.pose);
    return true;
};
RWP.captureHex = function(value) {
    var alpha = ((value >>> 24) & 255).toString(16);
    if (alpha.length < 2) alpha = "0" + alpha;
    var rgb = (value & 16777215).toString(16);
    while (rgb.length < 6) rgb = "0" + rgb;
    return alpha + rgb;
};
RWP.captureRun = function(state, value, length) {
    if (length <= 0) return;
    if (state.count > 0 && value == state.last) state.count += length;
    else {
        if (state.count > 0) state.runs.push(state.count.toString(36) + ":" + this.captureHex(state.last));
        state.last = value;
        state.count = length;
    }
};
RWP.capture = function(width, height) {
    if (!this.bodyReady || width < 1 || height < 1 || width > 1024 || height > 1024 ||
        Math.floor(width) != width || Math.floor(height) != height) return false;
    if (getTimer() - this.poseAt < 100) return false;
    var captureStarted = getTimer();
    var bitmap = new flash.display.BitmapData(width, height, true, 0);
    bitmap.draw(this.root, (new flash.geom.Transform(this.root)).matrix);
    // Mask all 32 bits, including RGB under alpha zero. Outside this native rectangle
    // is provably exactly zero, so encode it in blocks without reading every pixel in AS2.
    var rectangle = bitmap.getColorBoundsRect(-1, 0, false);
    var state = {runs:[],last:0,count:0};
    if (rectangle.width == 0 || rectangle.height == 0) this.captureRun(state,0,width*height);
    else {
        var left = Math.max(0,Math.floor(rectangle.x));
        var top = Math.max(0,Math.floor(rectangle.y));
        var right = Math.min(width,Math.ceil(rectangle.x+rectangle.width));
        var bottom = Math.min(height,Math.ceil(rectangle.y+rectangle.height));
        this.captureRun(state,0,top*width);
        for (var y = top; y < bottom; y++) {
            this.captureRun(state,0,left);
            for (var x = left; x < right; x++) this.captureRun(state,bitmap.getPixel32(x,y),1);
            this.captureRun(state,0,width-right);
        }
        this.captureRun(state,0,(height-bottom)*width);
    }
    if (state.count > 0) state.runs.push(state.count.toString(36) + ":" + this.captureHex(state.last));
    bitmap.dispose();
    var bounds = this.body.pose.getBounds(this.body.pose);
    var matrix = (new flash.geom.Transform(this.root)).matrix;
    this.notify("capture", {width:width,height:height,argbRle:state.runs.join(","),generation:this.generation,
        body:this.data.gfxFile,animation:this.currentName,direction:this.currentDirection,captureMs:getTimer()-captureStarted,nativeMs:getTimer(),
        poseAge:getTimer()-this.poseAt,poseWidth:this.body.pose._width,poseHeight:this.body.pose._height,
        boundsXMin:bounds.xMin,boundsYMin:bounds.yMin,boundsXMax:bounds.xMax,boundsYMax:bounds.yMax,
        rootA:matrix.a,rootD:matrix.d,rootTx:matrix.tx,rootTy:matrix.ty});
    return true;
};
RWP.getAnchor = function(slot) {
    var clip = this.attachments[String(slot)];
    if (!this.isClip(clip) || clip._target === undefined) return null;
    var m = (new flash.geom.Transform(clip)).concatenatedMatrix.clone();
    var inverse = (new flash.geom.Transform(this.root)).concatenatedMatrix.clone();
    inverse.invert();
    m.concat(inverse);
    var draft = this.drafts[String(slot)];
    var loaded = this.isClip(clip.clip) && (draft === undefined || clip.clip.rufusDraftReady === true);
    // This matrix is measured from the real animated slot, never estimated from bitmap bounds.
    return {a:m.a,b:m.b,c:m.c,d:m.d,tx:m.tx,ty:m.ty,sourcePath:clip._target,loaded:loaded,draftUrl:draft.url,artPath:clip.clip._target,artWidth:clip.clip._width,artHeight:clip.clip._height,generation:this.generation};
};
RWP.dispose = function() {
    this.generation++;
    this.bodyGeneration++;
    this.bodyReady = false;
    this.root.removeMovieClip();
    this.gac.applyAccessory = this.previousApplyAccessory;
    this.gac.garbageCollector();
};
RWP.notify("runtimeReady", {gac:typeof(RWP.gac.applyAccessory), version:1});
