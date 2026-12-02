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
  shadow.append(button);
  function position(){
    if(!video?.isConnected||!majorPlayer(video)){overlay.style.display='none';return;}
    const parent=document.fullscreenElement||document.documentElement;
    if(overlay.parentNode!==parent&&parent!==video) parent.append(overlay);
    const r=video.getBoundingClientRect();
    overlay.style.top=Math.max(4,r.top+8)+'px';
    overlay.style.left=Math.max(4,Math.min(innerWidth-8,r.right-8)-overlay.offsetWidth)+'px';
  }
  function hide(){clearTimeout(hideTimer);hideTimer=setTimeout(()=>{if(!overlay.matches(':hover')&&!overlay.matches(':focus-within'))overlay.style.display='none';},300);}
  document.addEventListener('pointermove',e=>{
    if(updateFrame)return;
    const x=e.clientX,y=e.clientY;
    updateFrame=requestAnimationFrame(()=>{
      updateFrame=0;
      if(overlay.matches(':hover')||overlay.matches(':focus-within'))return;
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
    const media=video.currentSrc;
    const direct=!isYoutube&&/^https?:\/\//i.test(media||'');
    const resolve=!direct||/\.(m3u8|mpd)([?#]|$)/i.test(media);
    const url=direct?media:location.href;
    button.disabled=true;
    try {
      const reply=await chrome.runtime.sendMessage({op:'video',url,title:document.title,resolve});
      label.textContent=reply?.ok?'Added to queue':reply?.error||'Parcel unavailable';
    } catch(e){label.textContent=e.message;}
    setTimeout(()=>{button.disabled=false;label.textContent='Download';hide();},2300);
  });
})();
