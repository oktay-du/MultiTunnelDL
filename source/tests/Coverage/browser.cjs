"use strict";
const vm = require("node:vm"), fs = require("node:fs"), path = require("node:path");
const assert = require("node:assert/strict");
const {createInstrumenter} = require("istanbul-lib-instrument");
const {createCoverageMap} = require("istanbul-lib-coverage");
const ROOT = path.resolve(__dirname, "../..");
const map = createCoverageMap({});
const scripts = new Map(), contexts = new Set();
const read = name => fs.readFileSync(path.join(ROOT, name), "utf8");
for (const dir of ["browser", "src/Core"]) {
    for (const file of fs.readdirSync(path.join(ROOT,dir)).filter(f=>f.endsWith(".js"))) {
        const name = dir+"/"+file, instrumenter = createInstrumenter({compact:false});
        scripts.set(read(name),instrumenter.instrumentSync(read(name),name));
        map.addFileCoverage(instrumenter.lastFileCoverage());
    }
}
const run = vm.runInNewContext;
vm.runInNewContext = function(source, context, options) {
    contexts.add(context);
    return run(scripts.get(source) ?? source,context,options);
};
function execute(file, ctx) { return vm.runInNewContext(read(file),ctx,{filename:file}); }
process.on("beforeExit",()=>{
    for (const c of contexts) if (c.__coverage__) map.merge(c.__coverage__);
    fs.writeFileSync(output,JSON.stringify(map.toJSON()));
});
async function test(){
    const ctx = {URL};
    execute("browser/links.js", ctx);
    for(const [url, type, kind] of [
        ["bad","",""],["file:///x.zip","",""],["https://a@a.invalid/x.pdf","",""],
        ["magnet:?xt=urn:btih:"+"b".repeat(40),"","Magnet"],
        ["https://youtu.be/a","","YouTube"],["https://youtube.com/watch?v=a","","YouTube"],
        ["https://youtube.com/shorts/a","","YouTube"],["https://1fichier.com/?a","","Hoster"],
        ["https://rapidgator.net/file/1","","Hoster"],["https://fixture.invalid/","",""]
    ]) assert.equal(ctx.downloadKind(url,type),kind);
    for(const [suffix,mime,expected] of [["torrent","application/x-bittorrent","Torrent"],
        ["nzb.gz","application/x-nzb","NZB"],["mpd","application/dash+xml","DASH"],
        ["m3u8","application/x-mpegurl","HLS"],["flac","audio/flac","Media"],["zip","","File"]]) {
        assert.equal(ctx.downloadKind("https://fixture.invalid/f."+suffix),expected);
        if(mime)assert.equal(ctx.downloadKind("https://fixture.invalid/f",mime),expected);
    }
    let attached, observer, mode="good", sends=0;
    const a={href:"https://fixture.invalid/a.nzb",after(button){attached=button;}};
    Object.assign(ctx,{
        MutationObserver:class{constructor(fn){observer=fn;}observe(){}},
        setTimeout:cb=>cb(),clearTimeout(){},
        chrome:{runtime:{async sendMessage(req){sends++;assert.equal(req.url,a.href);
            if(mode==="error")throw Error("offline"); return {ok:mode==="good"};}}},
        document:{querySelectorAll:()=>[a],createElement:()=>({isConnected:true,style:{},setAttribute(){},
            remove(){this.isConnected=false;},addEventListener(k,f){this[k]=f;}})}
    });
    execute("browser/page.js",ctx);
    execute("browser/page.js",ctx);
    await attached.click({isTrusted:false});
    assert.equal(sends,0);
    const old = attached;
    observer();
    assert.equal(old,attached);
    for(mode of ["good","reject","error"]){
        await attached.click({isTrusted:true,preventDefault(){},stopPropagation(){}});
        assert.equal(attached.disabled,false);
        assert.equal(attached.textContent,mode==="good"?"✓":"!");
    }
    a.href="https://fixture.invalid/page";observer();observer();
    assert.equal(old.isConnected,false);
    const nodes = {};
    const popup={URL,document:{getElementById:key=>nodes[key]??={addEventListener(k,f){this[k]=f;}},
        images:[{src:"large",naturalWidth:300,naturalHeight:240},{src:"tiny",naturalWidth:1,naturalHeight:1}],
        querySelectorAll:()=>[]},location:{href:"https://fixture.invalid"},
        chrome:{tabs:{query:async()=>[]},storage:{local:{get:async()=>({}),set(){throw Error("unexpected write");}}},
            permissions:{request:async()=>false}}};
    execute("browser/popup.js",popup);
    assert.equal(popup.pageUrls(true)[0].url,"large");
    assert.equal(popup.pageUrls(false).length,1);
    await new Promise(setImmediate);
    await nodes["download-capture"].click();
    assert.equal(nodes["download-capture"].disabled,false);
    let reads=0;
    const env={
        __gopeedRead:(url,method,headers)=>{reads++;assert.equal(JSON.parse(headers).cookie,undefined);
            return JSON.stringify({Status:200,Url:url,Body:'{"id":7}',Binary:"YQ==",Headers:{"X-Test":"ok"}});},
        __gopeedBase64:v=>JSON.stringify([...Buffer.from(v,"base64")]),
        __gopeedText:(s,fatal)=>new TextDecoder("utf-8",{fatal}).decode(Uint8Array.from(JSON.parse(s))),
        __gopeedUtf8:s=>JSON.stringify([...Buffer.from(s)]),__gopeedBlob:s=>JSON.parse(s).length,
        __gopeedDelay:()=>Promise.resolve(),
        __gopeedFormValue:(s,enc)=>enc?encodeURIComponent(s):decodeURIComponent(s),
        __gopeedUrl:(s,b)=>{try{const u=new URL(s,b||undefined);
            return JSON.stringify(Object.fromEntries(["origin","href","hash","search","pathname","protocol","username","password","hostname","host","port"].map(k=>[k,u[k]])));}
            catch{return "null";}}
    };
    for(const file of ["GopeedUrl","GopeedBlob","GopeedNetwork"]) execute("src/Core/"+file+".js",env);
    const u=new env.URL("/d?a=1&a=2#z","https://fixture.invalid/");
    assert.deepEqual([...u.searchParams.getAll("a")],["1","2"]);
    u.searchParams.set("a",3);u.searchParams.append("b","ä");
    assert.equal(u.href,"https://fixture.invalid/d?a=3&b=%C3%A4#z");
    u.searchParams.delete("b");u.searchParams.sort();
    assert.equal(u.search,"?a=3");
    assert.throws(()=>new env.URL("invalid"),/Invalid URL/);
    for(const opts of [{body:"x"},{credentials:"include"}])await assert.rejects(env.fetch("x",opts));
    assert.equal(reads,0);
    const resp=await env.fetch("https://fixture.invalid/");
    assert.equal((await resp.json()).id,7);
    await assert.rejects(resp.text());
    assert.equal(resp.bodyUsed,true);
    const head=await env.fetch("x",{method:"HEAD"});
    assert.equal(head.body,null);
    const xhr=new env.XMLHttpRequest();
    assert.throws(()=>xhr.send());
    xhr.open("GET","x");xhr.send();xhr.abort();await Promise.resolve();
    assert.equal(xhr.readyState,0);assert.equal(reads,2);
    xhr.open("GET","x",false);xhr.responseType="json";xhr.send();
    assert.equal(xhr.response.id,7);
    assert.equal(xhr.getResponseHeader("X-TEST"),"ok");
    const blob=new env.Blob(["abc"]);
    assert.equal(await blob.text(),"abc");
    assert.equal(await vm.runInNewContext("pluginBlobRuntime",env).createObjectURL(blob.stream()),3);
    assert.throws(()=>new env.TextDecoder("unknown"));
    assert.throws(()=>env.setTimeout(()=>{},1001));
    let fired=false;
    env.clearTimeout(env.setTimeout(()=>{fired=true;}));await Promise.resolve();
    assert.equal(fired,false);
    console.log("PASS browser classification, user intent, permissions, URL, response reuse, abort and timers");
}
const extended = process.argv[3] === "extended"; const output = process.argv[2]; process.argv[2]=path.join(ROOT,"browser"); require("../BrowserOverviewOffline.cjs");
if(process.argv[3]==="extended")test().catch(e=>{console.error(e);process.exitCode=1;});
