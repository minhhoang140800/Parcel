const host = 'com.parcel.downloads';
const http = value => /^https?:\/\//i.test(value || '');
// Links Parcel hands to its torrent, FTP and eD2k helpers (Thunder, FlashGet and QQ links are unwrapped by Parcel).
const peer = value => /^(magnet:\?|ed2k:\/\/|s?ftp:\/\/|thunder:\/\/|flashget:\/\/|qqdl:\/\/)/i.test(value || '');
const youtube = value => {
  try { return /(^|\.)youtube(?:-nocookie)?\.com$|^youtu\.be$/i.test(new URL(value).hostname); }
  catch { return false; }
};

// A random ID stored in this profile's extension storage lets Parcel tell which Chrome profile sent a download.
async function instanceId() {
  const {instance} = await chrome.storage.local.get('instance');
  if (instance) return instance;
  const created = crypto.randomUUID().replace(/-/g, '');
  await chrome.storage.local.set({instance: created});
  return created;
}
async function native(message) {
  const reply = await chrome.runtime.sendNativeMessage(host, {...message, instance: await instanceId()});
  if (reply && (message.op === 'ping' || reply.minSize !== undefined)) {
    const patch = {minSize: Number(reply.minSize) || 0, offCheckedAt: Date.now()};
    if (reply.off !== undefined) patch.off = reply.off === true;
    await chrome.storage.session.set(patch);
  }
  if (!reply?.ok) throw new Error(reply?.error || 'Parcel did not respond.');
  return reply;
}

// Chrome cookies in Netscape format, so Parcel and yt-dlp can open pages that need your sign-in.
async function cookiesFor(urls) {
  const found = new Map();
  for (const url of new Set(urls.filter(http))) {
    try {
      for (const c of await chrome.cookies.getAll({url})) found.set(c.domain + '\t' + c.path + '\t' + c.name, c);
    } catch {}
  }
  if (!found.size) return '';
  const lines = ['# Netscape HTTP Cookie File'];
  for (const c of found.values()) {
    const domain = c.hostOnly ? c.domain.replace(/^\./, '') : (c.domain.startsWith('.') ? c.domain : '.' + c.domain);
    lines.push([domain, c.hostOnly ? 'FALSE' : 'TRUE', c.path || '/', c.secure ? 'TRUE' : 'FALSE',
      Math.floor(c.expirationDate || 0), c.name, c.value].join('\t'));
  }
  return lines.join('\n');
}

function cleanTitle(title) {
  return String(title || '').replace(/^\(\d+\+?\)\s*/, '')
    .replace(/\s*[-|·–—]\s*(Royalty[- ]Free Music[^-|·–—]*|Tunetank|YouTube|Facebook|Instagram|TikTok|X|Twitter|Vimeo|Dailymotion|Reddit|Twitch|SoundCloud|Zing\s*MP3|Bandcamp|Pixabay|Uppbeat)\s*$/i, '')
    .replace(/\s*[-|·–—]\s*(Tunetank|SoundCloud|Pixabay|Uppbeat)\s*$/i, '')
    .trim().slice(0, 140);
}

// context = the Referer and Origin Chrome itself sent when the player loaded this address (see onSendHeaders).
async function send(url, name, page, video = false, height = 0, extra = [], context = {}, capture = false, size = 0, audio = false, bitrate = 0) {
  if (!http(url) && !peer(url)) throw new Error('This address cannot be downloaded.');
  const {folder = ''} = await chrome.storage.local.get('folder');
  const cookies = youtube(url) ? '' : await cookiesFor([url, page, context.referer, ...extra]);
  const duration = Number.isFinite(context.duration) && context.duration > 0 ? Math.round(context.duration) : 0;
  return native({op:'download', url, name, page, video, audio, bitrate, folder, height, cookies, agent:navigator.userAgent, duration, capture, size, ...headersOf(context)});
}
function headersOf(context) {
  return {referer: http(context?.referer) ? context.referer : '', origin: /^https?:\/\/[^/]+$/i.test(context?.origin || '') ? context.origin : ''};
}

// ---- Download capture -------------------------------------------------------
const BINARY = /^(application\/(octet-stream|zip|x-zip|x-zip-compressed|x-rar|x-rar-compressed|vnd\.rar|x-7z-compressed|x-msdownload|x-msi|x-ms-installer|x-iso9660-image|x-apple-diskimage|x-tar|gzip|x-gzip|x-bzip2|vnd\.android\.package-archive|vnd\.microsoft\.portable-executable)|video\/|audio\/)/i;
const attachments = new Map();

// ---- Media detection --------------------------------------------------------
const SEGMENT = /\.(ts|m4s|vtt|webvtt|key|jpg|png)(?:[?#]|$)|[?&](bytestart|byterange|range)=|\/(seg|segment|frag|fragment|chunk)[-_]?\d/i;
const FILE_EXT = /\.(mp4|m4v|webm|mov|mkv|flv)(?:[?#]|$)/i;
const AUDIO_EXT = /\.(mp3|wav|flac|ogg|opus|m4a|aac|weba)(?:[?#]|$)/i;
const SKIP_HOST = /(^|\.)(googlevideo\.com|doubleclick\.net|googlesyndication\.com|imasdk\.googleapis\.com)$/i;

// Which sounds deserve the floating pill and the badge. Games fetch their sounds for Web Audio (xmlhttprequest) and
// notification chimes last a few seconds, while music plays in a media element and is long. Every sound stays in the popup.
const MUSIC_HOST = /(^|\.)(tunetank\.com|pixabay\.com|uppbeat\.io|mixkit\.co|freesound\.org|zapsplat\.com|myinstants\.com|epidemicsound\.com|artlist\.io|bensound\.com|soundcloud\.com|bandcamp\.com|zingmp3\.vn|nhaccuatui\.com)$/i;
const LOCAL_HOST = /^(localhost|127\.[\d.]+|10\.[\d.]+|192\.168\.[\d.]+|172\.(1[6-9]|2\d|3[01])\.[\d.]+|\[::1\]|.+\.(local|localhost))$/i;
const MIN_SECONDS = 25;
function audioRank(entry) {
  let host = '';
  try { host = new URL(entry.top || entry.document || entry.url).hostname; } catch {}
  if (MUSIC_HOST.test(host)) return 'music';
  if (LOCAL_HOST.test(host)) return 'quiet';
  // Length estimated from the size at a common bitrate; the real length is not known before decoding.
  const rate = entry.ext === 'wav' || entry.ext === 'flac' ? 120000 : 14000;
  if (entry.size > 0 && entry.size < rate * MIN_SECONDS) return 'quiet';
  // 'maybe': shown only when the page itself announces a track (Media Session), which games and chimes do not.
  return entry.element && entry.size > 0 ? 'long' : 'maybe';
}

function audioExt(url, type) {
  const m = /\.(mp3|wav|flac|ogg|opus|m4a|aac|weba)(?:[?#]|$)/i.exec(url || '');
  if (m) return m[1].toLowerCase() === 'weba' ? 'webm' : m[1].toLowerCase();
  if (/mpeg|mp3/i.test(type)) return 'mp3';
  if (/wav/i.test(type)) return 'wav';
  if (/flac/i.test(type)) return 'flac';
  if (/ogg|opus/i.test(type)) return 'ogg';
  if (/aac/i.test(type)) return 'aac';
  if (/mp4|m4a/i.test(type)) return 'm4a';
  return 'mp3';
}

// File name from Content-Disposition (filename*=UTF-8''... wins over filename=). Links such as Google Drive's
// ".../download?id=..." carry the real name only here.
function dispositionName(value) {
  if (!value) return '';
  // Split into parameters on semicolons outside quotes, then match whole parameter names (RFC 6266).
  const params = {};
  for (const part of value.match(/(?:[^;"]|"(?:[^"\\]|\\.)*")+/g) || []) {
    const eq = part.indexOf('=');
    if (eq < 0) continue;
    const key = part.slice(0, eq).trim().toLowerCase();
    let val = part.slice(eq + 1).trim();
    if (/^".*"$/.test(val)) val = val.slice(1, -1).replace(/\\(.)/g, '$1');
    if (!(key in params)) params[key] = val;
  }
  let name = '';
  const star = /^([\w-]*)'[^']*'(.+)$/.exec(params['filename*'] || '');
  if (star) {
    try {
      if (/^utf-8$/i.test(star[1])) name = decodeURIComponent(star[2]);
      else if (/^(iso-8859-1|latin1)$/i.test(star[1])) name = star[2].replace(/%([0-9a-f]{2})/gi, (_, h) => String.fromCharCode(parseInt(h, 16)));
    } catch {}
  }
  if (!name) name = params.filename || '';
  return shortName(name.split(/[\\/]/).pop().trim());
}
// Keeps the extension when a long name is shortened.
function shortName(name, max = 200) {
  if (name.length <= max) return name;
  const ext = (/\.[A-Za-z0-9]{1,8}$/.exec(name) || [''])[0];
  return name.slice(0, max - ext.length).replace(/[. ]+$/, '') + ext;
}
function headerMap(details) {
  return Object.fromEntries((details.responseHeaders || []).map(h => [h.name.toLowerCase(), h.value || '']));
}
function sizeOf(headers) {
  const range = /\/(\d+)\s*$/.exec(headers['content-range'] || '');
  if (range) return Number(range[1]);
  const length = Number(headers['content-length'] || 0);
  return Number.isFinite(length) ? length : 0;
}

chrome.webRequest.onHeadersReceived.addListener(details => {
  if (details.method !== 'GET' || !http(details.url)) return;
  const headers = headerMap(details);
  const type = (headers['content-type'] || '').split(';')[0].trim().toLowerCase();
  if (!headers['www-authenticate'] && (/attachment/i.test(headers['content-disposition'] || '') || BINARY.test(type))) {
    const size = sizeOf(headers);
    attachments.set(details.url, {at: Date.now(), name: dispositionName(headers['content-disposition']), size});
    if (attachments.size > 256) attachments.delete(attachments.keys().next().value);
    // A page or frame load that is a file: Chrome is about to start a download. Hide Chrome's download bubble now
    // so the file goes straight to Parcel without flashing in Chrome (like IDM). Media and XHR are not downloads.
    if (/^(main_frame|sub_frame|other)$/.test(details.type) && quick.capture && !quick.off && !(quick.minSize > 0 && size < quick.minSize)) hideChromeUi();
  }
}, {urls:['http://*/*','https://*/*']}, ['responseHeaders']);

// Settings kept in memory for the instant decision above (no await allowed before Chrome shows its bubble).
const quick = {capture: true, off: false, minSize: 0};
chrome.storage.local.get('capture').then(v => { quick.capture = v.capture !== false; });
chrome.storage.session.get(['off', 'minSize']).then(v => { quick.off = v.off === true; quick.minSize = v.minSize || 0; });
chrome.storage.onChanged.addListener((change, area) => {
  if (area === 'local' && change.capture) quick.capture = change.capture.newValue !== false;
  if (area === 'session' && change.off) quick.off = change.off.newValue === true;
  if (area === 'session' && change.minSize) quick.minSize = change.minSize.newValue || 0;
});
// Chrome's download bubble stays hidden while a download is being handed to Parcel, and comes back right after
// (also after a few seconds if no download followed, and whenever this worker starts).
let uiTimer = 0;
function hideChromeUi() {
  chrome.downloads.setUiOptions?.({enabled: false}).catch(() => {});
  clearTimeout(uiTimer);
  uiTimer = setTimeout(showChromeUi, 5000);
}
function showChromeUi() {
  clearTimeout(uiTimer);
  if (handing > 0) { uiTimer = setTimeout(showChromeUi, 1000); return; }
  chrome.downloads.setUiOptions?.({enabled: true}).catch(() => {});
}

// The Referer and Origin the page really sent (CDNs often check them). Kept briefly per request so the
// matching response below can store them with the media entry. Only player-type requests are watched.
const sentHeaders = new Map();
chrome.webRequest.onSendHeaders.addListener(details => {
  if (details.tabId < 0 || details.method !== 'GET') return;
  let referer = '', origin = '';
  for (const h of details.requestHeaders || []) {
    const name = h.name.toLowerCase();
    if (name === 'referer') referer = h.value || '';
    else if (name === 'origin') origin = h.value || '';
  }
  if (!referer && !origin) return;
  sentHeaders.set(details.requestId, {referer, origin});
  if (sentHeaders.size > 400) sentHeaders.delete(sentHeaders.keys().next().value);
}, {urls:['http://*/*','https://*/*'], types:['media','xmlhttprequest','other']}, ['requestHeaders','extraHeaders']);

// onResponseStarted also fires for responses served from Chrome's cache, unlike onHeadersReceived.
chrome.webRequest.onResponseStarted.addListener(details => {
  const sent = sentHeaders.get(details.requestId);
  sentHeaders.delete(details.requestId);
  if (details.method !== 'GET' || !http(details.url)) return;
  const headers = headerMap(details);
  const type = (headers['content-type'] || '').split(';')[0].trim().toLowerCase();
  if (details.tabId < 0 || details.statusCode >= 400) return;
  let hostname;
  try { hostname = new URL(details.url).hostname; } catch { return; }
  if (SKIP_HOST.test(hostname)) return;
  const url = details.url;
  let kind = null;
  if (/mpegurl/.test(type) || (/\.m3u8(?:[?#]|$)/i.test(url) && !/^text\/html/.test(type))) kind = 'hls';
  else if (/dash\+xml/.test(type) || /\.mpd(?:[?#]|$)/i.test(url)) kind = 'dash';
  else if ((/^video\//.test(type) && type !== 'video/mp2t') || (FILE_EXT.test(url) && /^(video\/|application\/octet-stream|binary\/)/.test(type))) kind = 'file';
  else if (/^audio\//.test(type) || (AUDIO_EXT.test(url) && !/^text\/(html|plain)/.test(type))) kind = 'audio';
  if (!kind) return;
  const size = sizeOf(headers);
  if (kind === 'file') {
    if (SEGMENT.test(url)) return;
    if (size > 0 && size < 300 * 1024) return; // previews, ads and thumbnails
  } else if (kind === 'audio') {
    if (SEGMENT.test(url)) return;
    if (size > 0 && size < 20 * 1024) return; // tiny UI click/notification chimes
  }
  const ext = kind === 'audio' ? audioExt(url, type) : '';
  const name = dispositionName(headers['content-disposition']);
  record(details.tabId, {url, kind, ext, name, size, type, element: details.type === 'media', frame: details.frameId, at: Date.now(),
    referer: sent?.referer || '', origin: sent?.origin || '', document: details.documentUrl || ''}).catch(() => {});
}, {urls:['http://*/*','https://*/*']}, ['responseHeaders']);

const mediaKey = tab => 'media:' + tab;
let mediaWrites = Promise.resolve();
function updateTab(tab, change) {
  const work = mediaWrites.catch(() => {}).then(async () => {
    const key = mediaKey(tab);
    const entries = (await chrome.storage.session.get(key))[key] || [];
    const next = change(entries);
    if (next) {
      await chrome.storage.session.set({[key]: next});
      badge(tab, visible(next).filter(e => e.kind !== 'audio' || e.rank === 'music' || e.rank === 'long').length);
    }
  });
  mediaWrites = work;
  return work;
}
// Two requests are the same file when only byte-range parameters differ. Other query values (id, token,
// quality) can name a different video on the same CDN path, so those stay separate.
const RANGE_PARAM = /^(range|bytestart|byteend|start|end|rn|rbuf)$/i;
function fileKey(address) {
  const u = new URL(address);
  return u.origin + u.pathname + '?' + JSON.stringify([...u.searchParams].filter(([k]) => !RANGE_PARAM.test(k)));
}
function sameFile(a, b) {
  if (a.url === b.url) return true;
  if (a.kind !== b.kind || (a.kind !== 'file' && a.kind !== 'audio')) return false;
  try { return fileKey(a.url) === fileKey(b.url); }
  catch { return false; }
}
async function record(tab, entry) {
  let fresh = false, saved = entry;
  if (entry.kind === 'audio') entry.top = (await chrome.tabs.get(tab).catch(() => null))?.url || '';
  await updateTab(tab, entries => {
    // One entry per frame: two frames can load the same address with different Referer/Origin.
    const same = e => e.frame === entry.frame && sameFile(e, entry);
    const old = entries.find(same);
    if (old && old.url === entry.url && Date.now() - old.at < 5000 && (!entry.size || old.size === entry.size)) return null;
    fresh = !old || !sameFile(old, entry);
    saved = {...old, ...entry, size: entry.size || old?.size || 0, ext: entry.ext || old?.ext || '', name: entry.name || old?.name || '', element: entry.element || old?.element || false};
    if (saved.kind === 'audio') saved.rank = audioRank(saved);
    return [saved, ...entries.filter(e => !same(e))].slice(0, 30);
  });
  if (fresh && entry.kind === 'hls') inspectPlaylist(tab, entry.url).catch(() => {});
  if (fresh && entry.kind === 'dash') inspectDash(tab, entry.url).catch(() => {});
  if (entry.kind === 'audio' && saved.rank !== 'quiet') {
    chrome.tabs.sendMessage(tab, {op: 'audio', entry: saved}, {frameId: 0}).catch(() => {});
  }
}
// Hide variant playlists that belong to a master playlist.
function visible(entries) {
  const children = new Set(entries.flatMap(e => e.children || []));
  return entries.filter(e => !children.has(e.url));
}
// The same address seen in several frames is listed once where frames do not matter (popup).
function unique(entries) {
  const seen = new Set();
  return entries.filter(e => !seen.has(e.url) && seen.add(e.url));
}
function badge(tab, count) {
  chrome.action.setBadgeBackgroundColor({tabId: tab, color: '#F39278'}).catch(() => {});
  chrome.action.setBadgeText({tabId: tab, text: count ? String(count) : ''}).catch(() => {});
}
async function inspectPlaylist(tab, url) {
  const response = await fetch(url, {credentials: 'include'});
  if (!response.ok) return;
  const text = (await response.text()).slice(0, 2 * 1024 * 1024);
  if (!text.startsWith('#EXTM3U')) return;
  const info = {drm: /METHOD=SAMPLE-AES|KEYFORMAT="(com\.apple\.streamingkeydelivery|urn:uuid)/i.test(text)};
  const lines = text.split(/\r?\n/);
  if (/#EXT-X-STREAM-INF/i.test(text)) {
    const heights = new Set(), children = [], variants = [];
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i];
      const media = /^#EXT-X-MEDIA:.*URI="([^"]+)"/i.exec(line);
      if (media) { try { children.push(new URL(media[1], url).href); } catch {} }
      if (!/^#EXT-X-STREAM-INF/i.test(line)) continue;
      const resolution = /RESOLUTION=\d+x(\d+)/i.exec(line);
      if (resolution) heights.add(Number(resolution[1]));
      const next = lines.slice(i + 1).find(l => l.trim() && !l.startsWith('#'));
      if (next) { try { const v = new URL(next.trim(), url).href; children.push(v); variants.push(v); } catch {} }
    }
    Object.assign(info, {master: true, heights: [...heights].sort((a, b) => b - a), children});
    // A master playlist has no length; read it from one variant so the stream can be matched to its player.
    // Audio and subtitle renditions (EXT-X-MEDIA) are not used here: they may have no length or other keys.
    const variant = variants[0];
    if (variant) {
      try {
        const child = await fetch(variant, {credentials: 'include'});
        if (child.ok) {
          const body = (await child.text()).slice(0, 2 * 1024 * 1024);
          const length = hlsDuration(body.split(/\r?\n/));
          if (length) info.duration = length;
          if (/METHOD=SAMPLE-AES|KEYFORMAT="(com\.apple\.streamingkeydelivery|urn:uuid)/i.test(body)) info.drm = true;
        }
      } catch {}
    }
  } else {
    const duration = hlsDuration(lines);
    if (duration) info.duration = duration;
  }
  await updateTab(tab, entries => entries.map(e => e.url === url ? {...e, ...info} : e));
}
function hlsDuration(lines) {
  return Math.round(lines.reduce((sum, l) => sum + (Number((/^#EXTINF:([\d.]+)/.exec(l) || [])[1]) || 0), 0));
}
// DASH manifest: the picture heights on offer, the length, and whether it is copy-protected.
async function inspectDash(tab, url) {
  const response = await fetch(url, {credentials: 'include'});
  if (!response.ok) return;
  const text = (await response.text()).slice(0, 4 * 1024 * 1024);
  if (!/<MPD[\s>]/.test(text)) return;
  const info = {drm: /<ContentProtection\b/i.test(text)};
  const heights = new Set();
  for (const m of text.matchAll(/<Representation\b[^>]*>/gi)) {
    const tag = m[0];
    const height = /\sheight=["'](\d+)["']/i.exec(tag);
    if (height && !/mimeType=["']audio/i.test(tag)) heights.add(Number(height[1]));
  }
  if (heights.size) info.heights = [...heights].sort((a, b) => b - a);
  const length = /mediaPresentationDuration=["']PT(?:(\d+)H)?(?:(\d+)M)?(?:([\d.]+)S)?["']/i.exec(text);
  if (length) info.duration = Math.round((Number(length[1]) || 0) * 3600 + (Number(length[2]) || 0) * 60 + (Number(length[3]) || 0));
  await updateTab(tab, entries => entries.map(e => e.url === url ? {...e, ...info} : e));
}
// Streams for one player: its own frame first, then ones whose length matches the video, then the newest.
async function mediaFor(tab, frame, duration = 0) {
  const items = visible((await chrome.storage.session.get(mediaKey(tab)))[mediaKey(tab)] || []).filter(e => !e.drm);
  if (frame === undefined && !duration) return unique(items);
  const own = frame === undefined ? items : items.filter(e => e.frame === frame);
  const list = own.length ? own : items;
  const fits = e => duration > 0 && e.duration > 0 && Math.abs(e.duration - duration) <= Math.max(2, duration * 0.02);
  const misfit = e => duration > 0 && e.duration > 0 && !fits(e);
  // match = the stream's length agrees with this player, the only proof that ties a stream to one video in a feed.
  return list.map((e, i) => ({e: {...e, match: fits(e), own: frame !== undefined && e.frame === frame}, i, score: (fits(e) ? 2 : 0) - (misfit(e) ? 1 : 0)}))
    .sort((a, b) => b.score - a.score || a.i - b.i).map(x => x.e);
}
// The raw entry for an address, including variant playlists hidden under their master.
async function entryFor(tab, url, frame) {
  if (tab === undefined || !url) return null;
  const entries = (await chrome.storage.session.get(mediaKey(tab)))[mediaKey(tab)] || [];
  const matches = entries.filter(e => e.url === url);
  // Only the asking frame's own record: another frame's entry may carry a Referer/Origin a CDN rejects here.
  return frame === undefined ? matches[0] || null : matches.find(e => e.frame === frame) || null;
}
// The browser context recorded for an address, from the frame that asked when it has one.
async function contextFor(tab, url, frame) {
  if (tab === undefined) return {};
  const entries = (await chrome.storage.session.get(mediaKey(tab)))[mediaKey(tab)] || [];
  const like = e => e.url === url || (() => { try { return sameFile(e, {url, kind: e.kind}); } catch { return false; } })();
  const hits = entries.filter(like);
  // Another frame's Referer/Origin is not used; without an own record the page context applies.
  const hit = frame === undefined ? hits[0] : hits.find(e => e.frame === frame);
  return hit ? {referer: hit.referer, origin: hit.origin, duration: hit.duration || 0} : {};
}

chrome.tabs.onRemoved.addListener(id => chrome.storage.session.remove(mediaKey(id)));
chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.status === 'loading') { chrome.storage.session.remove(mediaKey(id)); badge(id, 0); }
});

// Whatever happens to the download, Chrome's download bubble comes back afterwards.
chrome.downloads.onCreated.addListener(item => { takeOver(item).catch(() => {}).finally(showChromeUi); });
async function takeOver(item) {
  // On unless turned off in the popup (Parcel takes over file downloads, like a download manager should).
  const {capture = true} = await chrome.storage.local.get('capture');
  if ((await chrome.storage.session.get('off')).off) return;
  const url = item.finalUrl || item.url;
  if (!capture || !http(url) || item.incognito || item.state !== 'in_progress') return;
  const seen = attachments.get(url) || attachments.get(item.url);
  if (!seen || Date.now() - seen.at > 20000) return;
  attachments.delete(url);
  // Every file type goes to Parcel (Hoàng's rule): Chrome keeps a download only when capture is off in the popup,
  // Parcel is off for this profile, the window is incognito, the address is not http(s), or the file is smaller
  // than the minimum size set in Parcel Settings.
  const name = item.filename?.split(/[\\/]/).pop() || seen.name || '';
  const size = item.totalBytes > 0 ? item.totalBytes : item.fileSize > 0 ? item.fileSize : seen.size || 0;
  let {minSize = quick.minSize, offCheckedAt = 0} = await chrome.storage.session.get(['minSize', 'offCheckedAt']);
  if (Date.now() - offCheckedAt > 60000) {
    try {
      const reply = await chrome.runtime.sendNativeMessage(host, {op: 'ping', instance: await instanceId()});
      minSize = Number(reply?.minSize) || 0;
      chrome.storage.session.set({off: reply?.off === true, offCheckedAt: Date.now(), minSize}).catch(() => {});
    } catch {}
  }
  quick.minSize = minSize;
  if (minSize > 0 && size < minSize) return;
  // Mark first, pause second: a reload or a stopped worker must never leave the download paused (resumeOrphans).
  handing++;
  try {
    await markHanding(item.id, true);
    try { await chrome.downloads.pause(item.id); } catch { return; }
    try { await handOver(item, url, name, size); }
    catch { await chrome.downloads.resume(item.id).catch(() => {}); }
  } finally {
    handing--;
    await markHanding(item.id, false).catch(() => {});
  }
}
async function handOver(item, url, name, size = 0) {
  let reply;
  try { reply = await send(url, name, item.referrer || '', false, 0, [], {}, true, size); }
  catch { await chrome.downloads.resume(item.id).catch(() => {}); return; }
  // Chrome's paused copy is dropped only once Parcel is really receiving the file. If the address worked only
  // once, or Parcel gets a page or an error, Chrome resumes its own download instead.
  if (!await parcelReceives(reply?.id)) {
    // Withdraw Parcel's copy first so the same file is not downloaded twice. If Parcel finished in the meantime,
    // its copy is kept and Chrome's dropped; otherwise Chrome carries on.
    if (reply?.id && await withdraw(reply.id) === 'complete') {
      await chrome.downloads.cancel(item.id).catch(() => {});
      await chrome.downloads.erase({id: item.id}).catch(() => {});
      return;
    }
    await chrome.downloads.resume(item.id).catch(() => {});
    return;
  }
  await chrome.downloads.cancel(item.id).catch(() => {});
  flyIn(undefined, name);
  await chrome.downloads.erase({id: item.id}).catch(() => {});
}
// Asks Parcel to drop the job and waits for the outcome: 'dropped', 'complete' (Parcel already has the file) or 'unknown'.
async function withdraw(id) {
  let reply;
  try { reply = await chrome.runtime.sendNativeMessage(host, {op: 'drop', id, instance: await instanceId()}); } catch { return 'unknown'; }
  if (reply?.dropped) return 'dropped';
  for (let i = 0; i < 10; i++) {
    await new Promise(r => setTimeout(r, 500));
    let state;
    try { state = await chrome.runtime.sendNativeMessage(host, {op: 'job', id, instance: await instanceId()}); } catch { return 'unknown'; }
    if (state?.status === 'Complete') return 'complete';
    if (state?.status === 'Unknown') return 'dropped';
  }
  return 'unknown';
}
let handing = 0;
// One storage key per download, so two hand-overs at the same time never overwrite each other's record.
const handKey = id => 'hand:' + id;
async function markHanding(id, on) {
  if (on) await chrome.storage.session.set({[handKey(id)]: Date.now()});
  else await chrome.storage.session.remove(handKey(id));
}
// A new worker (after a reload or a crash) resumes Chrome downloads an old worker paused but never settled.
async function resumeOrphans() {
  const all = await chrome.storage.session.get(null);
  const ids = Object.keys(all).filter(k => k.startsWith('hand:')).map(k => Number(k.slice(5)));
  for (const id of ids) {
    await chrome.storage.session.remove(handKey(id));
    const [item] = await chrome.downloads.search({id}).catch(() => []);
    if (item?.state === 'in_progress' && item.paused) await chrome.downloads.resume(id).catch(() => {});
  }
}
// A worker that stopped while the bubble was hidden must not leave Chrome without it.
chrome.downloads.setUiOptions?.({enabled: true}).catch(() => {});
resumeOrphans();
async function parcelReceives(id, waitMs = 45000) {
  if (!id) return false;
  const until = Date.now() + waitMs;
  while (Date.now() < until) {
    let state;
    try { state = await chrome.runtime.sendNativeMessage(host, {op: 'job', id, instance: await instanceId()}); } catch { return false; }
    if (state?.received) return true;
    if (!state?.ok || /^(Failed|Paused)$/.test(state.status || '')) return false;
    await new Promise(r => setTimeout(r, 700));
  }
  return false;
}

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

// Plays the shrink effect in a tab for downloads that start from a menu, the popup or a captured Chrome download.
async function flyIn(tabId, name) {
  if (tabId === undefined) {
    const [tab] = await chrome.tabs.query({active: true, currentWindow: true}).catch(() => []);
    tabId = tab?.id;
  }
  if (tabId === undefined) return;
  chrome.scripting.executeScript({target: {tabId}, func: parcelFly, args: [null, String(name || 'Download').slice(0, 90), null]}).catch(() => {});
}

// After Parcel updates itself the extension files on disk are new; reload once so Chrome runs them.
function newer(a, b) {
  const x = String(a).split('.').map(Number), y = String(b).split('.').map(Number);
  for (let i = 0; i < 3; i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) > (y[i] || 0);
  return false;
}
// Parcel loads this extension from its own folder, so reading manifest.json gives the version now on disk.
// When Parcel has updated the files, that differs from the code Chrome is running: reload at once.
// It costs one local file read, so it runs on every wake-up and every minute.
async function reloadIfUpdated() {
  try {
    const disk = (await (await fetch(chrome.runtime.getURL('manifest.json'), {cache: 'no-store'})).json()).version;
    if (!disk || disk === chrome.runtime.getManifest().version) return false;
    if (handing > 0) return false; // wait until Chrome downloads being handed over are settled
    const {reloadedForDisk} = await chrome.storage.local.get('reloadedForDisk');
    if (reloadedForDisk === disk) return false; // already reloaded once for these files; never loop
    await chrome.storage.local.set({reloadedForDisk: disk});
    chrome.runtime.reload();
    return true;
  } catch { return false; }
}
// Older Parcel builds may update the app without the files here; ask the app too, at most every 10 minutes.
async function checkAppVersion() {
  if (await reloadIfUpdated()) return;
  const {versionCheckedAt = 0} = await chrome.storage.session.get('versionCheckedAt');
  if (Date.now() - versionCheckedAt < 10 * 60 * 1000) return;
  await chrome.storage.session.set({versionCheckedAt: Date.now()});
  try {
    const reply = await chrome.runtime.sendNativeMessage(host, {op: 'ping', instance: await instanceId()});
    await chrome.storage.session.set({off: reply?.off === true, offCheckedAt: Date.now(), minSize: Number(reply?.minSize) || 0});
    const app = reply?.version, mine = chrome.runtime.getManifest().version;
    if (!app || !newer(app, mine) || handing > 0) return;
    const {reloadedFor} = await chrome.storage.local.get('reloadedFor');
    if (reloadedFor === app) return;
    await chrome.storage.local.set({reloadedFor: app});
    chrome.runtime.reload();
  } catch {}
}
checkAppVersion();
chrome.alarms?.create('parcel-version', {periodInMinutes: 1});
chrome.alarms?.onAlarm.addListener(alarm => { if (alarm.name === 'parcel-version') checkAppVersion(); });

chrome.runtime.onInstalled.addListener(async () => {
  await chrome.contextMenus.removeAll();
  chrome.contextMenus.create({id:'parcel-link', title:'Download with Parcel', contexts:['link']});
  chrome.contextMenus.create({id:'parcel-video', title:'Download video with Parcel', contexts:['video']});
  chrome.contextMenus.create({id:'parcel-audio', title:'Download audio with Parcel', contexts:['audio']});
  // Put the player button on tabs that were already open.
  for (const tab of await chrome.tabs.query({url:['http://*/*','https://*/*']})) {
    chrome.scripting.executeScript({target:{tabId:tab.id, allFrames:true}, files:['player.js']}).catch(() => {});
  }
});
chrome.contextMenus.onClicked.addListener((info, tab) => {
  if (tab?.incognito) return;
  let job;
  if (info.menuItemId === 'parcel-link') job = send(info.linkUrl, '', info.pageUrl, youtube(info.linkUrl));
  else if (info.menuItemId === 'parcel-video' || info.menuItemId === 'parcel-audio') {
    const isAudio = info.menuItemId === 'parcel-audio';
    const direct = http(info.srcUrl);
    job = (direct ? contextFor(tab?.id, info.srcUrl, info.frameId) : Promise.resolve({})).then(context =>
      send(direct ? info.srcUrl : (info.frameUrl || info.pageUrl), cleanTitle(tab?.title), info.frameUrl || info.pageUrl, !isAudio || !direct, 0, [tab?.url], context, false, 0, isAudio));
  }
  job?.then(() => { chrome.action.setBadgeText({text:'✓', tabId:tab.id}).catch(() => {}); flyIn(tab.id, info.linkUrl ? (() => { try { return decodeURIComponent(info.linkUrl.split(/[?#]/)[0].split('/').pop()); } catch { return ''; } })() : tab.title); },
    async e => {
      await chrome.action.setBadgeText({text:'!', tabId:tab.id});
      await chrome.action.setTitle({title:e.message, tabId:tab.id});
    });
});

const formatJobs = new Map();
function fetchNativeFormats(key, payload) {
  if (formatJobs.has(key)) return formatJobs.get(key);
  const work = native(payload).finally(() => formatJobs.delete(key));
  formatJobs.set(key, work);
  return work;
}
// Reads exact YouTube resolutions, estimated MP4 sizes and duration directly from the live page player in a few ms.
function readYouTubePlayer(targetUrl) {
  try {
    const u = new URL(targetUrl);
    const wantId = u.searchParams.get('v') || (/\/(shorts|embed|live)\/([\w-]+)/.exec(u.pathname) || [])[2] || '';
    const map = {highres: 4320, hd2880: 2880, hd2160: 2160, hd1440: 1440, hd1080: 1080, hd720: 720, large: 480, medium: 360, small: 240, tiny: 144};
    function parseResponse(resp) {
      const adaptive = resp?.streamingData?.adaptiveFormats || [];
      const muxed = resp?.streamingData?.formats || [];
      const all = [...adaptive, ...muxed];
      const heights = [...new Set(all.map(f => Number(f.height) || 0).filter(h => h > 0))].sort((a, b) => b - a);
      if (!heights.length) return null;
      let audioBytes = 0;
      for (const f of adaptive) {
        if (/^audio\//i.test(f.mimeType || '')) {
          const len = Number(f.contentLength) || 0;
          if (/mp4a/i.test(f.mimeType || '') && len > 0) audioBytes = Math.max(audioBytes, len);
          else if (!audioBytes && len > 0) audioBytes = len;
        }
      }
      const sizes = {};
      for (const h of heights) {
        const list = all.filter(f => Number(f.height) === h && (Number(f.contentLength) || 0) > 0);
        const pick = list.find(f => /avc1/i.test(f.mimeType || '')) || list[0];
        if (pick) {
          const vLen = Number(pick.contentLength) || 0;
          const hasAud = /mp4a|opus|vorbis/i.test(pick.mimeType || '');
          sizes[h] = vLen + (hasAud ? 0 : audioBytes);
        }
      }
      const duration = Number(resp?.videoDetails?.lengthSeconds) || 0;
      return {heights, sizes, duration};
    }
    const players = [...new Set([...document.querySelectorAll('#shorts-player, #movie_player, #c4-player, .html5-video-player')])];
    for (const p of players) {
      const vid = p.getVideoData?.()?.video_id;
      if (wantId && vid && vid !== wantId) continue;
      const resp = p.getPlayerResponse?.();
      if (resp && (!wantId || !resp.videoDetails?.videoId || resp.videoDetails.videoId === wantId)) {
        const parsed = parseResponse(resp);
        if (parsed) return parsed;
      }
      const v = p.querySelector?.('video');
      const landscape = !v || !v.videoHeight || v.videoWidth >= v.videoHeight;
      if (landscape && (!wantId || vid === wantId)) {
        const levels = (p.getAvailableQualityLevels?.() || []).map(l => map[l] || 0).filter(h => h > 0);
        if (levels.length) return {heights: [...new Set(levels)].sort((a, b) => b - a), sizes: {}, duration: Math.round(v?.duration || 0)};
      }
    }
    const init = window.ytInitialPlayerResponse;
    if (init && (!wantId || init.videoDetails?.videoId === wantId)) {
      const parsed = parseResponse(init);
      if (parsed) return parsed;
    }
  } catch {}
  return null;
}

chrome.runtime.onMessage.addListener((msg, sender, respond) => {
  if (sender.id !== chrome.runtime.id || sender.tab?.incognito) return;
  (async () => {
    if (msg.op === 'ping' || msg.op === 'show' || (msg.op === 'update' && !sender.tab)) return native({op:msg.op});
    // Content scripts ask whether Parcel is turned off for this profile before showing the player button.
    if (msg.op === 'state') {
      const {off = false, offCheckedAt = 0} = await chrome.storage.session.get(['off', 'offCheckedAt']);
      if (Date.now() - offCheckedAt > 60000) native({op:'ping'}).catch(() => {});
      return {ok:true, off};
    }
    if (sender.tab && !http(sender.url)) throw new Error('Unsupported page.');
    const topPage = sender.tab?.url || msg.page || '';
    const framePage = sender.tab ? (sender.url || topPage) : topPage;
    // Streams keep the Referer/Origin Chrome sent for them; the popup works on the active tab.
    const tabId = sender.tab ? sender.tab.id : (await chrome.tabs.query({active:true, currentWindow:true}).catch(() => []))[0]?.id;
    if (msg.op === 'link') {
      const {capture = true} = await chrome.storage.local.get('capture');
      if (!capture) throw new Error('Sending downloads to Parcel is turned off.');
      if (!peer(msg.url)) throw new Error('Unsupported link.');
      return send(msg.url, '', topPage);
    }
    if (msg.op === 'formats') {
      if (!http(msg.url)) throw new Error('Invalid video address.');
      const page = msg.kind === 'stream' ? framePage : topPage;
      const frame = sender.tab ? sender.frameId : msg.frame;
      const context = msg.kind === 'stream' ? await contextFor(tabId, msg.url, frame) : {};
      const isYt = youtube(msg.url);
      const cookies = isYt ? '' : await cookiesFor([msg.url, page, topPage, context.referer]);
      const payload = {op:'formats', url:msg.url, page, cookies, agent:navigator.userAgent, ...headersOf(context)};
      if (isYt && tabId !== undefined) {
        try {
          const [res] = await chrome.scripting.executeScript({target:{tabId}, world:'MAIN', func:readYouTubePlayer, args:[msg.url]});
          if (res?.result?.heights?.length) {
            // Warm Parcel's info.json cache in the background while returning resolutions & sizes at once.
            fetchNativeFormats(msg.url, payload).catch(() => {});
            return {ok:true, ...res.result};
          }
        } catch {}
      }
      return fetchNativeFormats(msg.url, payload);
    }
    if (msg.op === 'video') {
      const page = msg.kind === 'stream' ? framePage : topPage;
      let title = cleanTitle(msg.title || sender.tab?.title) || (msg.audio ? 'Audio' : 'Video');
      if (msg.ext && /^[a-z0-9]{2,5}$/i.test(msg.ext) && !new RegExp('\\.' + msg.ext + '$', 'i').test(title)) title += '.' + msg.ext.toLowerCase();
      const frame = sender.tab ? sender.frameId : msg.frame;
      const context = msg.kind === 'stream' ? await contextFor(tabId, msg.url, frame) : {};
      const bitrate = Number.isInteger(msg.bitrate) && msg.bitrate > 0 ? msg.bitrate : 0;
      const reply = await send(msg.url, title, page, msg.resolve !== false, Number.isInteger(msg.height) ? msg.height : 0, [topPage], context, false, 0, msg.audio === true, bitrate);
      if (!sender.tab) flyIn(undefined, title);
      return reply;
    }
    if (msg.op === 'streams') {
      if (!sender.tab) return {ok:true, items:[]};
      const duration = Number.isFinite(msg.duration) && msg.duration > 0 ? msg.duration : 0;
      const self = await entryFor(sender.tab.id, msg.src, sender.frameId);
      return {ok:true, items: await mediaFor(sender.tab.id, sender.frameId, duration), self: self && !self.drm ? self : null};
    }
    if (msg.op === 'media') {
      const [tab] = await chrome.tabs.query({active:true, currentWindow:true});
      if (!tab || tab.incognito) return {ok:true, items:[]};
      return {ok:true, items: await mediaFor(tab.id), page: tab.url || '', title: cleanTitle(tab.title)};
    }
    throw new Error('Unknown action.');
  })().then(respond, e => respond({ok:false, error:e.message}));
  return true;
});
