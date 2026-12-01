// Loaded before native_character_preview.as; compiled once, never by the installed editor.
var RWPT = _global.RufusWearablePreviewTransport = {};
RWPT.pollBusy = false;
RWPT.captureBusy = false;
RWPT.events = [];
RWPT.eventBusy = false;
RWPT.keyrev = "";
RWPT.frameSequence = 0;
RWPT.sequence = 0;
RWPT.playing = true;
RWPT.dirty = false;
RWPT.failed = false;
RWPT.stopped = false;
RWPT.lastCapture = 0;
RWPT.encode = function(value) { return escape(String(value)); };
RWPT.payload = function(value, skipRaster) {
    var fields = [];
    if (value != null && typeof(value) == "object") {
        for (var key in value) {
            if (skipRaster && key == "argbRle") continue;
            if (typeof(value[key]) != "object" && typeof(value[key]) != "function")
                fields.push(escape(key) + "=" + escape(String(value[key])));
        }
    }
    else fields.push("value=" + escape(String(value)));
    return fields.join("&");
};
var rwptUrl = String(_root._url);
var rwptQueryAt = rwptUrl.indexOf("?");
var rwptAddress = rwptQueryAt >= 0 ? rwptUrl.substr(0, rwptQueryAt) : rwptUrl;
RWPT.base = rwptAddress.substr(0, rwptAddress.lastIndexOf("/"));
RWPT.token = "";
if (rwptQueryAt >= 0) {
    var rwptParts = rwptUrl.substr(rwptQueryAt + 1).split("&");
    for (var rwptI = 0; rwptI < rwptParts.length; rwptI++) {
        var rwptField = rwptParts[rwptI].split("=");
        if (rwptField[0] == "token") RWPT.token = unescape(rwptField[1]);
    }
}
RWPT.localOrigin = RWPT.base.indexOf("http://127.0.0.1:") == 0 || RWPT.base.indexOf("http://localhost:") == 0;
RWPT.validToken = RWPT.token.length >= 16 && RWPT.token.length <= 128;
for (var rwptJ = 0; rwptJ < RWPT.token.length; rwptJ++) {
    var rwptC = RWPT.token.charCodeAt(rwptJ);
    if (!(rwptC >= 48 && rwptC <= 57 || rwptC >= 65 && rwptC <= 70 || rwptC >= 97 && rwptC <= 102)) RWPT.validToken = false;
}
if (!RWPT.localOrigin || !RWPT.validToken) RWPT.failed = true;
// Ordinary networking/persistence APIs are disabled. This does not sandbox arbitrary AVM1 opcodes.
XMLSocket.prototype.connect = function() { return false; };
SharedObject.getLocal = function() { return {data:{},flush:function(){return false;},clear:function(){}}; };
SharedObject.getRemote = function() { return null; };
MovieClip.prototype.getURL = function() { return false; };
Sound.prototype.loadSound = function() { return false; };
_global.getURL = function() { return false; };
RWPT.sendNext = function() {
    if (this.failed || this.stopped || this.eventBusy || this.events.length == 0) return;
    var item = this.events.shift();
    var tx = new LoadVars();
    tx.kind = item.kind;
    tx.payload = item.payload;
    tx.seq = item.sequence;
    tx.keyrev = item.keyrev;
    if (item.kind == "capture") {
        tx.width = item.width;
        tx.height = item.height;
        tx.argbRle = item.argbRle;
        tx.frameSequence = item.frameSequence;
        for (var k in item.anchors) tx[k] = item.anchors[k];
    }
    var rx = new LoadVars();
    var capture = item.kind == "capture";
    rx.onLoad = function(ok) {
        var t = _global.RufusWearablePreviewTransport;
        t.eventBusy = false;
        if (!ok || String(this.ack) != "1") { t.failed = true; return; }
        if (capture) t.captureBusy = false;
        t.sendNext();
    };
    this.eventBusy = true;
    this.eventRequest = tx;
    this.eventResponse = rx;
    tx.sendAndLoad(this.base + "/event?token=" + escape(this.token), rx, "POST");
};
_root.previewEvent = function(kind, value) {
    var t = _global.RufusWearablePreviewTransport;
    if (t.failed || t.stopped) return;
    if (kind != "capture" && t.events.length >= 64) return;
    t.sequence++;
    var event = {kind:kind,payload:t.payload(value,kind=="capture"),sequence:t.sequence,keyrev:t.keyrev};
    if (kind == "capture") {
        t.captureBusy = true;
        t.frameSequence++;
        event.width = value.width;
        event.height = value.height;
        event.argbRle = value.argbRle;
        event.frameSequence = t.frameSequence;
        event.anchors = {};
        for (var s = 1; s <= 3; s++) {
            var anchor = _global.RufusWearablePreview.getAnchor(s);
            if (anchor != null) for (var key in anchor) event.anchors["anchor"+s+"_"+key] = anchor[key];
        }
    }
    t.events.push(event);
    t.sendNext();
};
RWPT.execute = function(response) {
    var r = _global.RufusWearablePreview;
    var action = String(response.action);
    if (action == "body") return r.loadBody(String(response.body));
    if (action == "pose") return r.setPose(String(response.name), Number(response.direction));
    if (action == "accessory") return r.setAccessory(Number(response.slot), response.gfx == "" ? null : String(response.gfx), response.frame);
    if (action == "draft") return r.setDraft(Number(response.slot), String(response.url));
    if (action == "transform") return r.setTransform(Number(response.slot), Number(response.x), Number(response.y), Number(response.scaleX), Number(response.scaleY), Number(response.rotation));
    if (action == "view") return r.setView(Number(response.x), Number(response.y), Number(response.zoom));
    if (action == "colors") return r.setColors(Number(response.color1), Number(response.color2), Number(response.color3));
    if (action == "play") { this.playing = response.play == "1" || response.play == "true"; return r.setPlaying(this.playing); }
    if (action == "capture") {
        if (this.captureBusy) return false;
        this.captureBusy = true;
        var captured = r.capture(512,480);
        if (!captured) this.captureBusy = false;
        return captured;
    }
    return action == "" || action == "none";
};
RWPT.poll = function() {
    if (this.failed || this.stopped || this.pollBusy || _global.RufusWearablePreview == undefined) return;
    var response = new LoadVars();
    response.onLoad = function(ok) {
        var t = _global.RufusWearablePreviewTransport;
        t.pollBusy = false;
        if (t.failed || t.stopped) return;
        if (!ok) { t.failed = true; return; }
        if (this.keyrev == undefined || String(this.keyrev) == t.keyrev) return;
        t.keyrev = String(this.keyrev);
        var result = t.execute(this);
        if (result && this.action != "capture" && this.action != "play") t.dirty = true;
        _root.previewEvent("command", {action:this.action,ok:result,keyrev:t.keyrev});
    };
    this.pollBusy = true;
    this.pollRequest = response;
    response.load(this.base + "/poll?token=" + escape(this.token) + "&after=" + escape(this.keyrev));
};
RWPT.tick = function() {
    if (this.failed || this.stopped) return;
    this.poll();
    this.sendNext();
    if ((!this.playing && !this.dirty) || this.captureBusy || getTimer() - this.lastCapture < 120) return;
    var r = _global.RufusWearablePreview;
    if (r == undefined || !r.bodyReady) return;
    this.captureBusy = true;
    this.lastCapture = getTimer();
    if (!r.capture(512,480)) this.captureBusy = false;
    else this.dirty = false;
};
RWPT.timer = setInterval(function() { _global.RufusWearablePreviewTransport.tick(); }, 40);
RWPT.dispose = function() {
    this.stopped = true;
    clearInterval(this.timer);
    this.events = [];
    if (_global.RufusWearablePreview != undefined) _global.RufusWearablePreview.dispose();
};
