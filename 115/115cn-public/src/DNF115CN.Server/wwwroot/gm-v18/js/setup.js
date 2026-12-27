let setupConfigured = false;
async function saveSetupSilently() {
  // 静默保存连接设置输入框当前值（不刷新页面），供「重新检测」先保存再检测
  const response = await fetch('/api/setup', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-GM-Request': '1' },
    body: JSON.stringify({
      clientDirectory: document.getElementById('setup-client').value.trim(),
      serverAddress: document.getElementById('setup-server').value.trim()
    })
  });
  const result = await response.json();
  if (!response.ok) throw Error(result.error || '保存失败');
  return result;
}
async function runConnectionDiagnose() {
  const list = document.getElementById('setup-diagnose-list'),
        summary = document.getElementById('setup-diagnose-summary'),
        button = document.getElementById('setup-diagnose-btn');
  if (button) button.disabled = true;
  list.innerHTML = '<li class="diag-loading">正在保存当前配置并逐项检测连接…</li>';
  if (summary) summary.textContent = '';
  try {
    await saveSetupSilently();  // 先保存输入框当前配置，确保检测的是最新值
    const response = await fetch('/api/connection/diagnose', { cache: 'no-store' });
    if (!response.ok) throw Error('诊断接口不可用');
    const data = await response.json();
    list.innerHTML = '';
    for (const step of data.steps || []) {
      const icon = step.status === 'ok' ? '✅' : (step.status === 'warn' ? '⚠️' : '❌');
      const cls = 'diag-row diag-' + step.status;
      const li = document.createElement('li');
      li.className = cls;
      li.innerHTML = '<span class="diag-icon">' + icon + '</span><div class="diag-body"><strong>' + step.name + '</strong><div class="hint">' + (step.detail || '') + '</div></div>';
      list.appendChild(li);
    }
    if (summary) summary.textContent = data.summary + '（耗时 ' + data.time + ' ms）';
    if (data.failed && data.failed.length) {
      if (summary) summary.textContent += '｜卡点：' + data.failed.join('、');
    }
  } catch (error) {
    list.innerHTML = '<li class="diag-row diag-fail"><span class="diag-icon">❌</span><div class="diag-body"><strong>保存/检测失败</strong><div class="hint">' + error.message + '</div></div></li>';
  } finally {
    if (button) button.disabled = false;
  }
}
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
  runConnectionDiagnose();
}
document.getElementById('setup-open').onclick=openSetup;
document.getElementById('setup-diagnose-btn').onclick=runConnectionDiagnose;
document.getElementById('setup-pick-root').onclick=async()=>{
  const button=document.getElementById('setup-pick-root'), message=document.getElementById('setup-message');
  button.disabled=true;message.textContent='请在弹出的窗口中选择服务端根目录…';
  try {
    const response=await fetch('/gmtool/pick_server_root',{cache:'no-store'});
    const result=await response.json();
    if(result&&result.ok){
      message.textContent=result.message||'已定位角色库与全量库';
      openSetup();
    }else{
      message.textContent=(result&&result.message)||'未选择（窗口已取消）';
    }
  }catch(error){message.textContent='选择失败：'+error.message;}
  finally{button.disabled=false;}
};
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
document.getElementById('setup-browse').onclick=async()=>{
  const button=document.getElementById('setup-browse'), message=document.getElementById('setup-message');
  button.disabled=true;message.textContent='请在弹出的窗口中选择客户端根目录…';
  try {
    const response=await fetch('/gmtool/pick_client_dir',{cache:'no-store'});
    const result=await response.json();
    if(result&&result.ok){
      document.getElementById('setup-client').value=result.clientDirectory||'';
      message.textContent=result.message||'已选择客户端目录';
    }else{
      message.textContent=(result&&result.message)||'未选择（窗口已取消）';
    }
  }catch(error){message.textContent='选择失败：'+error.message;}
  finally{button.disabled=false;}
};