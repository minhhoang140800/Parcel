(() => {
  let video, button, hideTimer, updateFrame;
  const isYoutube = /(^|\.)youtube(?:-nocookie)?\.com$/i.test(location.hostname);
  const majorPlayer = element => {
    const box=element.getBoundingClientRect();
    return box.width>=235&&box.height>=125;
  };
  const overlay=document.createElement('div');
  overlay.style.cssText='all:initial;position:fixed;z-index:2147483647;display:none';
  const shadow=overlay.attachShadow({mode:'closed'});
  button=document.createElement('button');
  button.type='button';
  const label=document.createElement('span');
  const icon=document.createElementNS('http://www.w3.org/2000/svg','svg');
  icon.setAttribute('viewBox','0 0 24 24');
  icon.setAttribute('width','15');
  icon.setAttribute('height','15');
  icon.setAttribute('aria-hidden','true');
  icon.style.flexShrink='0';
  const silhouette=document.createElementNS(icon.namespaceURI,'path');
  silhouette.setAttribute('fill','currentColor');
  silhouette.setAttribute('d','M10 2a1 1 0 0 1 1-1h2a1 1 0 0 1 1 1v8h3a.7.7 0 0 1 .53 1.16l-5 5.8a.7.7 0 0 1-1.06 0l-5-5.8A.7.7 0 0 1 7 10h3zM2 16h3v5h14v-5h3v5a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3z');
  icon.append(silhouette);
  label.textContent='Download';
  button.append(icon,label);
  button.style.cssText='display:inline-flex;align-items:center;gap:6px;cursor:pointer;border:0;border-radius:9px;background:#F39278;color:#203739;font:600 13px Segoe UI,sans-serif;padding:8px 12px;box-shadow:0 3px 13px #0003';
  const panel=document.createElement('div');
  panel.hidden=true;
  panel.style.cssText='position:absolute;right:0;top:calc(100% + 5px);min-width:160px;max-width:260px;max-height:270px;overflow:auto;background:#fffcf9;color:#203739;border:1px solid #ead7cc;border-radius:10px;box-shadow:0 6px 18px #0003;padding:5px;font:13px Segoe UI,sans-serif';
  shadow.append(button,panel);
  let generation=0;
  let cached=null;
  function closePanel(){
    generation++;
    panel.hidden=true;
    button.setAttribute('aria-expanded','false');
  }
  button.setAttribute('aria-expanded','false');
  document.addEventListener('pointerdown',e=>{if(e.target!==overlay&&!panel.hidden){closePanel();hide();}},true);
  shadow.addEventListener('keydown',e=>{if(e.key==='Escape'){closePanel();button.focus();}});
  function note(text){
    const item=document.createElement('div');
    item.style.cssText='padding:7px 9px;overflow-wrap:anywhere';
    item.textContent=text;
    panel.replaceChildren(item);
  }
  function choice(text,action){
    const item=document.createElement('button');
    item.type='button';
    item.style.cssText='display:block;width:100%;background:transparent;color:inherit;border:0;text-align:left;border-radius:6px;padding:7px 9px;cursor:pointer;font:inherit';
    item.textContent=text;
    item.onpointerenter=()=>item.style.background='#fbe3d4';
    item.onpointerleave=()=>item.style.background='transparent';
    item.onclick=e=>{if(e.isTrusted)action();};
    panel.append(item);
  }
  function tiktokPost(address){
    try {
      const url=new URL(address,location.href);
      if(/(^|\.)tiktok\.com$/i.test(url.hostname)&&/^\/@[^/]+\/(video|photo)\/\d+/.test(url.pathname))return url.origin+url.pathname;
    } catch {}
    return null;
  }
  function videoAddress(element){
    if(isYoutube)return /^(\/watch|\/shorts\/|\/embed\/|\/live\/)/.test(location.pathname)?{url:location.href,resolve:true}:null;
    const media=element.currentSrc;
    if(/^https?:\/\//i.test(media||''))return {url:media,resolve:/\.(m3u8|mpd)([?#]|$)/i.test(media)};
    if(/(^|\.)tiktok\.com$/i.test(location.hostname)){
      const card=element.closest('article,[data-e2e="recommend-list-item-container"],[data-e2e="feed-video"]');
      const matches=card?[...new Set([...card.querySelectorAll('a[href]')].map(a=>tiktokPost(a.href)).filter(Boolean))]:[];
      const url=tiktokPost(location.href)||(matches.length===1?matches[0]:null);
      return url?{url,resolve:true}:null;
    }
    return {url:location.href,resolve:true};
  }
  function position(){
    if(!video?.isConnected||!majorPlayer(video)){closePanel();overlay.style.display='none';return;}
    const parent=document.fullscreenElement||document.documentElement;
    if(overlay.parentNode!==parent&&parent!==video) parent.append(overlay);
    const r=video.getBoundingClientRect();
    overlay.style.top=Math.max(4,r.top+8)+'px';
    overlay.style.left=Math.max(4,Math.min(innerWidth-8,r.right-8)-overlay.offsetWidth)+'px';
  }
  function hide(){clearTimeout(hideTimer);hideTimer=setTimeout(()=>{if(panel.hidden&&!overlay.matches(':hover')&&!overlay.matches(':focus-within'))overlay.style.display='none';},300);}
  document.addEventListener('pointermove',e=>{
    if(updateFrame)return;
    const x=e.clientX,y=e.clientY;
    updateFrame=requestAnimationFrame(()=>{
      updateFrame=0;
      if(!panel.hidden||overlay.matches(':hover')||overlay.matches(':focus-within'))return;
      const target=document.elementsFromPoint(x,y);
      video=[...document.querySelectorAll('video')].find(v=>{
        if(!majorPlayer(v))return false;
        const b=v.getBoundingClientRect();
        return x>=b.right-165&&x<=b.right+8&&y>=b.top-8&&y<=b.top+65&&target.some(t=>t===v||(t!==document.body&&t!==document.documentElement&&t.contains(v)));
      });
      if(video){
        clearTimeout(hideTimer);
        overlay.style.display='block';position();
      }else hide();
    });
  },{passive:true});
  overlay.addEventListener('pointerleave',hide);
  addEventListener('scroll',position,true);
  addEventListener('resize',position);
  button.addEventListener('click',async e=>{
    if(!e.isTrusted||!video)return;
    if(!panel.hidden){closePanel();return;}
    const request=videoAddress(video);
    const title=document.title;
    panel.hidden=false;
    button.setAttribute('aria-expanded','true');
    const ticket=++generation;
    if(!request){note('Open the individual video post first.');return;}
    async function download(height){
      note('Adding to queue…');
      try{
        const reply=await chrome.runtime.sendMessage({op:'video',...request,title,height});
        if(ticket!==generation)return;
        if(!reply?.ok)throw new Error(reply?.error||'Parcel unavailable');
        note('Added to queue');
        setTimeout(()=>{if(ticket===generation){closePanel();hide();}},1400);
      }catch(error){if(ticket===generation)note(error.message);}
    }
    if(!request.resolve){
      panel.replaceChildren();
      choice(video.videoHeight?video.videoHeight+'p':'Download',()=>download(0));
      return;
    }
    note('Loading resolutions…');
    try {
      let heights;
      if(cached?.url===request.url&&Date.now()-cached.at<120000)heights=cached.heights;
      else {
        const reply=await chrome.runtime.sendMessage({op:'formats',url:request.url});
        if(ticket!==generation)return;
        if(!reply?.ok)throw new Error(reply?.error||'Could not load resolutions.');
        heights=reply.heights;
        if(heights.length)cached={url:request.url,heights,at:Date.now()};
      }
      panel.replaceChildren();
      if(!heights.length){note('No compatible resolutions found.');return;}
      for(const height of heights)choice(height+'p',()=>download(height));
    }catch(error){if(ticket===generation)note(error.message);}
  });
})();
