using System.Net;

namespace Serve100.Host;

/// <summary>登录前不加载 GM 静态资源，也不向浏览器下发任何存档信息。</summary>
internal static class GmLoginPage
{
    public static string Render(bool prompt,string error)=>Page
        .Replace("{{mode}}",prompt?"login":"setup")
        .Replace("{{hint}}",prompt?"请输入控制台中设置的网页 GM 访问密码。":WebUtility.HtmlEncode(error));

    private const string Page="""
        <!doctype html><html lang="zh-CN"><head>
        <meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>网页 GM 登录 · DNF100</title>
        <style>
        *{box-sizing:border-box}body{margin:0;min-height:100vh;display:grid;place-items:center;padding:16px;color:#f2f5fa;
        font:15px/1.6 "Microsoft YaHei UI",sans-serif;background:radial-gradient(ellipse at 50% 0,#2c394d,#10151f 72%)}
        main{width:min(100%,408px);padding:36px;background:#1b2330;border:1px solid #394659;border-radius:14px;box-shadow:0 24px 56px #070c134d}
        strong{color:#ffcc5d;font-size:13px;letter-spacing:.1em}h1{margin:6px 0 10px;font-size:28px;line-height:1.4}
        p{color:#b8c4d5;margin:0 0 24px;font-size:14px}input,button{width:100%;padding:12px 14px;border-radius:7px;font:inherit}
        input{border:1px solid #495569;background:#131a25;color:inherit;margin-top:8px}input:focus{outline:2px solid #ffcc5d;outline-offset:1px}
        button{background:#ffc442;color:#201b12;cursor:pointer;font-weight:700;border:none}button:hover{background:#ffd576}button:disabled{opacity:.65}
        #error{color:#ffaca9;margin:7px 0;min-height:24px}.login #refresh,.setup form{display:none}
        </style></head><body class="{{mode}}"><main>
        <strong>DNF100</strong><h1>网页 GM</h1><p>{{hint}}</p>
        <form><label>访问密码<input type="password" autocomplete="current-password" maxlength="128" autofocus required></label>
        <p id="error" role="alert"></p><button type="submit">登录</button></form>
        <button type="button" id="refresh">已设置，重新加载</button>
        </main><script>
        document.querySelector('#refresh').onclick=()=>location.reload();
        const form=document.querySelector('form'),input=form.querySelector('input'),button=form.querySelector('button'),error=document.querySelector('#error');
        form.onsubmit=async event=>{
          event.preventDefault();if(button.disabled)return;
          error.textContent='';button.disabled=true;
          try{
            const encoded=btoa(String.fromCharCode(...new TextEncoder().encode(input.value)));
            const res=await fetch('/api/gm/login',{method:'POST',headers:{'X-GM-Request':'1','X-GM-Password':encoded},redirect:'error'});
            if(res.status===204){location.reload();return}
            error.textContent=(await res.json()).error||'登录失败，请重试。';
          }catch{error.textContent='无法连接本机 GM 服务，请检查服务器状态。'}
          finally{button.disabled=false;input.value='';input.focus()}
        };
        </script></body></html>
        """;
}
