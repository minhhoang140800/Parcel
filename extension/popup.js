const $=id=>document.getElementById(id);
const status=text=>{$('status').textContent=text;};
async function send(message,success){
  try{
    const response=await chrome.runtime.sendMessage(message);
    if(!response?.ok)throw new Error(response?.error||'Parcel unavailable.');
    if(success)status(success);
    return response;
  }catch(e){status(e.message);}
}
(async()=>{
  const prefs=await chrome.storage.local.get(['folder','capture']);
  $('folder').value=prefs.folder||'';
  $('capture').checked=prefs.capture===true;
  $('save').onclick=async()=>{
    const folder=$('folder').value.trim();
    if(folder&&!/^[a-z]:\\/i.test(folder)){status('Use an absolute Windows path, such as D:\\Downloads.');return;}
    await chrome.storage.local.set({folder,capture:$('capture').checked});status('Saved for this Chrome profile.');
  };
  $('test').onclick=()=>send({op:'ping'},'Connected to Parcel.');
  $('open').onclick=()=>send({op:'show'},'Parcel opened.');
  $('update').onclick=()=>send({op:'update'},'Continue in Parcel.');
  const media=await send({op:'media'});
  if(!media?.items.length){$('media').textContent='No media detected';return;}
  for(const [index,item] of media.items.entries()){
    const btn=document.createElement('button');
    btn.textContent=(item.stream?'Video stream':'MP4 file')+' '+(index+1);
    btn.title=new URL(item.url).hostname;
    btn.onclick=()=>send({op:'video',url:item.url,page:media.page,resolve:item.stream},'Added to queue.');
    $('media').append(btn);
  }
})();
