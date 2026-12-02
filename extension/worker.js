const host = 'com.parcel.downloads';
const http = value => /^https?:\/\//i.test(value || '');
const youtube = value => {
  try { return /(^|\.)youtube(?:-nocookie)?\.com$|^youtu\.be$/i.test(new URL(value).hostname); }
  catch { return false; }
};

async function native(message) {
  const reply = await chrome.runtime.sendNativeMessage(host, message);
  if (!reply?.ok) throw new Error(reply?.error || 'Parcel did not respond.');
  return reply;
}

async function send(url, name, page, video = false, height = 0) {
  if (!http(url)) throw new Error('This address cannot be downloaded.');
  const {folder = ''} = await chrome.storage.local.get('folder');
  return native({op:'download',url,name,page,video,folder,height});
}

const attachments = new Map();
chrome.webRequest.onHeadersReceived.addListener(details => {
  if (details.method === 'GET' && http(details.url)) {
    const headers = Object.fromEntries((details.responseHeaders || []).map(h => [h.name.toLowerCase(),h.value]));
    if (/attachment/i.test(headers['content-disposition'] || '') &&
        !headers['set-cookie'] && !headers['www-authenticate']) {
      attachments.set(details.url,Date.now());
      if(attachments.size>256)attachments.delete(attachments.keys().next().value);
    }
    const type=headers['content-type'] || '';
    const stream=/mpegurl/i.test(type)||/\.m3u8(?:[?#]|$)/i.test(details.url) ||
      /dash\+xml/i.test(type)||/\.mpd(?:[?#]|$)/i.test(details.url);
    const direct=/^video\/mp4/i.test(type) && /\.mp4(?:[?#]|$)/i.test(details.url);
    if(details.tabId>=0 && (stream||direct) && !/googlevideo\.com/i.test(new URL(details.url).hostname))
      record(details.tabId,details.url,stream).catch(()=>{});
  }
}, {urls:['http://*/*','https://*/*']}, ['responseHeaders']);

const mediaKey = tab => 'media:' + tab;
let mediaWrites = Promise.resolve();
function record(tab,url,stream) {
  const work=mediaWrites.catch(()=>{}).then(async()=>{
    const key=mediaKey(tab);
    const entries=(await chrome.storage.session.get(key))[key] || [];
    const next=[{url,stream},...entries.filter(e=>e.url!==url)].slice(0,15);
    await chrome.storage.session.set({[key]:next});
  });
  mediaWrites=work;
  return work;
}
chrome.tabs.onRemoved.addListener(id => chrome.storage.session.remove(mediaKey(id)));
chrome.tabs.onUpdated.addListener((id,change) => {
  if(change.status==='loading') chrome.storage.session.remove(mediaKey(id));
});
chrome.downloads.onCreated.addListener(async item => {
  const {capture=false} = await chrome.storage.local.get('capture');
  const url=item.finalUrl || item.url;
  if(!capture || !http(url) || item.incognito || item.state!=='in_progress') return;
  const seen=attachments.get(url);
  if(!seen || Date.now()-seen>20000) return;
  attachments.delete(url);
  try { await chrome.downloads.pause(item.id); } catch { return; }
  try {
    await send(url,item.filename?.split(/[\\/]/).pop() || '',item.referrer || '');
  } catch {
    await chrome.downloads.resume(item.id).catch(()=>{});
    return;
  }
  await chrome.downloads.cancel(item.id).catch(()=>{});
});
chrome.runtime.onInstalled.addListener(()=>{
  chrome.contextMenus.create({id:'parcel-link',title:'Download with Parcel',contexts:['link']});
});
chrome.contextMenus.onClicked.addListener((info,tab)=>{
  if(info.menuItemId==='parcel-link' && !tab?.incognito)
    send(info.linkUrl,'',info.pageUrl,youtube(info.linkUrl)).catch(async e=>{
      await chrome.action.setBadgeText({text:'!',tabId:tab.id});
      await chrome.action.setTitle({title:e.message,tabId:tab.id});
    });
});
chrome.runtime.onMessage.addListener((msg,sender,respond)=>{
  if(sender.id!==chrome.runtime.id || sender.tab?.incognito) return;
  (async()=>{
    if(msg.op==='ping'||msg.op==='show'||(msg.op==='update'&&!sender.tab))return native({op:msg.op});
    if(msg.op==='video'&&sender.tab&&!http(sender.url))throw new Error('Unsupported page.');
    if(msg.op==='formats'){
      if(!http(msg.url))throw new Error('Invalid video address.');
      return native({op:'formats',url:msg.url});
    }
    if(msg.op==='video')return send(msg.url,String(msg.title||'Video').slice(0,140),sender.tab?.url||msg.page||'',msg.resolve!==false,Number.isInteger(msg.height)?msg.height:0);
    if(msg.op==='media'){
      const [tab]=await chrome.tabs.query({active:true,currentWindow:true});
      if(!tab||tab.incognito)return {ok:true,items:[]};
      const key=mediaKey(tab.id);
      const items=(await chrome.storage.session.get(key))[key] || [];
      return {ok:true,items:youtube(tab.url)?[{url:tab.url,stream:true},...items]:items,page:tab.url||''};
    }
    throw new Error('Unknown action.');
  })().then(respond,e=>respond({ok:false,error:e.message}));
  return true;
});
