const $ = id => document.getElementById(id);
const status = text => { $('status').textContent = text; };
async function send(message, success) {
  try {
    const response = await chrome.runtime.sendMessage(message);
    if (!response?.ok) throw new Error(response?.error || 'Parcel unavailable.');
    if (success) status(success);
    return response;
  } catch (e) {
    status(/native messaging host|Specified native/i.test(e.message) ? 'Parcel is not connected. In Parcel, open Settings > Connect to Chrome.' : e.message);
  }
}
const size = n => !n ? '' : n < 1048576 ? (n / 1024).toFixed(0) + ' KB' : n < 1073741824 ? (n / 1048576).toFixed(1) + ' MB' : (n / 1073741824).toFixed(2) + ' GB';
const time = s => s ? Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0') : '';
function button(text, action, primary) {
  const b = document.createElement('button');
  b.textContent = text;
  b.className = primary ? 'chip primary' : 'chip';
  b.onclick = action;
  return b;
}

(async () => {
  const prefs = await chrome.storage.local.get(['folder', 'capture']);
  $('folder').value = prefs.folder || '';
  $('capture').checked = prefs.capture !== false;
  $('save').onclick = async () => {
    const folder = $('folder').value.trim();
    if (folder && !/^[a-z]:\\/i.test(folder)) { status('Use an absolute Windows path, such as D:\\Downloads.'); return; }
    await chrome.storage.local.set({folder, capture: $('capture').checked});
    status('Saved for this Chrome profile.');
  };
  $('open').onclick = () => send({op:'show'}, 'Parcel opened.');
  $('update').onclick = () => send({op:'update'}, 'Continue in Parcel.');

  chrome.runtime.sendMessage({op:'ping'}).then(r => {
    $('link').textContent = r?.ok ? 'Connected' : 'Not connected';
    $('link').className = r?.ok ? 'ok' : 'bad';
    if (!r?.ok) $('link').title = r?.error || '';
  }, () => { $('link').textContent = 'Not connected'; $('link').className = 'bad'; });

  const media = await send({op:'media'});
  const page = media?.page || '';
  let site = '';
  try { site = /^https?:/i.test(page) ? new URL(page).hostname : ''; } catch {}
  $('button').disabled = !site;
  const {hiddenSites = []} = await chrome.storage.local.get('hiddenSites');
  $('button').checked = !hiddenSites.includes(site);
  $('button').onchange = async () => {
    const {hiddenSites: list = []} = await chrome.storage.local.get('hiddenSites');
    const next = $('button').checked ? list.filter(h => h !== site) : [...new Set([...list, site])];
    await chrome.storage.local.set({hiddenSites: next});
    status($('button').checked ? 'Download button shown on ' + site + '.' : 'Download button hidden on ' + site + '.');
  };
  const httpPage = /^https?:/i.test(page);
  const allowMp3 = /(^|\.)(youtube(?:-nocookie)?\.com|youtu\.be|tiktok\.com)$/i.test(site);
  $('page').disabled = !httpPage;
  $('page-audio').hidden = !allowMp3;
  $('page-audio').disabled = !httpPage;
  $('page').onclick = () => send({op:'video', url: page, page, title: media?.title, kind: 'page'}, 'Added to Parcel. yt-dlp will look for the video on this page.');
  $('page-audio').onclick = () => send({op:'video', url: page, page, title: media?.title, kind: 'page', audio: true, bitrate: 320}, 'Added MP3 extraction to Parcel.');
  if (!media?.items?.length) {
    const empty = document.createElement('div');
    empty.className = 'empty';
    empty.textContent = 'No video or audio stream detected yet. Press Play on the page for a few seconds and reopen this popup, or use the buttons below.';
    $('media').append(empty);
    return;
  }
  for (const [index, item] of media.items.entries()) {
    const box = document.createElement('div');
    box.className = 'item';
    const head = document.createElement('div');
    const name = document.createElement('b');
    const isAudio = item.kind === 'audio';
    const fmt = (item.ext || 'mp3').toUpperCase();
    name.textContent = (isAudio ? fmt + ' audio' : item.kind === 'dash' ? 'DASH stream' : item.kind === 'file' ? 'Video file' : 'HLS stream') + ' ' + (index + 1) + (item.name ? ' · ' + item.name : '');
    const info = document.createElement('small');
    let hostname = '';
    try { hostname = new URL(item.url).hostname; } catch {}
    info.textContent = [time(item.duration), size(item.size), hostname].filter(Boolean).join(' · ');
    head.append(name, document.createElement('br'), info);
    const row = document.createElement('div');
    row.className = 'qualities';
    if (isAudio) {
      row.append(button('Download ' + fmt, () => send({op:'video', url: item.url, page, title: item.name || media.title, kind: 'stream', resolve: false, ext: item.ext || 'mp3', audio: true, frame: item.frame}, 'Added ' + fmt + ' to Parcel.'), true));
    } else {
      const add = (height, audio = false, bitrate = 0) => send({op:'video', url: item.url, page, title: media.title, height, kind: 'stream', resolve: audio || item.kind !== 'file', audio, bitrate, frame: item.frame}, 'Added to Parcel.');
      if (item.heights?.length) for (const h of item.heights) row.append(button(h + 'p', () => add(h), h === item.heights[0]));
      else row.append(button('Download', () => add(0), true));
      if (allowMp3) row.append(button('MP3', () => add(0, true, 320), false));
    }
    box.append(head, row);
    $('media').append(box);
  }
})();
