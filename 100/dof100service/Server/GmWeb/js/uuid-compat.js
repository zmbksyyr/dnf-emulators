// Browsers expose crypto.randomUUID only in secure contexts (HTTPS or localhost).
// The console is also opened over plain HTTP by public IP, where every write needs a request id.
(function(){
    var c=window.crypto;
    if(!c||typeof c.randomUUID==="function"||typeof c.getRandomValues!=="function")return;
    c.randomUUID=function(){
        var b=c.getRandomValues(new Uint8Array(16));
        b[6]=(b[6]&0x0f)|0x40;
        b[8]=(b[8]&0x3f)|0x80;
        var h=Array.prototype.map.call(b,function(x){return(x+0x100).toString(16).slice(1)}).join("");
        return h.slice(0,8)+"-"+h.slice(8,12)+"-"+h.slice(12,16)+"-"+h.slice(16,20)+"-"+h.slice(20);
    };
})();
