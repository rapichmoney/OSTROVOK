(() => {
  if (window.__islandYandex?.version === 19 && window.__islandYandex.refresh()) return true;
  const playerScope = '[data-test-id="PLAYERBAR_DESKTOP"],[data-test-id="VIBE_PLAYERBAR"],[data-test-id="PLAYER_BAR"],[data-test-id="FULLSCREEN_PLAYER_MODAL"],[class*="PlayerBar"],[class*="FullscreenPlayer"]';
  function findModels() {
    const candidates = [...document.querySelectorAll('input[type="range"],button[data-test-id="LIKE_BUTTON"],button[data-test-id="PLAY_BUTTON"]'), ...document.querySelectorAll('button,main,section,[data-test-id]')].slice(0, 400);
    const seen = new Set();
    for (const element of candidates) {
      let fiber = element[Object.keys(element).find(k => k.startsWith('__reactFiber'))];
      for (let depth = 0; fiber && depth < 45 && !seen.has(fiber); depth++, fiber = fiber.return) {
        seen.add(fiber);
        for (let context = fiber.dependencies?.firstContext; context; context = context.next) {
          const value = context.memoizedValue;
          if (value?.sonataState && value?.trackLyrics) return { state: value.sonataState, plain: value.trackLyrics, fullscreen: value.fullscreenPlayer, sync: value.fullscreenPlayer?.syncLyrics };
        }
      }
    }
    return null;
  }
  let models = findModels();
  if (!models) return false;
  const cache = new Map();
  const pending = new Map(), delivered = new Map();
  const metadataOf = meta => meta?.id ? ({ id: String(meta.realId || meta.id).split(':')[0], title: meta.title || '', artist: (meta.artists || []).map(a => a.name).filter(Boolean).join(', '), duration: Number(meta.durationMs || 0) / 1000, hasLyrics: !!meta.hasLyrics, hasSyncLyrics: !!meta.hasSyncLyrics }) : null;
  const adapter = {
    version: 19, get models() { return models; }, syncFactory: null, warmId: '', warmAt: 0, warmJob: null,
    refresh() { const fresh = findModels(); if (!fresh) return false; models = fresh; return true; },
    ratingButton(kind) {
      const buttons = Array.from(document.querySelectorAll('button[data-test-id="' + (kind === 'like' ? 'LIKE_BUTTON' : 'DISLIKE_BUTTON') + '"]'));
      // Never use an album/artist/playlist rating as a substitute for the current track.
      const enabled = buttons.filter(e => !e.disabled && e.getAttribute('aria-disabled') !== 'true');
      const player = enabled.find(e => e.closest(playerScope));
      if (player) return player;
      const transport = enabled.filter(e => {
        let parent = e.parentElement;
        for (let depth = 0; parent && depth < 5; depth++, parent = parent.parentElement)
          if (parent.querySelector?.('button[data-test-id="PLAY_BUTTON"],button[data-test-id="PAUSE_BUTTON"]')
              && parent.querySelector?.('input[type="range"]')) return true;
        return false;
      });
      return transport.find(e => !!e.getClientRects?.().length) || transport[0] || (buttons.length === 1 ? buttons[0] : null);
    },
    activePlayback() {
      const seen = new Set(), candidates = [];
      for (const element of [...document.querySelectorAll('input[type="range"]'), ...document.querySelectorAll(playerScope), ...document.querySelectorAll('button,main,section,[data-test-id]')].slice(0, 400)) {
        let fiber = element[Object.keys(element).find(k => k.startsWith('__reactFiber'))];
        for (let depth = 0; fiber && depth < 45 && !seen.has(fiber); depth++, fiber = fiber.return) {
          seen.add(fiber);
          for (let context = fiber.dependencies?.firstContext; context; context = context.next) {
            const active = context.memoizedValue?.playbackController?.activePlayback?.value;
            const state = active?.playbackState ?? active?.state;
            if (state?.queueState && !candidates.includes(state)) candidates.push(state);
          }
        }
      }
      return candidates.find(state => state.playerState && this.queueItem(state, 'current')) ??
        candidates.find(state => state.playerState) ??
        candidates.find(state => this.queueItem(state, 'current')) ?? candidates[0] ?? null;
    },
    queueItem(active, direction) {
      const queue = active?.queueState;
      const field = direction === 'current' ? 'currentEntity' : direction === 'next' ? 'nextEntity' : 'prevEntity';
      const value = queue?.[field];
      const direct = value && typeof value === 'object' && 'value' in value ? value.value : value;
      if (direct?.entity?.data?.meta) return direct;
      const unbox = value => value && typeof value === 'object' && 'value' in value ? value.value : value;
      const index = unbox(queue?.[direction === 'current' ? 'index' : direction === 'next' ? 'nextIndex' : 'prevIndex']);
      const order = unbox(queue?.order), list = unbox(queue?.entityList);
      if (!Number.isInteger(index) || index < 0 || !Array.isArray(order) || !Array.isArray(list)) return null;
      const entityIndex = order[index];
      return Number.isInteger(entityIndex) && entityIndex >= 0 ? list[entityIndex] ?? null : null;
    },
    artistLink(id) {
      if (!/^[0-9]+$/.test(id)) return null;
      const links = Array.from(document.querySelectorAll('a[href]')).filter(a => {
        if (!a.closest?.(playerScope)) return false;
        const href = a.getAttribute('href') || '';
        return href.split(/[?#]/)[0] === '/artist/' + id ||
          href.startsWith('/artist?') && new URLSearchParams(href.slice(8).split('#')[0]).get('artistId') === id;
      });
      return links.find(a => a.getClientRects?.().length) ?? links[0] ?? null;
    },
    openArtist(trackId, artistId) {
      if (!trackId || !/^[0-9]+$/.test(artistId) || !this.refresh()) return false;
      const meta = this.metadata();
      if (meta?.id !== trackId || !meta.artists.some(a => a.id === artistId)) return false;
      const link = this.artistLink(artistId);
      if (link) link.click();
      else if (typeof window.next?.router?.push === 'function') {
        if (models.fullscreen?.isOpened) models.fullscreen.close?.();
        window.next.router.push('/artist?artistId=' + artistId);
      }
      else return false;
      return true;
    },
    playback() {
      if (!this.refresh()) return null;
      const like = this.ratingButton('like'), dislike = this.ratingButton('dislike');
      const active = this.activePlayback();
      const meta = this.metadata(active);
      const progress = active?.playerState?.progress?.value;
      const status = active?.playerState?.status?.value;
      if (!meta) return null;
      const next = this.nextTrack(active, meta.id), previous = this.previousTrack(active, meta.id);
      return { position: Number(progress?.position ?? models.state.position ?? 0), volume: Number(models.state.volume ?? 1),
        artists: meta.artists,
        title: meta?.title || '', artist: meta?.artist || '', duration: meta?.duration || 0, playing: status != null ? status === 'playing' : models.state.status === 'playing' || !!document.querySelector?.('[class*="PlayerBar"] button[data-test-id="PAUSE_BUTTON"]'),
        artworkUrl: meta.artworkUrl, nextTrack: next, previousTrack: previous, previousTrackId: previous?.id || '',
        trackId: meta?.id || '', liked: like?.getAttribute('aria-pressed') === 'true', disliked: dislike?.getAttribute('aria-pressed') === 'true',
        canLike: !!like && !like.disabled, canDislike: !!dislike && !dislike.disabled, audioSource: meta?.audioSource || null, audioPending: !!meta?.audioPending };
    },
    async control(kind, value, expectedTrackId) {
      if (!this.refresh()) return { success: false };
      if (expectedTrackId && this.metadata()?.id !== expectedTrackId) return { success: false };
      if (kind === 'play' || kind === 'pause') {
        const state = this.playback();
        if (state?.playing === (kind === 'play')) return { success: true, ...state };
        kind = 'toggle';
      }
      if (['toggle', 'next', 'previous'].includes(kind)) {
        const ids = kind === 'toggle' ? ['PLAY_BUTTON','PAUSE_BUTTON'] : [kind === 'next' ? 'NEXT_TRACK_BUTTON' : 'PREVIOUS_TRACK_BUTTON'];
        const buttons = ids.flatMap(id => Array.from(document.querySelectorAll('button[data-test-id="' + id + '"]')))
          .filter(e => e.closest(playerScope) && !e.disabled && e.getAttribute?.('aria-disabled') !== 'true');
        const button = buttons.find(e => e.getClientRects?.().length) ?? buttons[0];
        const before = this.playback();
        if (!button || !before?.trackId) return { success: false };
        button.click();
        for (let attempt = 0; attempt <= 30; attempt++) {
          const state = this.playback();
          if (state?.trackId && (kind === 'toggle' && state.playing !== before.playing || state.trackId !== before.trackId ||
              kind === 'previous' && before.position >= 2 && state.position <= before.position - 2))
            return { success: true, ...state };
          if (attempt < 30) await new Promise(resolve => setTimeout(resolve, 50));
        }
        return { success: false };
      }
      if (kind === 'like' || kind === 'dislike') {
        const button = this.ratingButton(kind);
        if (!expectedTrackId || this.metadata()?.id !== expectedTrackId || !button || button.disabled) return { success: false };
        button.click();
        await new Promise(resolve => setTimeout(resolve, 200));
        const state = this.playback();
        return state?.trackId === expectedTrackId ? { success: true, ...state } : { success: false };
      }
      if (!['seek', 'volume'].includes(kind) || !Number.isFinite(value)) return { success: false };
      const find = () => Array.from(document.querySelectorAll('input[type="range"]')).find(e => kind === 'volume' ? Number(e.max) === 1 : Number(e.max) > 1);
      const input = find();
      if (!input) return { success: false };
      const props = e => e?.[Object.keys(e).find(k => k.startsWith('__reactProps'))];
      const event = type => ({ target: input, currentTarget: input, nativeEvent: new MouseEvent(type, { button: 0 }), stopPropagation() {}, preventDefault() {} });
      value = Math.max(Number(input.min || 0), Math.min(Number(input.max), value));
      // Range inputs round to their step before React receives the change.
      // Quantize backward so a lyric seek cannot jump over its first word.
      const step = Number(input.step || 1), minimum = Number(input.min || 0);
      if (kind === 'seek' && input.step !== 'any' && Number.isFinite(step) && step > 0)
        value = Math.max(minimum, minimum + Math.floor((value - minimum) / step) * step);
      props(input)?.onMouseDown?.(event('mousedown'));
      input.value = String(value);
      props(input)?.onChange?.(event('change'));
      await new Promise(resolve => setTimeout(resolve, 30));
      props(find())?.onMouseUp?.(event('mouseup'));
      await new Promise(resolve => setTimeout(resolve, 30));
      const state = this.playback();
      if (!state || expectedTrackId && state.trackId !== expectedTrackId) return { success: false };
      return { success: Math.abs((kind === 'volume' ? state.volume : state.position) - value) < (kind === 'volume' ? .015 : 1.5), ...state };
    },
    captureSync(model) {
      if (!model?.$treenode || !Array.isArray(model.lines) || typeof model.getData !== 'function') return false;
      const node = model.$treenode;
      this.syncFactory = { type: node.type, environment: node.root.environment,
        snapshot: { ...model.toJSON(), lines: [], currentTrackId: null, loadingState: 'IDLE' } };
      return true;
    },
    coverUrl(meta) {
      const albums = Array.isArray(meta?.albums) ? meta.albums : [];
      const cover = [meta?.coverUri, ...albums.map(album => album?.coverUri)]
        .find(value => typeof value === 'string' && value.trim());
      if (!cover) return '';
      return (cover.startsWith('https://') ? '' : 'https://') + cover.replace('%%', '200x200');
    },
    metadata(active = this.activePlayback()) {
      const current = this.queueItem(active, 'current');
      const meta = current?.entity?.data?.meta || (active?.playerState ? null : models.state.entityMeta);
      if (!meta?.id) return null;
      let audioSource = null;
      try { audioSource = typeof window.__ymspPlaybackSource === 'function' ? window.__ymspPlaybackSource() : null; } catch {}
      return { id: String(meta.realId || meta.id).split(':')[0], title: meta.title || '',
        artworkUrl: this.coverUrl(meta),
        artists: (meta.artists || []).filter(a=>a.name).map(a=>({name:a.name,id:String(a.id || '')})),
        artist: (meta.artists || []).map(a => a.name).filter(Boolean).join(', '),
        duration: Number(audioSource?.duration) > 0 ? Number(audioSource.duration) : Number(meta.durationMs || 0) / 1000,
        hasLyrics: !!meta.hasLyrics, hasSyncLyrics: !!meta.hasSyncLyrics, audioPending: audioSource?.pending === true, audioSource: audioSource?.pending ? null : audioSource };
    },
    prepare() {
      const root = models.plain?.$treenode?.root;
      const type = root?.storedValue?.fullscreenPlayer?.$treenode?.type?.properties?.syncLyrics;
      if (typeof type?.create === 'function') {
        this.syncFactory = { type, environment: root.environment, snapshot: { loadingState: 'IDLE', lines: [], currentTrackId: null, isVisible: false } };
        return true;
      }
      return this.captureSync(findModels()?.sync) || this.captureSync(models.sync) || !!this.syncFactory;
    },
    previousTrack(active=this.activePlayback(), currentId=this.metadata(active)?.id) {
      const item=this.queueItem(active, 'previous');
      const raw=item?.entity?.data?.meta,meta=metadataOf(raw);
      if(!currentId||!meta||meta.id===currentId)return null;
      return {...meta,artworkUrl:this.coverUrl(raw)};
    },
    nextTrack(active=this.activePlayback(), currentId=this.metadata(active)?.id) {
      const item=this.queueItem(active, 'next');
      const raw=item?.entity?.data?.meta,meta=metadataOf(raw);
      if(!currentId||!meta||meta.id===currentId)return null;
      return {...meta,artworkUrl:this.coverUrl(raw)};
    },
    warmNext() {
      const next = this.nextTrack();
      if (!next || this.warmJob) return;
      const cached = cache.get(next.id + ':auto');
      if (cached?.lines.length || (this.warmId === next.id && Date.now() - this.warmAt < 15000)) return;
      this.warmId = next.id; this.warmAt = Date.now();
      this.warmJob = this.read(next.id).catch(() => null).finally(() => { this.warmJob = null; });
    },
    takePrefetch(client) {
      const track = this.nextTrack(), result = track ? cache.get(track.id + ':auto') : null;
      if (!track || result?.state !== 'ready') return null;
      const signature = track.id + ':' + result.lines.length + ':' + result.plain.length;
      if (delivered.get(client) === signature) return null;
      if (delivered.size >= 8) delivered.delete(delivered.keys().next().value);
      delivered.set(client, signature); return { track, result };
    },
    async read(requestedId, plainOnly = false) {
      const id = String(requestedId || this.metadata()?.id || ''), key = id + (plainOnly ? ':plain' : ':auto');
      if (pending.has(key)) return pending.get(key);
      const job = this.load(id, plainOnly).finally(() => pending.delete(key));
      pending.set(key, job); return job;
    },
    timedLine(line) {
      const text = String(line.text || '');
      let cursor = 0;
      const words = Array.from(line.words || []).flatMap(word => {
        const token = String(word.text || '');
        const start = text.indexOf(token, cursor), seconds = Number(word.fromSec), endSeconds = Number(word.toSec);
        if (!token || start < 0 || !Number.isFinite(seconds) || seconds < 0) return [];
        cursor = start + token.length;
        return [{ seconds, start, length: token.length, ...(Number.isFinite(endSeconds) && endSeconds > seconds ? { endSeconds } : {}) }];
      });
      return { seconds: Number(line.fromSec), endSeconds: Number(line.toSec), text, ...(words.length ? { words } : {}) };
    },
    async load(requestedId, plainOnly = false) {
      const meta = this.metadata();
      const id = String(requestedId || meta?.id || '');
      if (!/^\d+$/.test(id)) return { state: 'no-track' };
      const key = id + (plainOnly ? ':plain' : ':auto');
      const cached = cache.get(key);
      if (cached && (plainOnly || cached.lines.length)) return cached;
      this.prepare();
      let lines = [], plain = '';
      const visibleSync = findModels()?.sync || models.sync;
      if (!plainOnly && String(visibleSync?.currentTrackId || '').split(':')[0] === id && visibleSync?.loadingState === 'RESOLVE')
        lines = Array.from(visibleSync.lines || []).map(l => this.timedLine(l))
          .filter(l => Number.isFinite(l.seconds) && l.seconds >= 0);
      if (!plainOnly && !lines.length && this.syncFactory) {
        const f = this.syncFactory;
        const model = f.type.create(f.snapshot, f.environment);
        await model.getData(id);
        if (model.loadingState === 'RESOLVE' && String(model.currentTrackId) === id)
          lines = Array.from(model.lines).map(l => this.timedLine(l))
            .filter(l => Number.isFinite(l.seconds) && l.seconds >= 0);
      }
      if (!lines.length && cached) return cached;
      if (!lines.length && (requestedId || meta?.hasLyrics)) {
        const original = models.plain, node = original.$treenode;
        const snapshot = { ...original.toJSON(), lyrics: null, currentTrackId: null, loadingState: 'IDLE' };
        const model = node.type.create(snapshot, node.root.environment);
        await model.getLyrics(id);
        if (model.loadingState === 'RESOLVE' && String(model.currentTrackId) === id) plain = typeof model.lyrics === 'string' ? model.lyrics : '';
      }
      const result = { state: lines.length || plain ? 'ready' : 'missing', id, lines, plain };
      // Only lyrics and track identifiers are cached; application auth stays inside Yandex Music.
      if (cache.size >= 64) cache.delete(cache.keys().next().value);
      if (result.state === 'ready') cache.set(key, result);
      return result;
    }
  };
  adapter.prepare();
  window.__islandYandex = adapter;
  return true;
})()
