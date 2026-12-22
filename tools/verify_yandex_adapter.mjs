import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';
import './verify_yandex_clips.mjs';

const source = fs.readFileSync(new URL('../src/OSTROVOK/Services/YandexAdapter.js', import.meta.url), 'utf8');
let requests = 0;
const plain = { toJSON: () => ({}), $treenode: { root: { environment: {} }, type: { create: () => ({
  async getLyrics(id) { this.currentTrackId = id; this.loadingState = 'RESOLVE'; this.lyrics = 'fixture text'; }
}) } } };
const readyModel = () => ({
  lines: [], currentTrackId: null, loadingState: 'IDLE', toJSON: () => ({}), getData() {},
  $treenode: { root: { environment: {} }, type: { create: () => ({
    async getData(id) { requests++; this.currentTrackId = id; this.loadingState = 'RESOLVE'; this.lines = [{ fromSec: 1, toSec: 3, text: 'fixture timed line' }]; }
  }) } }
});
const meta = { id: '100', title: 'fixture', artists: [{ name: 'fixture artist' }], hasLyrics: true, hasSyncLyrics: false };
const context = { sonataState: { entityMeta: meta }, trackLyrics: plain, fullscreenPlayer: { syncLyrics: {} } };
const element = { __reactFiberTest: { dependencies: { firstContext: { memoizedValue: context } } } };
const window = {};
assert.equal(vm.runInNewContext(source, { window, document: { querySelectorAll: () => [element] } }), true);
const first = await window.__islandYandex.read();
assert.equal(first.lines.length, 0);
assert.equal(first.plain, 'fixture text');
context.fullscreenPlayer.syncLyrics = readyModel();
const upgraded = await window.__islandYandex.read();
assert.equal(upgraded.lines.length, 1);
assert.equal(upgraded.lines[0].seconds, 1);
assert.equal(requests, 1);
await window.__islandYandex.read();
assert.equal(requests, 1);
meta.id = '200';
context.fullscreenPlayer.syncLyrics.currentTrackId = '200';
context.fullscreenPlayer.syncLyrics.loadingState = 'RESOLVE';
context.fullscreenPlayer.syncLyrics.lines = [{ fromSec: 2, toSec: 4, text: 'visible fixture line' }];
const visible = await window.__islandYandex.read();
assert.equal(visible.lines[0].seconds, 2);
assert.equal(requests, 1);
const forcedPlain = await window.__islandYandex.read(null, true);
assert.equal(forcedPlain.lines.length, 0);
assert.equal(forcedPlain.plain, 'fixture text');
console.log('Yandex adapter: plain cache upgrade, late model, missing flag, timed cache, visible model and plain-only checks passed.');
const calls = [];
context.sonataState.position = 30;
context.sonataState.volume = .41;
const inputs = ['1', '120'].map(max => ({ min: '0', max, value: '0', __reactPropsTest: {
  onMouseDown() { calls.push('down'); },
  onChange(e) { calls.push('change'); context.sonataState[max === '1' ? 'volume' : 'position'] = Number(e.target.value); },
  onMouseUp() { calls.push('up'); }
} }));
const controlsWindow = {};
const ratings = Object.fromEntries(['like', 'dislike'].map(kind => [kind, { pressed: false, disabled: false, clicks: 0,
  closest() { return this; }, getAttribute() { return String(this.pressed); }, click() { this.pressed = !this.pressed; this.clicks++; }
}]));
vm.runInNewContext(source, { window: controlsWindow, document: { querySelectorAll: selector => selector.includes('input') ? inputs : selector.includes('data-test-id=') ? [ratings[selector.includes('DISLIKE_BUTTON') ? 'dislike' : 'like']] : [element] }, MouseEvent: class {}, setTimeout });
const changedVolume = await controlsWindow.__islandYandex.control('volume', .25);
assert.equal(changedVolume.volume, .25);
assert.equal(changedVolume.position, 30);
const changedPosition = await controlsWindow.__islandYandex.control('seek', 80);
assert.equal(changedPosition.position, 80);
assert.equal(changedPosition.volume, .25);
assert.equal((await controlsWindow.__islandYandex.control('seek', 500)).position, 120);
assert.equal((await controlsWindow.__islandYandex.control('unknown', 10)).success, false);
assert.equal(calls.join(','), 'down,change,up,down,change,up,down,change,up');
console.log('Yandex controls: seek, volume, bounds and commit checks passed.');
assert.equal((await controlsWindow.__islandYandex.control('like', 0, 'wrong-track')).success, false);
assert.equal(ratings.like.clicks, 0);
assert.equal((await controlsWindow.__islandYandex.control('like', 0, '200')).liked, true);
assert.equal((await controlsWindow.__islandYandex.control('like', 0, '200')).liked, false);
assert.equal((await controlsWindow.__islandYandex.control('dislike', 0, '200')).disliked, true);
ratings.dislike.disabled = true;
assert.equal((await controlsWindow.__islandYandex.control('dislike', 0, '200')).success, false);
assert.equal(ratings.dislike.clicks, 1);
console.log('Yandex ratings: native click, toggle, stale track and disabled button checks passed (synthetic player).');
const refreshedState = { ...context.sonataState, position: 7, volume: .7 };
element.__reactFiberTest.dependencies.firstContext.memoizedValue = { ...context, sonataState: refreshedState };
assert.equal(controlsWindow.__islandYandex.playback().position, 7);
assert.equal(controlsWindow.__islandYandex.playback().volume, .7);
assert.equal(controlsWindow.__islandYandex.models.state, refreshedState);
element.__reactFiberTest.dependencies.firstContext.memoizedValue = context;
const originalChange = inputs[0].__reactPropsTest.onChange;
delete inputs[0].__reactPropsTest.onChange;
assert.equal((await controlsWindow.__islandYandex.control('volume', .9)).success, false);
inputs[0].__reactPropsTest.onChange = originalChange;
console.log('Yandex recovery: replaced React context refreshes and uncommitted slider changes are rejected.');
let coldRequests = 0;
const schema = { create(snapshot) {
  assert.equal(snapshot.isVisible, false);
  return { async getData(id) { coldRequests++; this.currentTrackId = id; this.loadingState = 'RESOLVE'; this.lines = [{ fromSec: 1, toSec: 4, text: 'cold fixture' }]; } };
} };
const coldMeta = { id: '300', title: 'Cold fixture', artists: [{ name: 'Synthetic' }], durationMs: 120000 };
const nextMeta = { ...coldMeta, id: '400', title: 'Next fixture' };
const coldPlain = { ...plain, $treenode: { ...plain.$treenode, root: { environment: {}, storedValue: { fullscreenPlayer: { $treenode: { type: { properties: { syncLyrics: schema } } } } } } } };
const coldContext = { sonataState: { entityMeta: coldMeta }, trackLyrics: coldPlain, fullscreenPlayer: { syncLyrics: {} } };
const engine = { playbackController: { activePlayback: { value: { playbackState: { queueState: { nextEntity: { value: { entity: { data: { meta: nextMeta } } } } } } } } } };
const coldElement = { __reactFiberTest: { dependencies: { firstContext: { memoizedValue: coldContext, next: { memoizedValue: engine } } } } };
const coldWindow = {};
vm.runInNewContext(source, { window: coldWindow, document: { querySelectorAll: () => [coldElement] } });
const coldAdapter = coldWindow.__islandYandex;
const cold = await Promise.all([coldAdapter.read(), coldAdapter.read()]);
assert.equal(cold[0].lines.length, 1);
assert.equal(coldRequests, 1);
assert.equal(Object.keys(coldContext.fullscreenPlayer.syncLyrics).length, 0);
assert.equal(coldAdapter.nextTrack().id, '400');
coldAdapter.warmNext(); await coldAdapter.warmJob;
assert.equal(coldRequests, 2);
assert.equal(coldAdapter.takePrefetch('fixture').result.lines.length, 1);
assert.equal(coldAdapter.takePrefetch('fixture'), null);
coldContext.sonataState.entityMeta = nextMeta;
assert.equal((await coldAdapter.read()).id, '400');
assert.equal(coldRequests, 2);
console.log('Yandex cold start: no lyrics screen required, concurrent requests shared, next queue track prefetched and reused on transition.');

const wordLine = window.__islandYandex.timedLine({fromSec: 1, toSec: 6, text: 'one two', words: [{fromSec: 1.3, toSec: 2, text: 'one'}, {fromSec: 4.2, toSec: 5, text: 'two'}]});
assert.equal(wordLine.words.length, 2);
assert.equal(wordLine.words[1].seconds, 4.2);
assert.equal(wordLine.words[1].start, 4);
assert.equal(window.__islandYandex.timedLine({fromSec: 1, toSec: 6, text: 'plain line'}).words, undefined);
console.log('Word timing: native boundaries preserved; plain lines do not invent words.');

const album = {disabled:false,getAttribute:()=>null,closest:()=>null,parentElement:null};
const nativeTrack = {disabled:false,getAttribute:()=>null,closest:()=>null,getClientRects:()=>[{}],parentElement:{querySelector:()=>({}),parentElement:null}};
const ratingContext = {document:{querySelectorAll:()=>[album,nativeTrack]}};
vm.runInNewContext('globalThis.pick = '+window.__islandYandex.ratingButton.toString().replace(/^ratingButton/, 'function'),ratingContext);
assert.equal(ratingContext.pick('like'),nativeTrack);
console.log('Ratings recovery: transport buttons are selected without relying on hashed CSS names.');

window.__ymspPlaybackSource = () => ({provider:'uncensored',id:'100',sha256:'a'.repeat(64),duration:106.527325});
const externalMetadata=window.__islandYandex.metadata();
assert.equal(externalMetadata.duration,106.527325);
assert.equal(externalMetadata.audioSource.sha256,'a'.repeat(64));
window.__ymspPlaybackSource=()=>({pending:true});
assert.equal(window.__islandYandex.metadata().audioPending,true);
assert.equal(window.__islandYandex.metadata().audioSource,null);
window.__ymspPlaybackSource=()=>null;
assert.equal(window.__islandYandex.metadata().audioSource,null);
console.log('UNCENSORED: exact external duration and fingerprint are separate from official metadata.');

let clipAudioClicks=0;
context.sonataState.status='paused';
const clipAudioButton={disabled:false,closest:()=>true,click(){clipAudioClicks++;context.sonataState.status=context.sonataState.status==='playing'?'paused':'playing';}};
const clipAudioWindow={};
vm.runInNewContext(source,{window:clipAudioWindow,document:{querySelectorAll:selector=>selector.startsWith('button[data-test-id=')?(selector.includes('LIKE_BUTTON')?[]:[clipAudioButton]):[element],querySelector:()=>null},setTimeout});
const clipAudioId=clipAudioWindow.__islandYandex.metadata().id;
assert.equal((await clipAudioWindow.__islandYandex.control('play',0,'stale-track')).success,false);
await clipAudioWindow.__islandYandex.control('pause',0,clipAudioId);assert.equal(clipAudioClicks,0);
await clipAudioWindow.__islandYandex.control('play',0,clipAudioId);assert.equal(clipAudioClicks,1);
await clipAudioWindow.__islandYandex.control('play',0,clipAudioId);assert.equal(clipAudioClicks,1);
await clipAudioWindow.__islandYandex.control('pause',0,clipAudioId);assert.equal(clipAudioClicks,2);
console.log('Clip audio handoff: explicit pause/play are idempotent and reject a changed track.');

assert.equal((await controlsWindow.__islandYandex.control('seek',10.8)).position,10);
console.log('Seek granularity: integer player sliders quantize backward instead of skipping the first word.');
const actual = { playerState: { progress: { value: { position: 1.25 } }, status: { value: 'playing' } }, queueState: { currentEntity: { value: { entity: { data: { meta: { id: '999', title: 'New actual track', artists: [{name:'Actual artist'}], durationMs: 120000 } } } } } } };
const activeElement={__reactFiberActual:{dependencies:{firstContext:{memoizedValue:{playbackController:{activePlayback:{value:{playbackState:actual}}}}}}}};
inputs[0].__reactFiberActual=activeElement.__reactFiberActual;
const direct=controlsWindow.__islandYandex.playback();
actual.queueState.prevEntity={value:{entity:{data:{meta:{id:'888:1',title:'Previous actual track'}}}}};
actual.queueState.nextEntity={value:{entity:{data:{meta:{id:'1000',title:'Next actual track',artists:[{name:'Next artist'}],coverUri:'fixture.invalid/next/%%'}}}}};
const queued=controlsWindow.__islandYandex.playback();
assert.equal(queued.previousTrackId,'888');assert.equal(queued.nextTrack.id,'1000');assert.equal(queued.nextTrack.artworkUrl,'https://fixture.invalid/next/100x100');
actual.queueState.prevEntity.value.entity.data.meta.coverUri='fixture.invalid/previous/%%';
assert.equal(controlsWindow.__islandYandex.playback().previousTrack.artworkUrl,'https://fixture.invalid/previous/100x100');
actual.queueState.currentEntity.value.entity.data.meta.coverUri='fixture.invalid/current/%%';
context.sonataState.entityMeta.coverUri='fixture.invalid/stale/%%';
assert.equal(controlsWindow.__islandYandex.playback().artworkUrl,'https://fixture.invalid/current/200x200');
assert.equal(direct.trackId,'999');assert.equal(direct.title,'New actual track');assert.equal(direct.position,1.25);assert.equal(direct.playing,true);
assert.equal((await controlsWindow.__islandYandex.control('seek',25,'old-track')).success,false);
delete inputs[0].__reactFiberActual;
const raceOriginalChange=inputs[1].__reactPropsTest.onChange;
inputs[1].__reactPropsTest.onChange=e=>{raceOriginalChange(e);meta.id='changed-during-seek';};
const previousId=controlsWindow.__islandYandex.metadata().id;
assert.equal((await controlsWindow.__islandYandex.control('seek',25,previousId)).success,false);
console.log('Playback ownership: current engine metadata/position override stale UI state; seeks reject track changes before and during commit.');

// Queue contexts can live on the fullscreen transport even when its range input is absent.
const entity = (id, title) => ({entity:{data:{meta:{id,title,artists:[{name:'Queue artist'}],coverUri:'fixture.invalid/'+id+'/%%'}}}});
const queueState = {currentEntity:{value:entity('200','Current')},nextEntity:{value:undefined},
  nextIndex:{value:1},order:{value:[0,2,1]},entityList:{value:[entity('200','Current'),entity('201','Wrong list order'),entity('202','Shuffled next')]}};
const queueController = {playbackController:{activePlayback:{value:{state:{queueState}}}}};
const queueElement = {__reactFiberQueue:{dependencies:{firstContext:{memoizedValue:queueController}}}};
const queueWindow = {};
vm.runInNewContext(source,{window:queueWindow,document:{querySelectorAll: selector => selector === 'input[type="range"]' || selector.startsWith('button[data-test-id=') ? [] : [element,queueElement]}});
assert.equal(queueWindow.__islandYandex.playback().nextTrack.id,'202');
assert.equal(queueWindow.__islandYandex.playback().nextTrack.artist,'Queue artist');
queueState.nextEntity.value=entity('203','Resolved next');
assert.equal(queueWindow.__islandYandex.playback().nextTrack.id,'203');
queueState.nextEntity.value=undefined;queueState.nextIndex.value=null;
assert.equal(queueWindow.__islandYandex.playback().nextTrack,null);
queueState.nextIndex.value=1;queueState.entityList.value[2]=entity('200','Repeat current');
assert.equal(queueWindow.__islandYandex.playback().nextTrack,null);
console.log('Queue recovery: fullscreen context without sliders, active state wrapper, explicit shuffled index, end of queue and current-track rejection passed.');

{
  const visits = [];
  const links = ['41','42'].map(id => ({
    closest: () => true, getAttribute: () => '/artist?artistId=' + id, click: () => visits.push(id)
  }));
  const artistWindow = {};
  const data = {id:'777',artists:[{id:41,name:'First'},{id:42,name:'Second'}]};
  const artistElement = {__reactFiberTest:{dependencies:{firstContext:{memoizedValue:{
    sonataState:{entityMeta:data},trackLyrics:plain
  }}}}};
  vm.runInNewContext(source,{window:artistWindow,document:{
    querySelectorAll: selector => selector.startsWith('a[') ? links : [artistElement]
  }});
  const api=artistWindow.__islandYandex;
  assert.equal(api.openArtist('777','42'),true);
  assert.equal(api.openArtist('777','43'),false);
  data.id='778';
  assert.equal(api.openArtist('777','41'),false);
  assert.deepEqual(visits,['42']);
  console.log('Artist selection and stale track protection passed.');
}
