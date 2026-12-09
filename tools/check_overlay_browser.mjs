import http from 'node:http';
import fs from 'node:fs/promises';
import path from 'node:path';
import {execFile} from 'node:child_process';
import {promisify} from 'node:util';
import assert from 'node:assert/strict';
const exec=promisify(execFile),out=path.resolve(process.env.RUNNER_TEMP||'../outputs','browser-overlay');
await fs.mkdir(out,{recursive:true});
const html=await fs.readFile(new URL('../src/OSTROVOK/Services/BrowserOverlay.html',import.meta.url));
const js=await fs.readFile(new URL('../src/OSTROVOK/Services/BrowserOverlay.js',import.meta.url));
const artwork=await fs.readFile(new URL('../src/OSTROVOK/Assets/Welcome/gta-vi.png',import.meta.url));
const font=await fs.readFile(new URL('../src/OSTROVOK/Assets/Fonts/AminahsSchoolbookSansSerif-Bold.ttf',import.meta.url));
let playing=false,position=2.2,revision=1,title='Проверка локального плеера',commandCount=0;
const server=http.createServer(async(req,res)=>{
 res.setHeader('Cache-Control','no-store');
 if(req.url==='/'){res.setHeader('Content-Type','text/html; charset=utf-8');res.end(html);}
 else if(req.url==='/overlay.js'){res.setHeader('Content-Type','text/javascript; charset=utf-8');res.end(js);}
 else if(req.url==='/font.ttf'){res.setHeader('Content-Type','font/ttf');res.end(font);}
 else if(req.url.startsWith('/artwork')){res.setHeader('Content-Type','image/png');res.end(artwork);}
 else if(req.url==='/api/state'){res.setHeader('Content-Type','application/json');res.end(JSON.stringify({available:true,owner:'fixture',title,artist:'OSTROVOK',position,duration:90,playing,canPlay:true,canNext:true,canPrevious:true,canSeek:true,readAlong:true,reducedMotion:true,adjustment:0,verified:true,lyricsRevision:revision,artworkRevision:1,hasArtwork:true,key:'fixture-key',accent:'#e5adc9',top:'#31202a',middle:'#21191e',bottom:'#181216',compactTop:'#31202a',compactMiddle:'#21191e',compactBottom:'#181216',font:'Aminahs Schoolbook Sans Serif Bd',radius:28,playerHeight:740,volume:.4,canVolume:true,canLike:true,canDislike:true,liked:true}));}
 else if(req.url==='/api/lyrics'){res.setHeader('Content-Type','application/json');res.end(JSON.stringify({owner:'fixture',revision,plain:'',lines:[{seconds:2,endSeconds:4,text:'Слова идут по времени',words:[{seconds:2,endSeconds:2.6,start:0,length:5},{seconds:2.6,endSeconds:3,start:6,length:4},{seconds:3,endSeconds:3.3,start:11,length:2},{seconds:3.3,endSeconds:4,start:14,length:7}]},{seconds:5,endSeconds:8,text:'Следующая строка',words:[]}]}));}
 else if(req.url==='/api/control'){let body='';for await(const chunk of req)body+=chunk;const command=JSON.parse(body);assert.equal(req.headers['x-ostrovok-key'],'fixture-key');assert.equal(command.owner,'fixture');commandCount++;if(command.command==='toggle')playing=!playing;if(command.command==='seek')position=command.value;res.writeHead(204);res.end();}
 else{res.writeHead(404);res.end();}
});
await new Promise(r=>server.listen(0,'127.0.0.1',r));
async function browser(...args){
 const binary=process.platform==='win32'?'agent-browser.cmd':'agent-browser';
 // npm's Windows shim is a cmd script; arguments here are fixed test commands.
 const values=['--session','ostrovok-ci',...args];
 const quoted=process.platform==='win32'?values.map(value=>'"'+value.replaceAll('"','\\"')+'"'):values;
 const result=await exec(binary,quoted,{timeout:45000,shell:process.platform==='win32'});
 return result.stdout.trim();
}
function parseBox(text){
 const box=Object.fromEntries([...text.matchAll(/(x|y|width|height):\s*(-?\d+(?:\.\d+)?)/g)].map(match=>[match[1],Number(match[2])]));
 assert.ok(Number.isFinite(box.x)&&Number.isFinite(box.width),'Missing browser geometry');return box;
}
try{
 await browser('open',`http://127.0.0.1:${server.address().port}/`);
 await new Promise(r=>setTimeout(r,1400));
 assert.match(await browser('get','attr','body','class'),/compact/);
 await browser('screenshot',path.join(out,'compact-initial.png'));
 await browser('click','#compactCard');
 assert.equal(await browser('get','count','#artFallback:not([hidden])'),'0');
 assert.match(await browser('get','text','#title'),/Проверка локального плеера/);
 assert.match(await browser('get','text','#lyrics mark'),/Слова/);
 await browser('click','#play');await new Promise(r=>setTimeout(r,400));assert.equal(playing,true);
 await browser('click','#play');await new Promise(r=>setTimeout(r,1000));assert.equal(playing,false);
 await browser('screenshot',path.join(out,'full.png'));
 const box=parseBox(await browser('get','box','main'));
 assert.ok(box.width<=441&&box.x>=0);
 await browser('click','#mode');assert.match(await browser('get','attr','body','class'),/compact/);
 await browser('screenshot',path.join(out,'compact.png'));
 title='<img src=x onerror=alert(1)> & text';revision++;await new Promise(r=>setTimeout(r,1200));
 assert.equal(await browser('get','count','#title img'),'0');assert.match(await browser('get','text','#title'),/onerror=alert/);
 position=4.5;await new Promise(r=>setTimeout(r,1200));assert.equal(await browser('get','count','mark'),'0');
 title='Проверка локального плеера';position=2.2;revision++;await new Promise(r=>setTimeout(r,800));
 await browser('click','#compactCard');assert.doesNotMatch(await browser('get','attr','body','class'),/compact/);
 await browser('set','viewport','320','600');assert.doesNotMatch(await browser('get','attr','body','class'),/compact/);
 await browser('screenshot',path.join(out,'narrow.png'));
 const narrow=parseBox(await browser('get','box','main'));assert.ok(narrow.x>=0&&narrow.width<=320);
 assert.ok(commandCount>=2);
 console.log('Browser passed: live rendering, word highlight, pause/resume, compact layout, lyric gaps and literal untrusted text.');
}finally{await browser('close').catch(()=>{});server.closeAllConnections();server.close();}
