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
  button.type='button'; button.textContent='↓ Download video';
  button.style.cssText='cursor:pointer;border:0;border-radius:9px;background:#F39278;color:#203739;font:600 13px Segoe UI,sans-serif;padding:8px 12px;box-shadow:0 3px 13px #0003';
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
      button.textContent=reply?.ok?'Added to queue':reply?.error||'Parcel unavailable';
    } catch(e){button.textContent=e.message;}
    setTimeout(()=>{button.disabled=false;button.textContent='↓ Download video';hide();},2300);
  });
})();
