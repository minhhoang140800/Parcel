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
  window.__parcelFly = (...args) => parcelFly(...args); // lets the worker and tests reuse the effect in this isolated world
  const alive = () => { try { return !!chrome.runtime?.id; } catch { return false; } };
  let video, hideTimer, updateFrame, shadowVideos = [], shadowScan = 0, hiddenHere = false;
  const readHidden = list => { hiddenHere = (list || []).includes(location.hostname); if (hiddenHere) { closePanel(); overlay.style.display = 'none'; } };
  try {
    chrome.storage.local.get('hiddenSites').then(v => readHidden(v.hiddenSites)).catch(() => {});
    chrome.storage.onChanged.addListener((change, area) => { if (area === 'local' && change.hiddenSites) readHidden(change.hiddenSites.newValue); });
  } catch {}

  // Sites where yt-dlp reads the page link better than the raw stream.
  const SITES = [
    {host:/(^|\.)youtube(?:-nocookie)?\.com$|^youtu\.be$/i, page:/^\/(watch|shorts\/|embed\/|live\/)/, link:/\/(watch\?v=|shorts\/)[\w-]+/},
    {host:/(^|\.)tiktok\.com$/i, page:/^\/@[^/]+\/(video|photo)\/\d+/, link:/\/@[^/]+\/video\/\d+/},
    {host:/(^|\.)facebook\.com$|^fb\.watch$/i, page:/\/(videos|reel|watch|share\/[vr])\/|[?&]v=\d/, link:/\/(videos\/|reel\/|watch\/?\?v=|share\/[vr]\/)/},
    {host:/(^|\.)instagram\.com$/i, page:/^\/(p|reels?|tv)\/[\w-]+/, link:/\/(p|reels?|tv)\/[\w-]+/},
    {host:/(^|\.)(twitter|x)\.com$/i, page:/\/status\/\d+/, link:/\/status\/\d+/},
    {host:/(^|\.)reddit\.com$/i, page:/\/comments\/\w+/, link:/\/comments\/\w+/},
    {host:/(^|\.)threads\.(net|com)$/i, page:/\/post\/[\w-]+/, link:/\/post\/[\w-]+/},
    {host:/(^|\.)(vimeo\.com|dailymotion\.com|bilibili\.com|bilibili\.tv|twitch\.tv|streamable\.com|9gag\.com|tumblr\.com|pinterest\.[a-z.]+|linkedin\.com|rumble\.com|bitchute\.com|odysee\.com|kick\.com|ok\.ru|vk\.com|weibo\.com|douyin\.com|zingmp3\.vn|soundcloud\.com)$/i}
  ];
  const site = SITES.find(s => s.host.test(location.hostname));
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
  panel.style.cssText = 'position:absolute;right:0;top:calc(100% + 5px);min-width:190px;max-width:300px;max-height:300px;overflow:auto;background:#fff;color:#192825;border:1px solid #e0d9d1;border-radius:8px;box-shadow:0 6px 18px rgba(0,0,0,.18);padding:5px;font:13px Segoe UI,sans-serif';
  shadow.append(button, panel);
  let generation = 0;
  const cache = new Map();

  function teardown() { overlay.remove(); document.removeEventListener('pointermove', onMove, {passive:true}); }
  function closePanel() {
    generation++;
    panel.hidden = true;
    button.setAttribute('aria-expanded', 'false');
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
  async function sources(element) {
    const media = element.currentSrc || element.src || '';
    if (site) {
      if (!site.page) return {page: {url: location.href}};
      const link = permalink(element);
      return link ? {page: {url: link}} : {missing: true};
    }
    if (/^https?:\/\//i.test(media) && !/\.(m3u8|mpd)([?#]|$)/i.test(media)) return {file: {url: media}};
    let streams = [];
    try { streams = (await ask({op:'streams'})).items || []; } catch (e) { if (/invalidated/i.test(e.message)) throw e; }
    if (/^https?:\/\//i.test(media)) streams = [{url: media, kind: /\.mpd/i.test(media) ? 'dash' : 'hls'}, ...streams.filter(s => s.url !== media)];
    return {streams, page: {url: location.href}};
  }

  function videoInRoot(root, x, y) {
    for (const element of root.elementsFromPoint(x, y)) {
      if (element instanceof HTMLVideoElement) return element;
      if (element.shadowRoot && element.shadowRoot !== root) {
        const inner = videoInRoot(element.shadowRoot, x, y);
        if (inner) return inner;
      }
    }
    return null;
  }
  function scanShadows() {
    if (Date.now() - shadowScan < 3000) return;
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
    return [...document.querySelectorAll('video'), ...shadowVideos];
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
      const place = getComputedStyle(common).position;
      if (place === 'fixed' || place === 'sticky') return false;
    }
    if (!common) return false;
    let depth = 0;
    for (let n = up(v); n && n !== common && depth <= 5; n = up(n)) depth++;
    return depth < 5;
  }
  // The part of the video people can see: inside the window and scroll boxes, below anything covering its top.
  function visibleBox(v) {
    const r = v.getBoundingClientRect();
    let top = Math.max(r.top, 0), right = Math.min(r.right, innerWidth), bottom = Math.min(r.bottom, innerHeight), left = Math.max(r.left, 0);
    for (let n = up(v); n && n !== document.documentElement && n !== document.body; n = up(n)) {
      const s = getComputedStyle(n);
      if (s.overflowX !== 'visible' || s.overflowY !== 'visible') {
        const c = n.getBoundingClientRect();
        top = Math.max(top, c.top); right = Math.min(right, c.right); bottom = Math.min(bottom, c.bottom); left = Math.max(left, c.left);
      }
      if (s.position === 'fixed') break;
    }
    if (right - left < 120) return null;
    const x = right - 14;
    for (let y = top + 2; y < bottom - 30; y += 8) if (belongs(v, topAt(x, y))) return {top: y - 2, right, bottom};
    return null;
  }
  function videoAt(x, y) {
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
    const box = video?.isConnected && majorPlayer(video) && visibleBox(video);
    if (!box) { closePanel(); overlay.style.display = 'none'; return; }
    const parent = document.fullscreenElement || document.documentElement;
    if (overlay.parentNode !== parent && parent !== video) parent.append(overlay);
    overlay.style.top = Math.max(4, box.top + 10) + 'px';
    overlay.style.left = Math.max(4, box.right - 10 - overlay.offsetWidth) + 'px';
  }
  function hide(delay = 250) {
    clearTimeout(hideTimer);
    hideTimer = setTimeout(() => {
      if (panel.hidden && !overlay.matches(':hover') && !overlay.matches(':focus-within')) overlay.style.display = 'none';
    }, delay);
  }
  // While the button is up, drop it as soon as its video disappears, hides or scrolls away (single-page sites swap videos).
  setInterval(() => {
    if (overlay.style.display === 'none' || !panel.hidden) return;
    if (!majorPlayer(video)) { overlay.style.display = 'none'; return; }
    position();
  }, 400);
  document.addEventListener('visibilitychange', () => { if (document.hidden) { closePanel(); overlay.style.display = 'none'; } });
  document.documentElement.addEventListener('pointerleave', () => hide(0));
  function onMove(e) {
    if (updateFrame) return;
    const x = e.clientX, y = e.clientY;
    updateFrame = requestAnimationFrame(() => {
      updateFrame = 0;
      if (!alive()) { teardown(); return; }
      if (hiddenHere || profileOff) return;
      if (!panel.hidden || overlay.matches(':hover') || overlay.matches(':focus-within')) return;
      let found = videoAt(x, y);
      // Show only when the pointer is in the top-right corner of the visible part of the player, where the button sits.
      if (found) {
        const b = found.getBoundingClientRect();
        const box = x >= b.right - 165 && x <= b.right + 8 && visibleBox(found);
        if (!box || !(x >= box.right - 165 && x <= box.right + 8 && y >= box.top - 8 && y <= box.top + 65)) found = null;
      }
      if (found) {
        video = found;
        clearTimeout(hideTimer);
        overlay.style.display = 'block';
        position();
      } else hide();
    });
  }
  document.addEventListener('pointermove', onMove, {passive:true});
  overlay.addEventListener('pointerleave', () => hide());
  addEventListener('scroll', position, true);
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
    async function resolutions(url, kind) {
      const key = kind + url;
      const hit = cache.get(key);
      if (hit && Date.now() - hit.at < 120000) return hit.heights;
      const heights = (await ask({op:'formats', url, kind})).heights || [];
      if (heights.length) cache.set(key, {heights, at: Date.now()});
      return heights;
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
        choice(target.videoHeight ? target.videoHeight + 'p' : 'Download', () => download({url: found.file.url, resolve: false, kind: 'stream'}), 'MP4');
        return;
      }
      const streams = found.streams || [];
      if (streams.length) {
        panel.replaceChildren();
        for (const [index, s] of streams.slice(0, 6).entries()) {
          const type = s.kind === 'dash' ? 'DASH' : s.kind === 'file' ? 'File' : 'HLS';
          if (streams.length > 1) heading(type + ' ' + (index + 1) + (s.duration ? ' · ' + Math.floor(s.duration / 60) + ':' + String(s.duration % 60).padStart(2, '0') : ''));
          if (s.heights?.length) for (const h of s.heights) choice(h + 'p', () => download({url: s.url, height: h, kind: 'stream', resolve: s.kind !== 'file'}), type);
          else choice('Best quality', () => download({url: s.url, kind: 'stream', resolve: s.kind !== 'file'}), type);
        }
        heading('Other');
        choice('Find with page link', () => showPage(found.page.url));
        return;
      }
      await showPage(found.page.url);
    } catch (error) { if (ticket === generation) note(message(error)); }

    async function showPage(url) {
      note('Loading resolutions…');
      try {
        const heights = await resolutions(url, 'page');
        if (ticket !== generation) return;
        panel.replaceChildren();
        if (!heights.length) { note('No downloadable video found yet. Play the video for a few seconds, then try again.'); return; }
        for (const h of heights) choice(h + 'p', () => download({url, height: h, kind: 'page'}));
      } catch (error) {
        if (ticket !== generation) return;
        note(/Play the video|No downloadable/i.test(error.message) ? 'No downloadable video found yet. Play the video for a few seconds, then try again.' : message(error));
      }
    }
  });
})();
