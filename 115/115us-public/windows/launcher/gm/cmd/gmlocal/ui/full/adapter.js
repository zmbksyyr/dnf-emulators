/* Cloud desktop transport. All native RPC uses the proven single jslog channel. */
(() => {
  'use strict';
  let sequence = 0;
  const pending = new Map(), listeners = new Map();
  const windows = {'win.minimize':'windowMinimize','win.maximize':'windowToggleMaximize','win.close':'windowClose','win.drag':'windowDrag','win.resize':'windowResize'};
  let outstanding = 0;
  async function call(method, params = {}) {
    if(method === 'account.remember') return {ok:true};
    const id = 'full-' + (++sequence);
    if(windows[method]) {
      if(method==='win.close' && outstanding && !window.confirm('操作尚未结束，云端写入可能继续完成。关闭后请按原流水核对，确定关闭？'))return {};
      return JSON.parse(await window.__dfolRpc(JSON.stringify({id:sequence,method:'jslog',params:{msg:`ui|${windows[method]}|${id}|${JSON.stringify(params)}`}})));
    }
    outstanding++;
    try {
      const result = await new Promise((resolve,reject) => {
        // The first PVF/NPK preparation can take minutes; progress arrives separately.
        const isPreview=method==='gm.call'&&params.method==='appearance.preview';
        const isCatalog=method==='gm.call'&&params.method==='items';
        const timer = setTimeout(()=>{
          if(isPreview)call('cancelPreview',{id:params.preview_id}).catch(()=>{});
          if(isCatalog)call('cancelCatalog',{id:params.catalog_id}).catch(()=>{});
          finish(new Error(isPreview?'试穿预览未及时返回，已请求取消；已选时装保留':isCatalog?'本机目录未及时返回，已请求取消；已选搭配保留':'请求超时；云端操作请保留原流水重试，并核对结果'));
        },isPreview?70000:isCatalog?40000:22*60*1000);
        function finish(error,result) {if(!pending.has(id))return;pending.delete(id);clearTimeout(timer);error?reject(error):resolve(result);}
        pending.set(id,finish);
        Promise.resolve(window.__dfolRpc(JSON.stringify({id:sequence,method:'jslog',params:{msg:`ui|${method}|${id}|${JSON.stringify(params)}`}})))
          .then(raw=>{const ack=JSON.parse(raw);if(ack.ok===false)finish(new Error(ack.error||'请求未受理'));}).catch(e=>finish(e));
      });
      if(method==='gm.call' && (params.method==='prepare' || params.method==='overview')) {
        let note=document.getElementById('desktopResourceWarning');
        if(!note){note=document.createElement('p');note.id='desktopResourceWarning';note.className='desktop-local-note';note.setAttribute('role','status');document.getElementById('gmStatus').after(note);}
        note.textContent=(result?.resource_warnings||[]).join('\n');
        note.hidden=!note.textContent;
      }
      return result;
    } finally {outstanding--;}
  }
  window.__dfol = {
    call,
    on(event,fn){if(!listeners.has(event))listeners.set(event,[]);listeners.get(event).push(fn);},
    dispatch({event,payload}) {
      if(event==='rpc.result'){const finish=pending.get(payload.id);if(finish)finish(payload.error?new Error(payload.error):null,payload.result);}
      else for(const fn of listeners.get(event)||[])fn(payload);
    }
  };
  document.addEventListener('DOMContentLoaded',async()=>{
    const status=document.getElementById('gmStatus');
    function error(e){status.hidden=false;status.textContent=e.message;status.dataset.error='true';}
    document.getElementById('desktopSettings').onclick=()=>{
      if(outstanding)return error(new Error('请等待当前操作完成后再切换页面。'));
      location.href='../index.html?quick=1';
    };
    document.getElementById('desktopLogout').onclick=async()=>{
      if(outstanding)return error(new Error('请等待当前操作完成后再退出。'));
      try{await call('logout');location.href='../index.html';}catch(e){error(e);}
    };
    const difficulty=document.getElementById('gmDifficulty');
    const note=document.createElement('p');note.className='desktop-local-note';note.textContent='作用范围：当前电脑所选客户端。此页管理本机规则与 DLL，不修改云服务器的全服难度。';difficulty.prepend(note);
    try{
      const env=await call('init');
      if(!env.logged_in){
        document.getElementById('desktopLogout').textContent='返回登录';
        // Preserve the prepare failure instead of navigating away and hiding it.
        if(status.hidden || status.dataset.error!=='true')error(new Error('登录已失效，请点击“返回登录”重新连接。'));
        return;
      }
      document.getElementById('tbSub').textContent=`云服 ${env.base} · ${env.config.username} · v${env.version}`;
    }catch(e){error(e);}
  });
})();
