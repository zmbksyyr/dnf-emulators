let setupConfigured = false;
async function openSetup() {
  const response=await fetch('/api/setup');
  if(!response.ok)return;
  const config=await response.json();
  setupConfigured=config.configured;
  if(config.launcherManaged) { document.getElementById('setup-open').hidden=true; return; }
  document.getElementById('setup-client').value=config.clientDirectory;
  document.getElementById('setup-server').value=config.serverAddress;
  document.getElementById('setup-cancel').hidden=!config.configured;
  const dialog=document.getElementById('setup-dialog');
  if(!dialog.open)dialog.showModal();
}
document.getElementById('setup-open').onclick=openSetup;
document.getElementById('setup-cancel').onclick=()=>document.getElementById('setup-dialog').close();
document.getElementById('setup-dialog').addEventListener('cancel',e=>{if(!setupConfigured)e.preventDefault();});
document.getElementById('setup-form').onsubmit=async e=>{
  e.preventDefault();
  const button=document.getElementById('setup-save'), message=document.getElementById('setup-message');
  button.disabled=true;message.textContent='正在验证客户端目录和服务端连接…';
  try {
    const response=await fetch('/api/setup',{method:'POST',headers:{'Content-Type':'application/json','X-GM-Request':'1'},body:JSON.stringify({clientDirectory:document.getElementById('setup-client').value.trim(),serverAddress:document.getElementById('setup-server').value.trim()})});
    const result=await response.json();
    if(!response.ok)throw Error(result.error||'保存失败');
    location.reload();
  } catch(error){message.textContent=error.message;}finally{button.disabled=false;}
};
let folderCurrent='',folderParent='';
async function browseFolders(path='') {
  const error=document.getElementById('folder-error');error.textContent='';
  try {
    const response=await fetch('/api/client-folders?path='+encodeURIComponent(path));const data=await response.json();
    if(!response.ok)throw Error(data.error||'无法读取目录');
    folderCurrent=data.path;folderParent=data.parent;
    document.getElementById('folder-path').textContent=data.path||'选择磁盘';
    const list=document.getElementById('folder-list');list.replaceChildren();
    for(const directory of data.directories){const b=document.createElement('button');b.type='button';b.textContent=directory.split(/[\\/]/).filter(Boolean).pop()||directory;b.onclick=()=>browseFolders(directory);list.append(b);}
    document.getElementById('folder-select').disabled=!data.path;
    const dialog=document.getElementById('folder-dialog');if(!dialog.open)dialog.showModal();
  }catch(e){error.textContent=e.message;}
}
document.getElementById('setup-browse').onclick=()=>browseFolders();
document.getElementById('folder-up').onclick=()=>browseFolders(folderParent);
document.getElementById('folder-cancel').onclick=()=>document.getElementById('folder-dialog').close();
document.getElementById('folder-select').onclick=()=>{document.getElementById('setup-client').value=folderCurrent;document.getElementById('folder-dialog').close();};
