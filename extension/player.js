(() => {
  if (window.__parcelPlayer) return;
  // Shrinks a picture of the download into the bottom-right corner, where Parcel lives in the tray.
  function parcelFly(rect, name, source) {
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    const box = rect || {left: innerWidth / 2 - 120, top: innerHeight / 2 - 68, width: 240, height: 136};
    let node;
    if (source && source.videoWidth) {
      node = document.createElement('canvas');
      node.width = Math.min(480, source.videoWidth);
      node.height = Math.round(node.width * source.videoHeight / source.videoWidth);
      try { node.getContext('2d').drawImage(source, 0, 0, node.width, node.height); } catch { node = null; }
    }
    if (!node) {
      node = document.createElement('div');
      node.textContent = name || 'Download';
      node.style.cssText = 'display:flex;align-items:center;justify-content:center;padding:14px;box-sizing:border-box;background:#fffcf9;color:#084859;font:600 14px Segoe UI,sans-serif;text-align:center;overflow:hidden;border:1px solid #ead7cc';
    }
    node.style.position = 'fixed';
    node.style.left = box.left + 'px';
    node.style.top = box.top + 'px';
    node.style.width = box.width + 'px';
    node.style.height = box.height + 'px';
    node.style.zIndex = '2147483647';
    node.style.pointerEvents = 'none';
    node.style.borderRadius = '10px';
    node.style.boxShadow = '0 6px 20px rgba(0,0,0,.25)';
    node.style.transformOrigin = 'center';
    (document.fullscreenElement || document.documentElement).append(node);
    const dx = innerWidth - 36 - (box.left + box.width / 2);
    const dy = innerHeight - 12 - (box.top + box.height / 2);
    const scale = Math.max(0.06, 56 / Math.max(box.width, box.height));
    node.animate([
      {transform: 'translate(0,0) scale(1)', opacity: 1},
      {transform: `translate(${dx * 0.35}px,${dy * 0.2}px) scale(${(1 + scale) / 2})`, opacity: 0.9, offset: 0.45},
      {transform: `translate(${dx}px,${dy}px) scale(${scale})`, opacity: 0}
    ], {duration: 900, easing: 'cubic-bezier(.55,0,.75,.2)', fill: 'forwards'}).onfinish = () => node.remove();
  }
  
  window.__parcelPlayer = true;
  let profileOff = false;
  try { chrome.runtime.sendMessage({op:'state'}).then(r => { profileOff = r?.off === true; }, () => {}); } catch {}
  // Magnet, eD2k, FTP and Thunder links open in Parcel instead of asking for another app (only while Chrome downloads go to Parcel).
  const PEER_LINK = /^(magnet:\?|ed2k:\/\/|s?ftp:\/\/|thunder:\/\/|flashget:\/\/|qqdl:\/\/)/i;
  let captureOn = true;
  try {
    chrome.storage.local.get('capture').then(v => { captureOn = v.capture !== false; }).catch(() => {});
    chrome.storage.onChanged.addListener((change, area) => { if (area === 'local' && change.capture) captureOn = change.capture.newValue !== false; });
  } catch {}
  document.addEventListener('click', e => {
    if (profileOff || !captureOn || e.button !== 0 || e.defaultPrevented) return;
    const a = e.composedPath().find(n => n.tagName === 'A' && n.href);
    if (!a || !PEER_LINK.test(a.href) || !alive()) return;
    e.preventDefault(); e.stopPropagation();
    chrome.runtime.sendMessage({op:'link', url:a.href}).then(r => { if (r?.ok) parcelFly(a.getBoundingClientRect(), a.textContent.trim().slice(0, 80) || 'Download'); }, () => {});
  }, true);
  window.__parcelFly = (...args) => parcelFly(...args); // lets the worker and tests reuse the effect in this isolated world
  const alive = () => { try { return !!chrome.runtime?.id; } catch { return false; } };
  let video, hideTimer, updateFrame, watchTimer = 0, shadowVideos = [], shadowScan = 0, domDirty = true, hiddenHere = false;
  const liveVideos = document.getElementsByTagName('video');
  try {
    if (document.documentElement) new MutationObserver(() => { domDirty = true; }).observe(document.documentElement, {childList: true, subtree: true});
  } catch {}
  const readHidden = list => { hiddenHere = (list || []).includes(location.hostname); if (hiddenHere) { closePanel(); hideOverlay(); hideAudioBar(); } };
  try {
    chrome.storage.local.get('hiddenSites').then(v => readHidden(v.hiddenSites)).catch(() => {});
    chrome.storage.onChanged.addListener((change, area) => { if (area === 'local' && change.hiddenSites) readHidden(change.hiddenSites.newValue); });
  } catch {}

  // Sites where yt-dlp reads the page link better than the raw stream.
  const SITES = [
    {host:/(^|\.)youtube(?:-nocookie)?\.com$|^youtu\.be$/i, page:/^\/(watch|shorts\/|embed\/|live\/)/, link:/\/(watch\?v=|shorts\/)[\w-]+/, mp3:true},
    {host:/(^|\.)tiktok\.com$/i, page:/^\/@[^/]+\/(video|photo)\/\d+/, link:/\/@[^/]+\/video\/\d+/, mp3:true},
    {host:/(^|\.)facebook\.com$|^fb\.watch$/i, page:/\/(videos|reel|watch|share\/[vr])\/|[?&]v=\d/, link:/\/(videos\/|reel\/|watch\/?\?v=|share\/[vr]\/)/},
    {host:/(^|\.)instagram\.com$/i, page:/^\/(p|reels?|tv)\/[\w-]+/, link:/\/(p|reels?|tv)\/[\w-]+/},
    {host:/(^|\.)(twitter|x)\.com$/i, page:/\/status\/\d+/, link:/\/status\/\d+/},
    {host:/(^|\.)reddit\.com$/i, page:/\/comments\/\w+/, link:/\/comments\/\w+/},
    {host:/(^|\.)threads\.(net|com)$/i, page:/\/post\/[\w-]+/, link:/\/post\/[\w-]+/},
    {host:/(^|\.)(vimeo\.com|dailymotion\.com|bilibili\.com|bilibili\.tv|twitch\.tv|streamable\.com|9gag\.com|tumblr\.com|pinterest\.[a-z.]+|linkedin\.com|rumble\.com|bitchute\.com|odysee\.com|kick\.com|ok\.ru|vk\.com|weibo\.com|douyin\.com|zingmp3\.vn|soundcloud\.com)$/i}
  ];
  const site = SITES.find(s => s.host.test(location.hostname));
  const allowMp3 = !!site?.mp3;
  const majorPlayer = element => {
    if (!element?.isConnected) return false;
    const box = element.getBoundingClientRect();
    if (box.width < 200 || box.height < 110 || box.bottom <= 0 || box.right <= 0 || box.top >= innerHeight || box.left >= innerWidth) return false;
    try { if (element.checkVisibility && !element.checkVisibility({opacityProperty: true, visibilityProperty: true, contentVisibilityAuto: true})) return false; } catch {}
    return getComputedStyle(element).visibility !== 'hidden';
  };

  const overlay = document.createElement('div');
  overlay.dataset.parcel = 'player';
  overlay.style.cssText = 'all:initial;position:fixed;z-index:2147483647;display:none';
  const shadow = overlay.attachShadow({mode:'closed'});
  const button = document.createElement('button');
  button.type = 'button';
  const label = document.createElement('span');
  const icon = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  icon.setAttribute('viewBox', '0 0 24 24');
  icon.setAttribute('width', '15');
  icon.setAttribute('height', '15');
  icon.setAttribute('aria-hidden', 'true');
  icon.style.flexShrink = '0';
  const silhouette = document.createElementNS(icon.namespaceURI, 'path');
  silhouette.setAttribute('fill', 'currentColor');
  silhouette.setAttribute('d', 'M10 2a1 1 0 0 1 1-1h2a1 1 0 0 1 1 1v8h3a.7.7 0 0 1 .53 1.16l-5 5.8a.7.7 0 0 1-1.06 0l-5-5.8A.7.7 0 0 1 7 10h3zM2 16h3v5h14v-5h3v5a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3z');
  icon.append(silhouette);
  label.textContent = 'Download';
  button.append(icon, label);
  button.title = 'Download with Parcel';
  // Same look as the Parcel window: teal primary button, white text.
  button.style.cssText = 'display:inline-flex;align-items:center;gap:6px;cursor:pointer;border:1px solid rgba(255,255,255,.22);border-radius:7px;background:#084859;color:#fff;font:600 13px Segoe UI,sans-serif;padding:7px 12px;box-shadow:0 2px 10px rgba(0,0,0,.28)';
  button.onpointerenter = () => button.style.background = '#0e596c';
  button.onpointerleave = () => button.style.background = '#084859';
  const panel = document.createElement('div');
  panel.hidden = true;
  panel.style.cssText = 'position:absolute;right:0;top:calc(100% + 5px);min-width:210px;max-width:300px;max-height:min(430px,calc(100vh - 80px));overflow:auto;background:#fff;color:#192825;border:1px solid #e0d9d1;border-radius:8px;box-shadow:0 6px 18px rgba(0,0,0,.18);padding:5px;font:13px Segoe UI,sans-serif';
  shadow.append(button, panel);
  let generation = 0;
  const cache = new Map();
  const inFlight = new Map();
  let lastPrefetch = '', prefetchAt = 0;
  const MP3_TIERS = [320, 192, 128, 64];

  function fmtBytes(n) {
    if (!(n > 0)) return '';
    if (n < 1048576) return Math.max(1, Math.round(n / 1024)) + ' KB';
    if (n < 1073741824) return (n / 1048576).toFixed(1) + ' MB';
    return (n / 1073741824).toFixed(2) + ' GB';
  }
  function formatInfo(url, kind) {
    const key = kind + url;
    const hit = cache.get(key);
    if (hit && Date.now() - hit.at < 300000) return Promise.resolve(hit);
    if (inFlight.has(key)) return inFlight.get(key);
    const work = ask({op:'formats', url, kind}).then(r => {
      const info = {heights: r.heights || [], sizes: r.sizes || {}, duration: Number(r.duration) || 0, at: Date.now()};
      if (info.heights.length) cache.set(key, info);
      return info;
    }).finally(() => inFlight.delete(key));
    inFlight.set(key, work);
    return work;
  }
  function prefetchVideo(el) {
    if (!el) return;
    const key = (el.currentSrc || el.src || '') + '|' + location.href;
    if (key === lastPrefetch && Date.now() - prefetchAt < 15000) return;
    lastPrefetch = key; prefetchAt = Date.now();
    sources(el).then(found => {
      if (!found.missing && !found.file && !(found.streams || []).length && found.page?.url) {
        formatInfo(found.page.url, 'page').catch(() => {});
      }
    }).catch(() => {});
  }

  function stopWatch() { if (watchTimer) { clearInterval(watchTimer); watchTimer = 0; } }
  function hideOverlay() { overlay.style.display = 'none'; if (panel.hidden) stopWatch(); }
  function teardown() { stopWatch(); overlay.remove(); audioBar?.remove(); document.removeEventListener('pointermove', onMove, {passive:true}); }
  function closePanel() {
    generation++;
    panel.hidden = true;
    button.setAttribute('aria-expanded', 'false');
    if (overlay.style.display === 'none') stopWatch();
  }
  button.setAttribute('aria-expanded', 'false');
  document.addEventListener('pointerdown', e => { if (e.target !== overlay && !panel.hidden) { closePanel(); hide(); } }, true);
  shadow.addEventListener('keydown', e => { if (e.key === 'Escape') { closePanel(); button.focus(); } });
  function note(text) {
    const item = document.createElement('div');
    item.style.cssText = 'padding:7px 9px;overflow-wrap:anywhere;line-height:1.35';
    item.textContent = text;
    panel.replaceChildren(item);
  }
  function divider() {
    const line = document.createElement('div');
    line.style.cssText = 'border-top:1px solid #ece6df;margin:4px 4px 2px';
    panel.append(line);
  }
  function heading(text) {
    const item = document.createElement('div');
    item.style.cssText = 'padding:6px 9px 3px;color:#535e59;font-size:11px;font-weight:600;text-transform:uppercase;letter-spacing:.04em';
    item.textContent = text;
    panel.append(item);
  }
  function choice(text, action, hint) {
    const item = document.createElement('button');
    item.type = 'button';
    item.style.cssText = 'display:flex;justify-content:space-between;gap:12px;width:100%;background:transparent;color:inherit;border:0;text-align:left;border-radius:6px;padding:7px 9px;cursor:pointer;font:inherit';
    const main = document.createElement('span');
    main.textContent = text;
    item.append(main);
    if (hint) {
      const side = document.createElement('span');
      side.style.color = '#535e59';
      side.textContent = hint;
      item.append(side);
    }
    item.onpointerenter = () => item.style.background = '#e3efed';
    item.onpointerleave = () => item.style.background = 'transparent';
    item.onclick = e => { if (e.isTrusted) action(); };
    panel.append(item);
  }
  function message(error) {
    const text = String(error?.message || error || '');
    if (/context invalidated|Receiving end does not exist/i.test(text)) return 'Parcel was updated. Refresh this page.';
    if (/native messaging host|not found|Specified native/i.test(text)) return 'Parcel is not connected. Open Parcel, then Settings > Connect to Chrome.';
    return text || 'Parcel unavailable.';
  }
  async function ask(request) {
    if (!alive()) throw new Error('context invalidated');
    const reply = await chrome.runtime.sendMessage(request);
    if (!reply?.ok) throw new Error(reply?.error || 'Parcel unavailable.');
    return reply;
  }

  // Finds the permalink of the post that holds this video (feeds show many videos on one page).
  function permalink(element) {
    if (!site?.page) return null;
    if (site.page.test(location.pathname + location.search)) return location.href;
    let node = element;
    for (let depth = 0; node && depth < 18; depth++, node = node.parentElement || node.getRootNode()?.host) {
      if (!node.querySelectorAll) continue;
      const links = [...new Set([...node.querySelectorAll('a[href]')].map(a => a.href).filter(h => {
        try { const u = new URL(h); return site.host.test(u.hostname) && site.link.test(u.pathname + u.search); } catch { return false; }
      }))];
      if (links.length === 1) return links[0];
      if (links.length > 1) return null;
    }
    return null;
  }
  // Streams seen in this frame, best match for this player first (its length is the strongest hint).
  // self = what Chrome saw for the player's own address, even a variant playlist hidden under its master.
  async function seenStreams(element, src = '') {
    try {
      const reply = await ask({op:'streams', src, duration: Number.isFinite(element.duration) ? element.duration : 0});
      return {items: reply.items || [], self: reply.self || null};
    } catch (e) { if (/invalidated/i.test(e.message)) throw e; return {items: [], self: null}; }
  }
  async function sources(element) {
    const media = element.currentSrc || element.src || '';
    const direct = /^https?:\/\//i.test(media);
    if (site) {
      if (!site.page) return {page: {url: location.href}};
      const link = permalink(element);
      if (link) return {page: {url: link}};
      // No post link in a feed: the player's own address first; otherwise only streams loaded in this same frame
      // whose length matches. Streams from other frames or of another length may belong to an earlier post.
      const {items, self} = await seenStreams(element, direct ? media : '');
      if (self) return self.kind === 'file' ? {file: {url: self.url, size: self.size || 0}} : {streams: [self], page: {url: location.href}};
      if (direct && !/\.(m3u8|mpd)([?#]|$)/i.test(media)) return {file: {url: media}};
      // The player's own playlist address, even before Parcel saw it load.
      if (direct) return {streams: [{url: media, kind: /\.mpd/i.test(media) ? 'dash' : 'hls'}], page: {url: location.href}};
      const streams = items.filter(s => s.own && s.match);
      return streams.length ? {streams, page: {url: location.href}} : {missing: true};
    }
    const {items, self} = await seenStreams(element, direct ? media : '');
    if (direct && !/\.(m3u8|mpd)([?#]|$)/i.test(media)) {
      // An address without an extension may still be a playlist; trust the type Chrome saw for it.
      if (!self || self.kind === 'file') return {file: {url: media}};
      return {streams: [self, ...items.filter(s => s.url !== media)], page: {url: location.href}};
    }
    let streams = items;
    if (direct) {
      const seen = self || {url: media, kind: /\.mpd/i.test(media) ? 'dash' : 'hls'};
      streams = [seen, ...streams.filter(s => s.url !== media)];
    }
    return {streams, page: {url: location.href}};
  }

  // A shadow root's elementsFromPoint also lists hosts outside it, so nested web components point back at each other:
  // remember every root already searched (Nexus Mods looped forever here).
  function videoInRoot(root, x, y, seen = new Set()) {
    seen.add(root);
    for (const element of root.elementsFromPoint(x, y)) {
      if (element instanceof HTMLVideoElement) return element;
      if (element.shadowRoot && !seen.has(element.shadowRoot) && seen.size < 50) {
        const inner = videoInRoot(element.shadowRoot, x, y, seen);
        if (inner) return inner;
      }
    }
    return null;
  }
  function scanShadows() {
    if (!domDirty || Date.now() - shadowScan < 3000) return;
    domDirty = false;
    shadowScan = Date.now();
    (window.requestIdleCallback || setTimeout)(() => {
      const found = [];
      const walk = root => {
        for (const element of root.querySelectorAll('*')) if (element.shadowRoot) {
          found.push(...element.shadowRoot.querySelectorAll('video'));
          walk(element.shadowRoot);
        }
      };
      try { walk(document); } catch {}
      shadowVideos = found;
    });
  }
  function allVideos() {
    scanShadows();
    return [...liveVideos, ...shadowVideos];
  }
  const up = node => node.parentElement || node.getRootNode?.()?.host || null;
  const holds = (outer, inner) => { for (let n = inner; n; n = up(n)) if (n === outer) return true; return false; };
  // The element actually painted at a point (through shadow roots), ignoring Parcel's own button.
  function topAt(x, y) {
    let element = document.elementsFromPoint(x, y).find(e => e !== overlay);
    for (let i = 0; element?.shadowRoot && i < 10; i++) {
      const inner = element.shadowRoot.elementFromPoint(x, y);
      if (!inner || inner === element) break;
      element = inner;
    }
    return element || null;
  }
  // True when the painted element is part of this video's player, not a header, dialog or panel laid over it.
  function belongs(v, element) {
    if (!element) return false;
    if (element === v) return true;
    let common = element;
    for (; common && !holds(common, v); common = up(common)) {
      const cs = getComputedStyle(common);
      if (cs.position === 'fixed' || cs.position === 'sticky') return false;
      if (common.tagName === 'DIALOG' || common.getAttribute?.('role') === 'dialog' || common.getAttribute?.('aria-modal') === 'true') return false;
    }
    if (!common || common === document.body || common === document.documentElement) return false;
    const player = [];
    // Vertical reel players (YouTube Shorts, Reels) wrap <video> 6-9 levels deep under the card + overlay container.
    for (let n = up(v); n && player.length < 10 && n !== document.body && n !== document.documentElement; n = up(n)) player.push(n);
    if (common === element) return true;
    if (!player.includes(common)) return false;
    // Controls live inside the player box; a page dialog that spills outside the player box does not.
    const e = element.getBoundingClientRect();
    if ([v, ...player.slice(0, 5)].some(n => {
      const b = n.getBoundingClientRect();
      return e.left >= b.left - 12 && e.right <= b.right + 12 && e.top >= b.top - 12 && e.bottom <= b.bottom + 12;
    })) return true;
    const es = getComputedStyle(element);
    return es.backgroundColor === 'rgba(0, 0, 0, 0)' && es.backgroundImage === 'none' && common.getElementsByTagName?.('video')?.length === 1;
  }
  // The window and every scroll box around the video cut off what can be seen.
  function clipBox(v) {
    let top = 0, right = innerWidth, bottom = innerHeight, left = 0;
    for (let n = up(v); n && n !== document.documentElement && n !== document.body; n = up(n)) {
      const s = getComputedStyle(n);
      if (s.overflowX !== 'visible' || s.overflowY !== 'visible') {
        const c = n.getBoundingClientRect();
        top = Math.max(top, c.top); right = Math.min(right, c.right); bottom = Math.min(bottom, c.bottom); left = Math.max(left, c.left);
      }
      if (s.position === 'fixed') break;
    }
    return {top, right, bottom, left};
  }
  // The button is pinned to the video's top-right corner and steps down below top-right player pills (like Shorts' CC/menu).
  let size = {w: 112, h: 32};
  function probeSpot(v, r, c, offsetY) {
    const top = r.top + offsetY, right = r.right - 10, left = right - size.w, bottom = top + size.h;
    if (left < Math.max(c.left, r.left) || top < c.top || right > c.right || bottom > Math.min(c.bottom, r.bottom)) return null;
    const seen = new Map();
    let hitsControl = false;
    for (let y = top + 2; y <= bottom - 2; y += Math.max(4, (size.h - 4) / 3)) {
      for (let x = left + 2; x <= right - 2 + 0.5; x += 6) {
        const element = topAt(Math.min(x, right - 2), y);
        if (!seen.has(element)) seen.set(element, belongs(v, element));
        if (!seen.get(element)) return null;
        if (!hitsControl && element && element !== v && element.closest?.('button,[role="button"],a[href],yt-icon-button,ytd-menu-renderer')) hitsControl = true;
      }
    }
    return {top, left, right, bottom, hitsControl};
  }
  function spot(v) {
    const r = v.getBoundingClientRect(), c = clipBox(v);
    const primary = probeSpot(v, r, c, 10);
    if (primary && !primary.hitsControl) return primary;
    const below = probeSpot(v, r, c, 56);
    if (below && !below.hitsControl) return below;
    return primary || below;
  }
  function videoAt(x, y) {
    if (!liveVideos.length && !shadowVideos.length) { scanShadows(); return null; }
    const top = topAt(x, y);
    const hit = videoInRoot(document, x, y);
    if (hit && majorPlayer(hit) && belongs(hit, top)) return hit;
    // Player controls often cover the video and catch the pointer.
    return allVideos().find(v => {
      if (!majorPlayer(v)) return false;
      const b = v.getBoundingClientRect();
      return x >= b.left && x <= b.right && y >= b.top && y <= b.bottom && belongs(v, top);
    });
  }

  function position() {
    if (overlay.style.display === 'none') return;
    const parent = document.fullscreenElement || document.documentElement;
    if (overlay.parentNode !== parent && parent !== video) parent.append(overlay);
    if (button.offsetWidth) size = {w: button.offsetWidth, h: button.offsetHeight};
    const place = video?.isConnected && majorPlayer(video) && spot(video);
    if (!place) { closePanel(); hideOverlay(); return; }
    overlay.style.top = place.top + 'px';
    overlay.style.left = place.left + 'px';
  }
  function hide(delay = 250) {
    clearTimeout(hideTimer);
    hideTimer = setTimeout(() => {
      if (panel.hidden && !overlay.matches(':hover') && !overlay.matches(':focus-within')) hideOverlay();
    }, delay);
  }
  // While the button is up, drop it as soon as its video disappears, hides or scrolls away (single-page sites swap videos).
  let opened = null; // the video, its address and the page when the quality menu opened
  function startWatch() {
    if (watchTimer) return;
    watchTimer = setInterval(() => {
      // The page switched to another video (or another page) while the menu was open: close it, so a choice
      // never downloads the previous video.
      if (!panel.hidden && opened && (!opened.video.isConnected || opened.video.currentSrc !== opened.src || location.href !== opened.page)) {
        closePanel(); hideOverlay(); return;
      }
      if (overlay.style.display === 'none' && panel.hidden) { stopWatch(); return; }
      if (overlay.style.display === 'none' || !panel.hidden) return;
      if (!majorPlayer(video)) { hideOverlay(); return; }
      position();
    }, 400);
  }
  document.addEventListener('visibilitychange', () => { if (document.hidden) { closePanel(); hideOverlay(); } });
  document.documentElement.addEventListener('pointerleave', () => hide(0));
  function onMove(e) {
    if (updateFrame) return;
    if (!liveVideos.length && !shadowVideos.length && !domDirty) return;
    const x = e.clientX, y = e.clientY;
    updateFrame = requestAnimationFrame(() => {
      updateFrame = 0;
      if (!alive()) { teardown(); return; }
      if (hiddenHere || profileOff) return;
      if (!panel.hidden || overlay.matches(':hover') || overlay.matches(':focus-within')) return;
      let found = videoAt(x, y);
      // Show only when the pointer is in the top-right corner of the player, where the button sits.
      if (found) {
        const b = found.getBoundingClientRect();
        const place = x >= Math.min(b.right, innerWidth) - 185 && y <= b.top + 125 && spot(found);
        if (!place || !(x >= place.left - 45 && x <= place.right + 18 && y >= Math.min(b.top, place.top - 18) && y <= place.bottom + 24)) found = null;
      }
      if (found) {
        video = found;
        clearTimeout(hideTimer);
        const wasHidden = overlay.style.display === 'none';
        overlay.style.display = 'block';
        startWatch();
        position();
        if (wasHidden && overlay.style.display !== 'none') prefetchVideo(found);
      } else hide();
    });
  }
  document.addEventListener('pointermove', onMove, {passive:true});
  overlay.addEventListener('pointerleave', () => hide());
  let scrollFrame = 0;
  addEventListener('scroll', () => { if (!scrollFrame && overlay.style.display !== 'none') scrollFrame = requestAnimationFrame(() => { scrollFrame = 0; position(); }); }, true);
  addEventListener('resize', position);
  document.addEventListener('fullscreenchange', position);

  const title = () => window.top === window ? document.title : '';
  button.addEventListener('click', async e => {
    if (!e.isTrusted || !video) return;
    if (!panel.hidden) { closePanel(); return; }
    panel.hidden = false;
    button.setAttribute('aria-expanded', 'true');
    const ticket = ++generation;
    const target = video;
    opened = {video: target, src: target.currentSrc, page: location.href};
    async function download(request) {
      note('Adding to queue…');
      try {
        await ask({op:'video', title: title(), ...request});
        if (ticket !== generation) return;
        note('Added to Parcel');
        const r = target.getBoundingClientRect();
        parcelFly({left: r.left, top: r.top, width: r.width, height: r.height}, document.title, target);
        setTimeout(() => { if (ticket === generation) { closePanel(); hide(); } }, 1400);
      } catch (error) { if (ticket === generation) note(message(error)); }
    }
    function appendMp3Section(url, kind, durSeconds) {
      if (!allowMp3) return;
      const d = durSeconds > 0 ? durSeconds : (Number.isFinite(target.duration) && target.duration > 0 ? target.duration : 0);
      divider();
      heading('MP3');
      for (const kbps of MP3_TIERS) {
        const est = d > 0 ? fmtBytes(Math.round((kbps * 1000 / 8) * d)) : 'MP3';
        choice(kbps + ' kbps', () => download({url, height: 0, kind, resolve: true, audio: true, bitrate: kbps}), est);
      }
    }
    note('Looking for the video…');
    try {
      const found = await sources(target);
      if (ticket !== generation) return;
      if (found.missing) {
        note('Could not tell which post this video belongs to. Open the post itself for the best result.');
        choice('Try this page link', () => showPage(location.href));
        return;
      }
      if (found.file) {
        panel.replaceChildren();
        if (allowMp3) heading('MP4');
        choice(target.videoHeight ? target.videoHeight + 'p' : 'Download', () => download({url: found.file.url, resolve: false, kind: 'stream'}), fmtBytes(found.file.size) || 'MP4');
        appendMp3Section(found.file.url, 'stream', 0);
        return;
      }
      const streams = found.streams || [];
      if (streams.length) {
        panel.replaceChildren();
        if (allowMp3 && streams.length === 1) heading('MP4');
        for (const [index, s] of streams.slice(0, 6).entries()) {
          const type = s.kind === 'dash' ? 'DASH' : s.kind === 'file' ? 'File' : 'HLS';
          if (streams.length > 1) heading(type + ' ' + (index + 1) + (s.duration ? ' · ' + Math.floor(s.duration / 60) + ':' + String(s.duration % 60).padStart(2, '0') : ''));
          if (s.heights?.length) for (const h of s.heights) choice(h + 'p', () => download({url: s.url, height: h, kind: 'stream', resolve: s.kind !== 'file'}), allowMp3 ? '' : type);
          else choice('Best quality', () => download({url: s.url, kind: 'stream', resolve: s.kind !== 'file'}), allowMp3 ? '' : type);
        }
        appendMp3Section(streams[0].url, 'stream', streams[0].duration || 0);
        divider();
        heading('Other');
        choice('Find with page link', () => showPage(found.page.url));
        return;
      }
      await showPage(found.page.url);
    } catch (error) { if (ticket === generation) note(message(error)); }

    async function showPage(url) {
      const hit = cache.get('page' + url);
      if (!hit || Date.now() - hit.at >= 300000) {
        panel.replaceChildren();
        if (allowMp3) heading('MP4');
        choice('Best quality', () => download({url, height: 0, kind: 'page'}), 'Auto');
        for (const q of [1080, 720, 480]) choice('Up to ' + q + 'p', () => download({url, height: q, kind: 'page'}));
        appendMp3Section(url, 'page', 0);
        const status = document.createElement('div');
        status.style.cssText = 'padding:6px 9px 4px;color:#535e59;font-size:11px;border-top:1px solid #ece6df;margin-top:3px';
        status.textContent = 'Checking exact resolutions…';
        panel.append(status);
      }
      try {
        const info = await formatInfo(url, 'page');
        if (ticket !== generation) return;
        const heights = info.heights || [];
        panel.replaceChildren();
        if (!heights.length) {
          if (allowMp3) {
            appendMp3Section(url, 'page', info.duration || 0);
            return;
          }
          note('No downloadable video found yet. Play the video for a few seconds, then try again.');
          return;
        }
        if (allowMp3) heading('MP4');
        for (const h of heights) {
          const sz = fmtBytes(info.sizes?.[h]);
          choice(h + 'p', () => download({url, height: h, kind: 'page'}), sz);
        }
        appendMp3Section(url, 'page', info.duration || 0);
      } catch (error) {
        if (ticket !== generation) return;
        panel.replaceChildren();
        note(/Play the video|No downloadable/i.test(error.message) ? 'No downloadable video found yet. Play the video for a few seconds, then try again.' : message(error));
      }
    }
  });

  // ---- Floating Audio / MP3 Pill (for music & BGM sites like Tunetank using detached new Audio()) ----
  let audioBar = null, audioBtnLabel = null, currentAudio = null;
  const dismissedAudio = new Set();
  function hideAudioBar() { if (audioBar) audioBar.style.display = 'none'; }

  function detectTrackTitle(entry) {
    if (entry?.name) return entry.name.replace(/\.[a-z0-9]{2,5}$/i, '');
    try {
      const metaTitle = navigator.mediaSession?.metadata?.title?.trim();
      const metaArtist = navigator.mediaSession?.metadata?.artist?.trim();
      if (metaTitle) return metaArtist && !metaTitle.includes(metaArtist) ? `${metaTitle} - ${metaArtist}` : metaTitle;
    } catch {}
    // Check bottom sticky player bar for a track link (common on Tunetank, Uppbeat, Epidemic, etc.)
    try {
      for (const a of document.querySelectorAll('a[href*="/track/"], a[href*="/song/"], a[href*="/audio/"]')) {
        const r = a.getBoundingClientRect();
        const t = a.textContent.trim();
        if (t && t.length <= 90 && r.height > 0 && r.top >= innerHeight - 140) return t;
      }
    } catch {}
    if (/\/(track|song|music|sound|sfx|audio)\b/i.test(location.pathname)) {
      const h1 = document.querySelector('h1')?.textContent?.trim();
      if (h1 && h1.length <= 100) return h1;
    }
    return document.title || 'Audio';
  }

  function audioBottomOffset() {
    let lift = 18;
    try {
      for (const x of [Math.max(20, innerWidth - 90), Math.round(innerWidth / 2)]) {
        for (const el of document.elementsFromPoint(x, Math.max(10, innerHeight - 24))) {
          if (el === audioBar || el === overlay) continue;
          for (let n = el; n && n !== document.body && n !== document.documentElement; n = up(n)) {
            const s = getComputedStyle(n);
            if (s.position === 'fixed' || s.position === 'sticky') {
              const r = n.getBoundingClientRect();
              if (r.height > 0 && r.height <= 150 && r.bottom >= innerHeight - 10 && r.top > innerHeight - 170) {
                lift = Math.max(lift, Math.round(innerHeight - r.top) + 12);
              }
              break;
            }
          }
        }
      }
    } catch {}
    return lift;
  }

  function showAudioBar(entry) {
    if (window !== window.top || hiddenHere || profileOff || !entry?.url) return;
    if (allowMp3) return;
    if (dismissedAudio.has(entry.url)) return;
    currentAudio = entry;
    if (!audioBar) {
      audioBar = document.createElement('div');
      audioBar.dataset.parcel = 'audio';
      audioBar.style.cssText = 'all:initial;position:fixed;right:18px;bottom:18px;z-index:2147483646;display:none';
      const sh = audioBar.attachShadow({mode: 'closed'});
      const box = document.createElement('div');
      box.style.cssText = 'display:inline-flex;align-items:center;background:#084859;color:#fff;border:1px solid rgba(255,255,255,.22);border-radius:9px;box-shadow:0 4px 14px rgba(0,0,0,.28);font:600 13px Segoe UI,sans-serif;overflow:hidden';
      const dl = document.createElement('button');
      dl.type = 'button';
      dl.style.cssText = 'display:inline-flex;align-items:center;gap:7px;background:transparent;color:#fff;border:0;padding:8px 12px;cursor:pointer;font:inherit;max-width:300px';
      dl.onpointerenter = () => dl.style.background = '#0e596c';
      dl.onpointerleave = () => dl.style.background = 'transparent';
      const noteSvg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      noteSvg.setAttribute('viewBox', '0 0 24 24');
      noteSvg.setAttribute('width', '15');
      noteSvg.setAttribute('height', '15');
      noteSvg.style.flexShrink = '0';
      const p = document.createElementNS(noteSvg.namespaceURI, 'path');
      p.setAttribute('fill', 'currentColor');
      p.setAttribute('d', 'M12 3v10.55A4 4 0 1 0 14 17V7h4V3h-6z');
      noteSvg.append(p);
      audioBtnLabel = document.createElement('span');
      audioBtnLabel.style.cssText = 'overflow:hidden;text-overflow:ellipsis;white-space:nowrap';
      dl.append(noteSvg, audioBtnLabel);
      const close = document.createElement('button');
      close.type = 'button';
      close.textContent = '×';
      close.title = 'Dismiss';
      close.style.cssText = 'background:transparent;color:rgba(255,255,255,.8);border:0;border-left:1px solid rgba(255,255,255,.16);padding:8px 10px;cursor:pointer;font:600 15px/1 Segoe UI,sans-serif';
      close.onpointerenter = () => { close.style.background = '#0e596c'; close.style.color = '#fff'; };
      close.onpointerleave = () => { close.style.background = 'transparent'; close.style.color = 'rgba(255,255,255,.8)'; };
      close.onclick = e => {
        if (!e.isTrusted) return;
        if (currentAudio?.url) dismissedAudio.add(currentAudio.url);
        hideAudioBar();
      };
      dl.onclick = async e => {
        if (!e.isTrusted || !currentAudio) return;
        const targetEntry = currentAudio;
        const track = detectTrackTitle(targetEntry);
        const fmt = (targetEntry.ext || 'mp3').toUpperCase();
        audioBtnLabel.textContent = 'Adding ' + fmt + '…';
        try {
          await ask({op: 'video', url: targetEntry.url, title: track, kind: 'stream', resolve: false, ext: targetEntry.ext || 'mp3', audio: true});
          audioBtnLabel.textContent = 'Added to Parcel';
          parcelFly(audioBar.getBoundingClientRect(), track + '.' + (targetEntry.ext || 'mp3'));
          dismissedAudio.add(targetEntry.url);
          setTimeout(() => { if (currentAudio?.url === targetEntry.url) hideAudioBar(); }, 1200);
        } catch (err) {
          audioBtnLabel.textContent = message(err);
        }
      };
      box.append(dl, close);
      sh.append(box);
      document.documentElement.append(audioBar);
    }
    const fmt = (entry.ext || 'mp3').toUpperCase();
    const track = detectTrackTitle(entry);
    const mb = entry.size >= 1048576 ? ' · ' + (entry.size / 1048576).toFixed(1) + ' MB' : entry.size >= 10240 ? ' · ' + Math.round(entry.size / 1024) + ' KB' : '';
    audioBtnLabel.textContent = `Download ${fmt} · ${track}${mb}`;
    audioBar.title = `${track}.${entry.ext || 'mp3'}`;
    audioBar.style.bottom = audioBottomOffset() + 'px';
    if (!audioBar.isConnected) document.documentElement.append(audioBar);
    audioBar.style.display = 'block';
  }

  if (window === window.top) {
    try {
      chrome.runtime.onMessage.addListener(msg => {
        if (msg?.op === 'audio' && msg.entry) showAudioBar(msg.entry);
      });
    } catch {}
  }
})();
