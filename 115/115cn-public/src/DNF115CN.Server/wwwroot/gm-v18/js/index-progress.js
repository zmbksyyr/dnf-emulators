(() => {
  const panel=document.createElement('aside');
  panel.className='index-progress';panel.hidden=true;
  panel.setAttribute('role','status');panel.setAttribute('aria-live','polite');
  panel.innerHTML='<strong>正在更新游戏资源</strong><span class="index-stage"></span><progress max="100"></progress><small></small><button type="button" hidden>重试</button>';
  document.body.append(panel);
  const title=panel.querySelector('strong'),stage=panel.querySelector('span'),bar=panel.querySelector('progress'),count=panel.querySelector('small'),retry=panel.querySelector('button');
  let observed=false;
  retry.onclick=async()=>{
    retry.disabled=true;
    try {
      const response=await fetch('/api/resource-progress/retry',{method:'POST',headers:{'X-GM-Request':'1'}});
      if(!response.ok)throw Error('重试失败，请检查客户端配置');
      stage.textContent='正在重新检查资源…';
      progressPolling.refresh();
    }catch(error){stage.textContent=error.message;}
    finally{retry.disabled=false;}
  };
  async function poll(){
    const controller=new AbortController(),timeout=setTimeout(()=>controller.abort(),10000);
    try{
      const response=await fetch('/api/resource-progress',{signal:controller.signal});
      if(!response.ok)throw Error();
      const state=await response.json();
      if(state.state==='building'||state.state==='failed'){
        observed=true;panel.hidden=false;
        title.textContent=state.state==='failed'?'游戏资源更新失败':'正在更新游戏资源';
        stage.textContent=state.stage;retry.hidden=state.state!=='failed';
        if(state.total>0){bar.value=state.completed/state.total*100;count.textContent=`当前步骤 ${state.completed.toLocaleString()} / ${state.total.toLocaleString()}（${Math.floor(bar.value)}%）`;}
        else{bar.removeAttribute('value');count.textContent=state.state==='failed'?'修复资源或重新选择客户端后，可点击重试。':'处理中，请稍候…';}
        bar.hidden=state.state==='failed';
        if(state.state==='failed')return false;
      }else if(state.state==='complete'){
        if(observed){
          title.textContent='游戏资源更新完成';stage.textContent='正在刷新列表…';bar.value=100;bar.hidden=false;count.textContent='';retry.hidden=true;
          setTimeout(()=>location.reload(),600);
        }
        return false;
      }
      return state.state==='idle'?5000:1000;
    }catch(error){if(observed){count.textContent='正在等待连接恢复…';}throw error;}
    finally{clearTimeout(timeout);}
  }
  const progressPolling=GmPolling.create(poll,{interval:1000});
  progressPolling.refresh();
})();
