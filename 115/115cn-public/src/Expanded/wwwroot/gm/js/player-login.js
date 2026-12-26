'use strict';
const form = document.querySelector('#login');
form.addEventListener('submit', async e => {
 e.preventDefault(); const button=form.querySelector('button'), error=document.querySelector('#error'); button.disabled=true; error.textContent='';
 try { const r=await fetch('/gm/player-login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({account:form.account.value.trim(),password:form.password.value})}); const data=await r.json(); if(!r.ok) throw new Error(data.error || '登录失败'); sessionStorage.setItem('gmPlayerAccountId',String(data.accountId)); location.replace('/gm/ui/v2/index.html'); }
 catch(err){error.textContent=err.message || '连接失败';} finally {button.disabled=false;}
});
