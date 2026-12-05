import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';

const source=fs.readFileSync(new URL('../src/OSTROVOK/Services/YandexClips.js',import.meta.url),'utf8');
function fixture(options={}) {
  let metadata={id:'100',audioSource:options.external?{fingerprint:'external-recording'}:null};
  const calls={clip:0,config:0};
  let now=0;
  const window={__islandYandex:{refresh:()=>true,metadata:()=>metadata,models:{
    state:{entityMeta:{clipIds:options.ids??[200]}},
    plain:{$treenode:{root:{environment:{clipsResource:{async getClip({clipIds}){
      calls.clip++;assert.deepEqual(Array.from(clipIds),[200]);
      return [{clipId:200,trackIds:[options.owner??100],playerId:'300',duration:128,title:'Fixture clip'}];
    }}}}}}
  }}};
  const context={window,URL,AbortSignal,Date:{now:()=>now},fetch:async(url,request)=>{
    calls.config++;assert.equal(request.credentials,'include');
    const config=new URL(url);assert.equal(config.hostname,'frontend.vh.yandex.ru');
    assert.equal(config.searchParams.get('service'),'ya-music');assert.equal(config.searchParams.get('from'),'ya-music');assert.equal(config.searchParams.get('hidden'),'*');
    return {ok:true,json:async()=>({error:options.error??'',content:{blacked:!!options.blacked,duration:options.duration??128,streams:[{url:options.stream??'https://strm.yandex.ru/fixture/master.m3u8'}]}})};
  }};
  assert.equal(vm.runInNewContext(source,context),true);
  return {api:window.__islandClips,calls,change:id=>metadata={...metadata,id},expire:()=>now+=300001};
}
const f=fixture();
const [first,second]=await Promise.all([f.api.read('100'),f.api.read('100')]);
assert.equal(first.clipId,'200');assert.equal(first.trackId,'100');assert.equal(first,second);
await f.api.read('100');assert.deepEqual(f.calls,{clip:1,config:1});
f.expire();await f.api.read('100');assert.deepEqual(f.calls,{clip:2,config:2});
f.change('101');assert.equal(await f.api.read('100'),null);
for(const options of [{ids:[]},{owner:999},{error:'no_licenses'},{blacked:true},{duration:-1},{duration:Infinity},
  ...['http://strm.yandex.ru/x.m3u8','https://strm.yandex.ru.evil.test/x.m3u8','https://user@strm.yandex.ru/x.m3u8','https://strm.yandex.ru:444/x.m3u8','https://strm.yandex.ru/preview.mp4'].map(stream=>({stream}))]) {
  assert.equal(await fixture(options).api.read('100'),null,JSON.stringify(options));
}
assert.equal((await fixture({external:true}).api.read('100')).clipId,'200','A clip keeps its own audio even when the song uses an external recording');
assert.equal((await fixture({stream:'https://strm-m9-68.strm.yandex.net/x.m3u8'}).api.read('100')).clipId,'200');
console.log('Yandex clips: ownership, concurrent cache, expiry, authorization errors, external recordings and stream host checks passed.');

// Exercise the real embedded player commands without a browser or a media account.
const html=fs.readFileSync(new URL('../src/OSTROVOK/Services/ClipPlayer.html',import.meta.url),'utf8');
const script=html.split('<script>')[2].split('</script>')[0];
const events=new Map(),messages=[];
const video={currentTime:0,duration:128,volume:.5,paused:true,ended:false,
  addEventListener:(name,fn)=>events.set(name,fn),canPlayType:()=>false,
  play(){this.paused=false;return Promise.resolve();},pause(){this.paused=true;}};
class Hls {static Events={ERROR:'error'};static isSupported(){return true;}on(){}loadSource(url){this.url=url;}attachMedia(media){this.media=media;}}
const playerWindow={};let tick;
const documentEvents=new Map();
vm.runInNewContext(script,{window:playerWindow,document:{getElementById:()=>video,addEventListener:(name,fn)=>documentEvents.set(name,fn)},Hls,chrome:{webview:{postMessage:value=>messages.push(value)}},setInterval:fn=>{tick=fn;}});
playerWindow.openClip('https://strm.yandex.ru/fixture/master.m3u8',.35);
events.get('loadeddata')();assert.equal(messages.at(-1).kind,'ready');
playerWindow.clipCommand('play');assert.equal(video.paused,false);
playerWindow.clipCommand('seek',64);assert.equal(video.currentTime,64);
playerWindow.clipCommand('volume',.2);assert.equal(video.volume,.2);
playerWindow.clipCommand('toggle');assert.equal(video.paused,true);
tick();assert.equal(messages.at(-1).position,64);assert.equal(messages.at(-1).playing,false);
video.ended=true;events.get('ended')();assert.equal(messages.at(-1).playing,false);
assert.equal(messages.some(x=>x.kind==='close'),false,'Ending the clip must not close the player');
console.log('Clip player: independent pause, seek, volume and end-of-video state checks passed.');
documentEvents.get('keydown')({key:'F11',preventDefault(){}});assert.equal(messages.at(-1).kind,'fullscreen');
documentEvents.get('keydown')({key:'Escape',preventDefault(){}});assert.equal(messages.at(-1).kind,'exitFullscreen');
console.log('Clip fullscreen: browser keyboard focus forwards F11 and Escape to the host.');
