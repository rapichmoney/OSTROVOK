(() => {
  if (window.__islandClips?.version === 2) return true;
  const cache = new Map(), pending = new Map();
  const validStream = value => {
    try { const u = new URL(value); return u.protocol === 'https:' && !u.port && !u.username && !u.password && (u.hostname === 'strm.yandex.ru' || u.hostname.endsWith('.strm.yandex.net')) && u.pathname.endsWith('.m3u8'); }
    catch { return false; }
  };
  window.__islandClips = {
    version: 2,
    async read(trackId) {
      const a = window.__islandYandex;
      if (!/^\d+$/.test(trackId) || !a?.refresh() || a.metadata()?.id !== trackId) return null;
      const clipId = Array.from(a.models.state.entityMeta?.clipIds || []).map(String).find(id => /^\d+$/.test(id));
      if (!clipId) return null;
      const key = trackId + ':' + clipId, cached = cache.get(key);
      if (cached && Date.now() - cached.at < 300000) return cached.value;
      if (pending.has(key)) return pending.get(key);
      const job = (async () => {
        const environment = a.models.plain.$treenode.root.environment;
        const clips = await environment.clipsResource.getClip({ clipIds: [Number(clipId)] });
        const clip = Array.isArray(clips) && clips.find(c => String(c.clipId) === clipId && Array.from(c.trackIds || []).some(id => String(id) === trackId));
        if (!clip || !/^\d+$/.test(String(clip.playerId))) return null;
        const url = 'https://frontend.vh.yandex.ru/player/' + clip.playerId + '.json?service=ya-music&from=ya-music&hidden=*';
        const reply = await fetch(url, { credentials: 'include', signal: AbortSignal.timeout(12000) });
        if (!reply.ok) return null;
        const data = await reply.json();
        if (data.error || data.content?.blacked) return null;
        const stream = (data.content?.streams || []).map(s => s.url).find(validStream);
        const duration = Number(data.content?.duration || clip.duration);
        if (!stream || !Number.isFinite(duration) || duration <= 0 || duration > 14400) return null;
        const value = { trackId, clipId, title: String(clip.title || ''), duration, stream };
        if (cache.size >= 24) cache.delete(cache.keys().next().value);
        cache.set(key, { at: Date.now(), value });
        return value;
      })().finally(() => pending.delete(key));
      pending.set(key, job); return job;
    }
  };
  return true;
})()
