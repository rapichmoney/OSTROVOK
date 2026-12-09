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
  let connected=false, manualUntil=0, dragging=false, volumeDragging=false, busy=false, loading=false, compact=true, trackOwner='', compactSignature='';
  const fmt=value=>Math.floor(Math.max(0,value)/60)+':'+String(Math.floor(Math.max(0,value)%60)).padStart(2,'0');
  try { compact=localStorage.getItem('compact')!=='0'; } catch {}
  function applyMode(){document.body.classList.toggle('compact',compact);$('mode').setAttribute('aria-pressed',String(compact));$('mode').setAttribute('aria-label',compact?'Полный вид':'Компактный вид');}
  function toggleMode(){compact=!compact;applyMode();if(!compact)follow();try{localStorage.setItem('compact',compact?'1':'0');}catch{}}
  applyMode();$('mode').addEventListener('click',toggleMode);$('playerTab').addEventListener('click',toggleMode);
  $('compactCard').addEventListener('click',toggleMode);$('compactCard').addEventListener('keydown',event=>{if(event.key==='Enter'||event.key===' '){event.preventDefault();toggleMode();}});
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
  function follow(){
    manualUntil=0;$('follow').hidden=true;
    if(active>=0&&!compact){const list=$('lyrics'),row=rows[active];list.scrollTo({top:Math.max(0,row.offsetTop-list.offsetTop-(list.clientHeight-row.offsetHeight)/2),behavior:state?.reducedMotion?'instant':'smooth'});}
  }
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
  $('like').addEventListener('click',()=>command('like'));$('dislike').addEventListener('click',()=>command('dislike'));
  $('volume').addEventListener('input',()=>{volumeDragging=true;$('volumeText').textContent=Math.round(Number($('volume').value)*100)+'%';});
  $('volume').addEventListener('change',async()=>{await command('volume',Number($('volume').value));volumeDragging=false;});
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
      for(const field of ['top','middle','bottom','rim','compactTop','compactMiddle','compactBottom'])if(/^#[0-9a-f]{6}$/i.test(next[field]))document.documentElement.style.setProperty('--'+field,next[field]);
      document.documentElement.style.setProperty('--radius',Math.max(0,Math.min(40,next.radius??28))+'px');
      document.documentElement.style.setProperty('--family',next.font?.startsWith('Aminahs')?'Ostrovok, "Segoe UI", sans-serif':'"Segoe UI", sans-serif');
      if(Number.isFinite(next.playerHeight))document.documentElement.style.setProperty('--height',Math.max(400,Math.min(1600,next.playerHeight))+'px');
      document.body.classList.toggle('album',!!next.albumLayout);
      $('like').hidden=!next.canLike;$('like').disabled=!next.canLike;$('like').classList.toggle('liked',!!next.liked);$('like').setAttribute('aria-pressed',String(!!next.liked));$('dislike').hidden=!next.canDislike;$('dislike').disabled=!next.canDislike;
      $('volume').disabled=!next.canVolume;if(!volumeDragging){$('volume').value=next.volume||0;$('volumeText').textContent=Math.round((next.volume||0)*100)+'%';}
      $('bars').hidden=!next.playing;[...$('bars').children].forEach((bar,i)=>bar.style.transform='scaleY('+Math.max(.15,Math.min(1,next.levels?.[i]||0))+')');
      $('play').disabled=!next.canPlay;$('next').disabled=!next.canNext;$('previous').disabled=!next.canPrevious;$('timeline').disabled=!next.canSeek;
      $('play').setAttribute('aria-label',next.playing?'Пауза':'Воспроизвести');$('playIcon').setAttribute('d',next.playing?'M2 2H8V22H2Z M14 2H20V22H14Z':'M5 2L19 12L5 22Z');
      $('timeline').max=Math.max(1,next.duration);$('duration').textContent=fmt(next.duration);
      if(artworkRevision!==next.artworkRevision){artworkRevision=next.artworkRevision;for(const id of ['art','compactArt']){$(id).hidden=!next.hasArtwork;if(next.hasArtwork)$(id).src='/artwork?v='+artworkRevision;else $(id).removeAttribute('src');}}
      $('artFallback').toggleAttribute('hidden',!!next.hasArtwork);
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
    }catch{connected=false;$('compactText').textContent='Нет связи с OSTROVOK';$('message').textContent='Нет связи с OSTROVOK. Проверьте, что приложение запущено и страница включена в настройках.';for(const id of ['play','next','previous','timeline','volume','like','dislike'])$(id).disabled=true;}
    finally{loading=false;}
  }
  async function loop(){await poll();setTimeout(loop,400);}loop();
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
      const signature=state.owner+':'+lyricsRevision+':'+active+':'+word+':'+connected;
      if(signature!==compactSignature){
        compactSignature=signature;
        if(active>=0){if(state.readAlong)fill($('compactText'),lines[active],overlayWordAt(lines[active].words||[],time));else{$('compactText').replaceChildren();const text=document.createElement('span');text.className='song';text.textContent=lines[active].text;$('compactText').append(text);}}
        else{$('compactText').replaceChildren();const title=document.createElement('span');title.className='song';title.textContent=state.available?state.title:'OSTROVOK';$('compactText').append(title);if(state.available&&state.artist){const artist=document.createElement('span');artist.className='artist';artist.textContent=' · '+state.artist;$('compactText').append(artist);}}
      }
    }
    requestAnimationFrame(frame);
  }requestAnimationFrame(frame);
})();
