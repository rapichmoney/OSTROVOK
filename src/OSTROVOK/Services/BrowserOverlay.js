'use strict';
function overlayLineAt(lines, time) {
  let index = -1;
  for (let i=0;i<lines.length;i++) { if (lines[i].seconds>time) break; index=i; }
  return index>=0 && time<lines[index].endSeconds ? index : -1;
}
function overlayWordAt(words, time) {
  return words.findIndex(word=>word.seconds<=time && time<word.endSeconds);
}
function overlayPosition(state, elapsed) {
  return Math.max(0, Math.min(state.duration, state.position + (state.playing ? Math.min(3,Math.max(0,elapsed)) : 0)));
}
if (typeof document !== 'undefined') (()=>{
  const $=id=>document.getElementById(id);
  let state=null, received=0, lines=[], rows=[], active=-1, word=-2, key='', lyricsRevision=-1, artworkRevision=-1;
  let connected=false, manualUntil=0, dragging=false, busy=false, loading=false, compact=false, trackOwner='';
  const fmt=value=>Math.floor(Math.max(0,value)/60)+':'+String(Math.floor(Math.max(0,value)%60)).padStart(2,'0');
  try { compact=localStorage.getItem('compact')==='1'; } catch {}
  function applyMode(){document.body.classList.toggle('compact',compact);$('mode').setAttribute('aria-pressed',String(compact));$('mode').setAttribute('aria-label',compact?'Полный вид':'Компактный вид');}
  applyMode();$('mode').addEventListener('click',()=>{compact=!compact;applyMode();try{localStorage.setItem('compact',compact?'1':'0');}catch{}});
  function clearLyrics(){lines=[];rows=[];active=-1;word=-2;$('lyrics').replaceChildren();$('plain').textContent='';$('plain').hidden=true;$('follow').hidden=true;}
  function currentTime(){return state?overlayPosition(state,(performance.now()-received)/1000)+state.adjustment:0;}
  function fill(row,line,at){
    row.replaceChildren();let readThrough=0;
    for(const w of line.words||[])if(w.endSeconds<=currentTime())readThrough=Math.max(readThrough,w.start+w.length);
    const w=at>=0?line.words[at]:null;
    if(w)readThrough=Math.min(readThrough,w.start);
    const read=document.createElement('span');read.className='read';read.textContent=line.text.slice(0,readThrough);row.append(read);
    if(w){row.append(document.createTextNode(line.text.slice(readThrough,w.start)));const mark=document.createElement('mark');mark.textContent=line.text.slice(w.start,w.start+w.length);row.append(mark);row.append(document.createTextNode(line.text.slice(w.start+w.length)));}
    else row.append(document.createTextNode(line.text.slice(readThrough)));
  }
  function follow(){manualUntil=0;$('follow').hidden=true;if(active>=0)rows[active].scrollIntoView({block:'center',behavior:state?.reducedMotion?'instant':'smooth'});}
  $('follow').addEventListener('click',follow);
  for(const event of ['wheel','touchstart','pointerdown'])$('lyrics').addEventListener(event,()=>{manualUntil=performance.now()+6000;$('follow').hidden=false;},{passive:true});
  async function request(url,options={}){
    const controller=new AbortController(),timeout=setTimeout(()=>controller.abort(),3500);
    try {const response=await fetch(url,{cache:'no-store',...options,signal:controller.signal});if(!response.ok)throw new Error('HTTP '+response.status);return response;}
    finally{clearTimeout(timeout);}
  }
  async function command(command,value=0){
    if(busy||!state||!connected)return;busy=true;
    try{await request('/api/control',{method:'POST',headers:{'Content-Type':'application/json','X-OSTROVOK-Key':key},body:JSON.stringify({command,value,owner:state.owner})});$('message').textContent='';}
    catch{$('message').textContent='Команда не выполнена. Проверьте плеер.';}
    finally{busy=false;await poll();}
  }
  $('play').addEventListener('click',()=>command('toggle'));$('previous').addEventListener('click',()=>command('previous'));$('next').addEventListener('click',()=>command('next'));
  $('timeline').addEventListener('input',()=>{dragging=true;$('elapsed').textContent=fmt(Number($('timeline').value));});
  $('timeline').addEventListener('change',async()=>{await command('seek',Number($('timeline').value));dragging=false;});
  async function poll(){
    if(loading)return;loading=true;
    try{
      const next=await(await request('/api/state')).json();state=next;received=performance.now();key=next.key;connected=true;
      if(trackOwner!==next.owner){trackOwner=next.owner;clearLyrics();lyricsRevision=-1;artworkRevision=-1;manualUntil=0;}
      $('title').textContent=next.available?next.title:'OSTROVOK';$('artist').textContent=next.available?next.artist:'Включите песню в плеере';
      $('verified').hidden=!next.verified;document.body.classList.toggle('reduced',next.reducedMotion);
      if(/^#[0-9a-f]{6}$/i.test(next.accent))document.documentElement.style.setProperty('--accent',next.accent);
      $('play').disabled=!next.canPlay;$('next').disabled=!next.canNext;$('previous').disabled=!next.canPrevious;$('timeline').disabled=!next.canSeek;
      $('play').setAttribute('aria-label',next.playing?'Пауза':'Воспроизвести');$('playIcon').setAttribute('d',next.playing?'M8 4v16M16 4v16':'M7 4l13 8-13 8z');
      $('timeline').max=Math.max(1,next.duration);$('duration').textContent=fmt(next.duration);
      if(artworkRevision!==next.artworkRevision){artworkRevision=next.artworkRevision;$('art').hidden=!next.hasArtwork;if(next.hasArtwork)$('art').src='/artwork?v='+artworkRevision;else $('art').removeAttribute('src');}
      if(lyricsRevision!==next.lyricsRevision){
        const lyrics=await(await request('/api/lyrics')).json();
        // A track may change between the two requests; never paint another song's text.
        if(lyrics.owner===next.owner&&lyrics.revision===next.lyricsRevision){
          clearLyrics();lyricsRevision=lyrics.revision;lines=lyrics.lines||[];
          rows=lines.map((line,i)=>{const row=document.createElement('button');row.type='button';row.className='line';row.textContent=line.text;row.addEventListener('click',()=>command('seek',Math.max(0,line.seconds-next.adjustment)));$('lyrics').append(row);return row;});
          if(!lines.length&&lyrics.plain){$('plain').textContent=lyrics.plain;$('plain').hidden=false;}
        }
      }
      $('message').textContent=next.available?'':'Оставьте OSTROVOK и музыкальный плеер запущенными.';
    }catch{connected=false;$('message').textContent='Нет связи с OSTROVOK. Проверьте, что приложение запущено и страница включена в настройках.';for(const id of ['play','next','previous','timeline'])$(id).disabled=true;}
    finally{loading=false;}
  }
  async function loop(){await poll();setTimeout(loop,800);}loop();
  document.addEventListener('visibilitychange',()=>{if(!document.hidden)poll();});
  function frame(){
    if(state&&connected){
      const age=(performance.now()-received)/1000;
      if(!dragging){const position=overlayPosition(state,age);$('timeline').value=position;$('elapsed').textContent=fmt(position);}
      const time=currentTime(),index=overlayLineAt(lines,time);
      if(index!==active){
        if(active>=0){rows[active].classList.remove('active');rows[active].textContent=lines[active].text;}
        active=index;word=-2;
        if(active>=0){rows[active].classList.add('active');if(performance.now()>manualUntil)follow();}
      }
      if(active>=0){const at=state.readAlong?overlayWordAt(lines[active].words||[],time):-1;
        // Include completed count so gaps also remove the marker at the exact end.
        const signature=String(at)+':'+(lines[active].words||[]).filter(w=>w.endSeconds<=time).length+':'+state.readAlong;
        if(signature!==word){word=signature;if(state.readAlong)fill(rows[active],lines[active],at);else rows[active].textContent=lines[active].text;}
      }
    }
    requestAnimationFrame(frame);
  }requestAnimationFrame(frame);
})();
