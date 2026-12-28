// [115US-NEW:gmtool-5051] 二开新增（上游基线无此文件）
package main

// launcherAdminHTML 是 5051 联网管理后台的单页界面（账号/CDK/公告/概览）。
// 视觉风格：ngx-admin cosmic 暗紫主题（左侧边栏导航 + 深靛卡片 + 紫色高亮）。
// 全部本地资源，无外网依赖；通过 session cookie 认证。
const launcherAdminHTML = `<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>DFO 115US · 服务器管理后台</title>
<style>
:root{
  --bg:#141626; --side:#191c30; --card:#202544; --card2:#1b2039; --line:#2c3157;
  --text:#e8eaf6; --muted:#8a90b8; --accent:#8a63ff; --accent2:#a48bff;
  --green:#00d68f; --red:#ff4d6b; --yellow:#ffd866; --blue:#4aa3ff;
}
*{box-sizing:border-box}
html,body{height:100%}
body{margin:0;font:14px/1.6 "Microsoft YaHei",system-ui,sans-serif;background:var(--bg);color:var(--text)}
::-webkit-scrollbar{width:9px;height:9px}
::-webkit-scrollbar-thumb{background:#31375e;border-radius:5px}
::-webkit-scrollbar-track{background:transparent}

/* ---------- 登录 ---------- */
.login-wrap{max-width:380px;margin:12vh auto;padding:0 16px}
.login-wrap .card{padding:32px 28px}
.login-logo{width:56px;height:56px;border-radius:14px;background:linear-gradient(135deg,#7c5cff,#a45cff);display:flex;align-items:center;justify-content:center;margin:0 auto 14px;box-shadow:0 8px 24px rgba(124,92,255,.35)}
.login-logo svg{width:30px;height:30px}
.login-sub{text-align:center;color:var(--muted);font-size:12px;margin-bottom:18px}

/* ---------- 布局 ---------- */
.layout{display:flex;min-height:100vh}
.sidebar{width:232px;flex-shrink:0;background:var(--side);display:flex;flex-direction:column;position:sticky;top:0;height:100vh;overflow-y:auto;z-index:20}
.brand{display:flex;align-items:center;gap:10px;padding:18px 16px 16px;border-bottom:1px solid rgba(255,255,255,.05)}
.brand-logo{width:36px;height:36px;border-radius:10px;background:linear-gradient(135deg,#7c5cff,#a45cff);display:flex;align-items:center;justify-content:center;flex-shrink:0;box-shadow:0 4px 14px rgba(124,92,255,.35)}
.brand-logo svg{width:20px;height:20px}
.brand-text{font-weight:700;font-size:15px;letter-spacing:.5px}
.brand-text small{display:block;font-weight:400;font-size:11px;color:var(--muted);letter-spacing:0}
.nav{padding:12px 10px;flex:1}
.nav-label{font-size:11px;color:#5d638a;text-transform:uppercase;letter-spacing:1px;padding:12px 10px 6px}
.nav-item{display:flex;align-items:center;gap:10px;padding:9px 12px;border-radius:8px;color:var(--muted);cursor:pointer;font-size:13.5px;margin-bottom:2px;border-left:3px solid transparent;user-select:none}
.nav-item svg{width:17px;height:17px;flex-shrink:0}
.nav-item:hover{color:var(--text);background:rgba(138,99,255,.08)}
.nav-item.active{color:#fff;background:linear-gradient(90deg,rgba(124,92,255,.22),rgba(124,92,255,.06));border-left-color:var(--accent)}
.sidebar-foot{padding:14px;border-top:1px solid rgba(255,255,255,.05)}
.sidebar-foot .ver{color:#5d638a;font-size:11px;text-align:center;margin-bottom:10px}
.content{flex:1;min-width:0;display:flex;flex-direction:column}
header.topbar{display:flex;align-items:center;gap:14px;padding:14px 24px;background:rgba(25,28,48,.7);border-bottom:1px solid rgba(255,255,255,.05);position:sticky;top:0;z-index:10;backdrop-filter:blur(6px)}
.topbar h1{font-size:17px;margin:0;font-weight:600}
.topbar .who{margin-left:auto;color:var(--muted);font-size:12.5px}
.menu-btn{display:none}
main{padding:20px 24px;max-width:1280px;width:100%;margin:0 auto}

/* ---------- 卡片 ---------- */
.card{background:linear-gradient(180deg,#232849,#1e2340);border:1px solid rgba(255,255,255,.05);border-radius:12px;padding:18px;margin-bottom:16px;box-shadow:0 8px 24px rgba(0,0,0,.28)}
.card h3{margin:0 0 12px;font-size:15px;display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.card.accent{border-color:rgba(138,99,255,.45);background:linear-gradient(135deg,rgba(124,92,255,.16),rgba(30,35,64,.9) 55%)}
.stat-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:14px;margin-bottom:16px}
.stat .stat-label{color:var(--muted);font-size:12px;margin-bottom:6px}
.stat .stat-value{font-size:24px;font-weight:700;line-height:1.3}
.stat .hint{margin-top:4px}

/* ---------- 表单 ---------- */
label{display:block;color:var(--muted);font-size:12px;margin-bottom:4px}
input,select,textarea{width:100%;padding:8px 11px;background:#161a30;border:1px solid var(--line);border-radius:8px;color:var(--text);font:inherit}
input:focus,select:focus,textarea:focus{outline:none;border-color:var(--accent);box-shadow:0 0 0 3px rgba(138,99,255,.18)}
textarea{resize:vertical}
button{padding:9px 16px;background:linear-gradient(135deg,#7c5cff,#9a6bff);border:0;border-radius:8px;color:#fff;font:inherit;cursor:pointer;font-weight:600;box-shadow:0 4px 14px rgba(124,92,255,.28)}
button:hover{filter:brightness(1.12)}
button.ghost{background:#2b3158;box-shadow:none;font-weight:400}
button.ghost:hover{background:#343b6b;filter:none}
button.danger{background:linear-gradient(135deg,#ff4d6b,#ff6b8a);box-shadow:0 4px 14px rgba(255,77,107,.25)}
button:disabled{opacity:.5;cursor:default}
button.sm{padding:4px 10px;font-size:12px;border-radius:6px}
.row{display:flex;gap:12px;flex-wrap:wrap}
.row>div{flex:1;min-width:140px}

/* ---------- 表格 ---------- */
table{width:100%;border-collapse:collapse;font-size:13px}
th,td{text-align:left;padding:7px 9px;border-bottom:1px solid rgba(255,255,255,.05)}
th{color:var(--muted);font-weight:500;font-size:12px}
tr:hover td{background:rgba(138,99,255,.06)}
.pill{display:inline-block;padding:1px 9px;border-radius:10px;background:#2b3158;font-size:12px;color:#b9bedd}
.pill.on{background:rgba(0,214,143,.14);color:var(--green)}
.pill.off{background:rgba(255,77,107,.14);color:var(--red)}
.ok{color:var(--green)}.err{color:var(--red)}
.hint{color:var(--muted);font-size:12px;margin-top:8px}
.mono{font-family:Consolas,monospace;font-size:12px}
.scrollbox{max-height:420px;overflow:auto;border:1px solid rgba(255,255,255,.06);border-radius:8px;background:rgba(20,24,44,.5)}
pre{white-space:pre-wrap;word-break:break-all;background:#161a30;border:1px solid rgba(255,255,255,.06);border-radius:8px;padding:10px;font-size:12px;max-height:180px;overflow:auto}
.cdk-empty-row td{text-align:center;padding:20px}
table input,table select{width:auto;min-width:0}
.rewardrow{display:flex;gap:8px;margin-bottom:8px;align-items:center}
.rewardrow input{width:auto;flex:1;min-width:0}
.item-result{padding:4px 8px;border-bottom:1px solid rgba(255,255,255,.05);cursor:pointer;border-radius:6px}
.item-result:hover{background:rgba(138,99,255,.1)}

/* ---------- 消息 ---------- */
#msg{position:fixed;top:14px;right:14px;z-index:99;max-width:420px}
#msg div{padding:10px 16px;border-radius:10px;margin-bottom:8px;background:rgba(0,214,143,.12);color:#b8f5df;border:1px solid rgba(0,214,143,.35);box-shadow:0 6px 20px rgba(0,0,0,.45);backdrop-filter:blur(4px)}
#msg div.err{background:rgba(255,77,107,.12);color:#ffd3dc;border-color:rgba(255,77,107,.4)}

/* ---------- 公告/更新管理（v0.4.0） ---------- */
.stat-chips{display:flex;gap:10px;flex-wrap:wrap;margin-bottom:14px}
.stat-chip{display:flex;align-items:center;gap:8px;background:#1b2039;border:1px solid var(--line);border-radius:9px;padding:6px 14px}
.stat-chip .num{font-size:18px;font-weight:700}
.stat-chip .lb{color:var(--muted);font-size:12px}
.stat-chip.c-event .num{color:var(--yellow)}
.stat-chip.c-hot .num{color:var(--red)}
.stat-chip.c-new .num{color:var(--blue)}
.stat-chip.c-normal .num{color:#b9bedd}
.ann-tag{display:inline-flex;align-items:center;gap:4px;padding:1px 9px;border-radius:10px;font-size:12px;white-space:nowrap}
.ann-tag-event{background:rgba(255,216,102,.14);color:var(--yellow)}
.ann-tag-hot{background:rgba(255,77,107,.14);color:var(--red)}
.ann-tag-new{background:rgba(74,163,255,.14);color:var(--blue)}
.ann-tag-normal{background:rgba(138,144,184,.16);color:#b9bedd}
.adm-status{display:inline-block;padding:1px 9px;border-radius:10px;font-size:12px}
.adm-status.pub{background:rgba(0,214,143,.14);color:var(--green)}
.adm-status.draft{background:rgba(255,216,102,.14);color:var(--yellow)}
.adm-status.off{background:rgba(138,144,184,.16);color:#b9bedd}
.adm-status.repl{background:rgba(138,144,184,.16);color:#b9bedd}
.mask{position:fixed;inset:0;background:rgba(10,12,24,.62);backdrop-filter:blur(3px);display:flex;align-items:flex-start;justify-content:center;z-index:60;padding:6vh 16px}
.mask[hidden]{display:none}
.dialog{background:#202544;border:1px solid var(--line);border-radius:14px;padding:22px;width:660px;max-width:100%;max-height:88vh;overflow:auto;box-shadow:0 18px 50px rgba(0,0,0,.5)}
.dialog h2{margin:0 0 16px;font-size:16px}
.cat-picker{display:grid;grid-template-columns:repeat(4,1fr);gap:8px}
.cat-opt{background:#161a30;border:1px solid var(--line);border-radius:9px;padding:8px;cursor:pointer;display:flex;flex-direction:column;align-items:center;gap:5px;font-weight:400;box-shadow:none}
.cat-opt:hover{filter:none;background:#1a1f3a}
.cat-opt.checked{border-color:var(--accent);background:rgba(138,99,255,.12)}
.cat-opt .co-lb{color:var(--muted);font-size:11px}
.field-row{display:flex;gap:12px}
.field{flex:1;display:block;margin-bottom:12px}
.radio-line{display:flex;gap:8px;align-items:center;padding:5px 0;cursor:pointer;font-size:13.5px;color:var(--text)}
.radio-line input{width:auto;padding:0;background:none;border:none;border-radius:0;box-shadow:none;accent-color:#7c5cff;flex:0 0 auto}
/* 滑动开关（强制校验类设置用） */
.switch-line{display:flex;gap:10px;align-items:center;padding:8px 0;cursor:pointer;font-size:13.5px;color:var(--text)}
.switch-line input{display:none}
.switch-line .slider{width:38px;height:20px;border-radius:999px;background:#2a3052;border:1px solid var(--line);position:relative;transition:background .18s,border-color .18s;flex:0 0 auto}
.switch-line .slider::after{content:"";position:absolute;top:2px;left:2px;width:14px;height:14px;border-radius:50%;background:#8a90b8;transition:left .18s,background .18s}
.switch-line input:checked + .slider{background:rgba(138,99,255,.55);border-color:var(--accent)}
.switch-line input:checked + .slider::after{left:20px;background:#fff}
.switch-line .sw-sub{color:var(--muted);font-size:12px}
.field-label{display:block;color:var(--muted);font-size:12px;margin-bottom:4px}
.field .hint{margin-top:4px}
.row-actions{display:flex;gap:10px;justify-content:flex-end;margin-top:6px}
.upload-zone{border:1.5px dashed var(--line);border-radius:12px;padding:22px;text-align:center;color:var(--muted);cursor:pointer;background:rgba(22,26,48,.5)}
.upload-zone:hover{border-color:var(--accent);color:var(--text)}
.upload-zone .uz-tt{color:var(--text);font-size:13.5px;margin-top:6px}
.upload-zone .uz-sub{font-size:12px;margin-top:4px}
.upload-zone.picked{border-style:solid;border-color:var(--green)}
.radio-row{display:flex;flex-direction:column;gap:10px}
.radio{display:flex;gap:10px;align-items:flex-start;background:#161a30;border:1px solid var(--line);border-radius:10px;padding:12px;cursor:pointer}
.radio:has(input:checked){border-color:var(--accent);background:rgba(138,99,255,.1)}
.radio input{width:auto;margin-top:3px}
.radio .r-tt{font-size:13.5px}
.radio .r-sub{color:var(--muted);font-size:12px;margin-top:2px}

/* ---------- 公告富文本编辑器（公告正文所见即所得） ---------- */
.rte{border:1px solid var(--line);border-radius:9px;background:#161a30;overflow:hidden}
.rte-bar{display:flex;flex-wrap:wrap;gap:4px;align-items:center;padding:6px 8px;border-bottom:1px solid var(--line);background:rgba(27,32,57,.92)}
.rte-btn{background:#2b3158;border:1px solid transparent;color:#c8cbe8;box-shadow:none;font-weight:400;padding:3px 8px;border-radius:6px;font-size:12.5px;min-width:28px;text-align:center}
.rte-btn:hover{background:#343b6b;filter:none}
.rte-sep{width:1px;height:18px;background:var(--line);margin:0 3px}
.rte-bar select{width:auto;padding:3px 6px;font-size:12.5px;border-radius:6px}
.rte-color{width:30px;height:24px;padding:1px;border-radius:6px;cursor:pointer;background:#161a30}
.rte-body{min-height:170px;max-height:46vh;overflow:auto;padding:11px 13px;color:var(--text);font-size:13px;line-height:1.75;outline:none;word-break:break-word}
.rte-body:empty:before{content:attr(data-ph);color:#5d638a}
.rte-body img{max-width:100%;height:auto;border-radius:6px}
.rte-body blockquote{margin:6px 0;padding:4px 12px;border-left:3px solid var(--accent);background:rgba(138,99,255,.08);color:#c9cdf0}
.rte-body ul,.rte-body ol{margin:6px 0;padding-left:22px}
.rte-body h1,.rte-body h2,.rte-body h3{margin:8px 0 4px;line-height:1.4}
.rte-body a{color:var(--blue)}
.rte-body hr{border:0;border-top:1px solid var(--line);margin:10px 0}
.rte-foot{display:flex;align-items:center;gap:10px;margin-top:6px}
.rte-foot .hint{margin:0;flex:1}

@media (max-width:860px){
  .sidebar{position:fixed;left:-240px;transition:left .2s;box-shadow:0 0 40px rgba(0,0,0,.5)}
  .sidebar.open{left:0}
  .menu-btn{display:inline-flex}
  main{padding:14px}
}
</style>
</head>
<body>
<div id="msg"></div>

<div id="loginView" class="login-wrap" style="display:none">
  <div class="card">
    <div class="login-logo"><svg viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M13 2L3 14h7l-1 8 10-12h-7l1-8z"/></svg></div>
    <h3 style="text-align:center;margin:0 0 4px">DFO 115US</h3>
    <div class="login-sub">服务器管理后台</div>
    <div style="margin-bottom:12px"><label>用户名（主GM 为 admin）</label><input id="loginUser" value="admin" autocomplete="username"></div>
    <div style="margin-bottom:16px"><label>密码</label><input id="loginPass" type="password" autocomplete="current-password"></div>
    <button style="width:100%" onclick="doLogin()">登 录</button>
    <div class="hint" style="text-align:center">会话有效期 12 小时</div>
  </div>
</div>

<div id="mainView" class="layout" style="display:none">
  <aside class="sidebar" id="sidebar">
    <div class="brand">
      <div class="brand-logo"><svg viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M13 2L3 14h7l-1 8 10-12h-7l1-8z"/></svg></div>
      <div class="brand-text">DFO 115US<small>服务器管理后台</small></div>
    </div>
    <nav class="nav">
      <div class="nav-label">监控</div>
      <a class="nav-item" href="/wardrobe-admin">时装工坊管理</a>
      <div class="nav-item active" data-tab="overview" onclick="switchTab('overview')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/></svg>
        概览</div>
      <div class="nav-item" data-tab="monitor" onclick="switchTab('monitor')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M22 12h-4l-3 9L9 3l-3 9H2"/></svg>
        在线监控</div>
      <div class="nav-label">运营</div>
      <div class="nav-item" data-tab="accounts" onclick="switchTab('accounts')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
        账号管理</div>
      <div class="nav-item" data-tab="cdk" onclick="switchTab('cdk')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M2 9a3 3 0 0 1 0 6v3a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-3a3 3 0 0 1 0-6V6a2 2 0 0 0-2-2H4a2 2 0 0 0-2 2z"/><path d="M13 5v2"/><path d="M13 17v2"/><path d="M13 11v2"/></svg>
        CDK 管理</div>
      <div class="nav-item" data-tab="announce" onclick="switchTab('announce')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 11l18-5v12L3 14v-3z"/><path d="M11.6 16.8a3 3 0 1 1-5.8-1.6"/></svg>
        公告管理</div>
      <div class="nav-item" data-tab="activities" onclick="switchTab('activities')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="8" width="18" height="4" rx="1"/><path d="M12 8v13"/><path d="M19 12v7a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2v-7"/><path d="M7.5 8a2.5 2.5 0 0 1 0-5C11 3 12 8 12 8s1-5 4.5-5a2.5 2.5 0 0 1 0 5"/></svg>
        活动管理</div>
      <div class="nav-item" data-tab="selfupdate" onclick="switchTab('selfupdate')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="17 8 12 3 7 8"/><line x1="12" y1="3" x2="12" y2="15"/></svg>
        登录器更新</div>
      <div class="nav-item" data-tab="pvfupdate" onclick="switchTab('pvfupdate')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/></svg>
        PVF 更新</div>
      <div class="nav-item" data-tab="clientfiles" onclick="switchTab('clientfiles')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/><line x1="9" y1="15" x2="15" y2="15"/><line x1="9" y1="11" x2="15" y2="11"/></svg>
        客户端文件</div>
      <div class="nav-item" data-tab="droprate" onclick="switchTab('droprate')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 2v4M12 18v4M4.93 4.93l2.83 2.83M16.24 16.24l2.83 2.83M2 12h4M18 12h4M4.93 19.07l2.83-2.83M16.24 7.76l2.83-2.83"/><circle cx="12" cy="12" r="3"/></svg>
        爆率控制</div>
      <div class="nav-label">工具</div>
      <div class="nav-item" data-tab="gmtool" onclick="switchTab('gmtool')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"/></svg>
        GM 工具</div>
      <div class="nav-item" data-tab="bugreport" onclick="switchTab('bugreport')">
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/><polyline points="9 12 11 14 15 10"/></svg>
        Bug 反馈</div>
    </nav>
    <div class="sidebar-foot">
      <div class="ver">DFO 115US Admin</div>
      <button class="ghost" style="width:100%" onclick="doLogout()">退出登录</button>
    </div>
  </aside>

  <div class="content">
    <header class="topbar">
      <button class="menu-btn ghost sm" onclick="toggleSidebar()" style="padding:6px 10px">
        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M3 6h18M3 12h18M3 18h18"/></svg>
      </button>
      <h1 id="pageTitle">概览</h1>
      <span class="who"><span id="whoami"></span></span>
      <span id="srvMeta" class="pill">—</span>
    </header>
    <main>
      <section id="tab-overview">
        <div class="stat-grid">
          <div class="card stat" style="margin:0"><div class="stat-label">服务器状态</div><div class="stat-value" id="ovStatus">载入中…</div><div class="hint">基于本机 7101 端口探测</div></div>
          <div class="card stat" style="margin:0"><div class="stat-label">注册账号</div><div class="stat-value" id="statAcc">—</div><div class="hint">游戏账号总数</div></div>
          <div class="card stat" style="margin:0"><div class="stat-label">CDK 批次</div><div class="stat-value" id="statBatches">—</div><div class="hint" id="statUsed">—</div></div>
          <div class="card stat" style="margin:0"><div class="stat-label">内层 PVF 大小</div><div class="stat-value" id="statPvfSize">—</div><div class="hint" id="ovPvfMeta"></div></div>
        </div>
        <div class="card"><h3>本地修改与统一更新</h3>
          <label class="switch-line"><input type="checkbox" id="skipVersionChecks"><span class="slider"></span> <b>跳过客户端 PVF 与登录器版本检查</b></label>
          <p class="hint">开启后可使用本地修改的 PVF 启动游戏，不提示这两项版本更新。完成上传后关闭此选项，恢复原有检查策略。服务器资源读取和其他客户端文件检查继续生效。</p>
          <button onclick="saveCheckPolicy()">保存检查策略</button> <span id="checkPolicyStatus" class="hint"></span>
        </div>
        <div class="card"><h3>服务器信息 <button class="ghost sm" onclick="loadServerInfo()">刷新</button></h3>
          <p class="hint" style="margin:-4px 0 12px">登录器顶栏展示的服务器名称（保存后登录器下次拉取信息时生效）。原「PVF 校验信息」已弃用：PVF 更新走独立通道的 MD5 认证。</p>
          <div class="row">
            <div style="flex:1"><label>服务器名称</label><input id="srvInfoName" placeholder="如：115US · 阿拉德之怒"></div>
          </div>
          <div style="margin-top:12px"><button onclick="saveServerInfo()">保存服务器信息</button></div>
        </div>
      </section>

      <section id="tab-monitor" style="display:none">
        <div class="stat-grid">
          <div class="card stat" style="margin:0"><div class="stat-label">在线角色</div><div class="stat-value" id="monCount" style="color:var(--green)">—</div><div class="hint">已进入游戏的角色数</div></div>
          <div class="card stat" style="margin:0"><div class="stat-label">网关连接</div><div class="stat-value" id="monConns">—</div><div class="hint">含选角界面中的连接</div></div>
          <div class="card stat" style="margin:0"><div class="stat-label">副本中</div><div class="stat-value" id="monDungeon" style="color:var(--yellow)">—</div><div class="hint">当前在副本内的角色数</div></div>
          <div class="card stat" style="margin:0"><div class="stat-label">数据时间</div><div class="stat-value" id="monTime" style="font-size:16px;line-height:2.1">—</div><div class="hint">每 5 秒自动刷新</div></div>
        </div>
        <div class="card"><h3>在线角色列表 <button class="ghost sm" onclick="loadMonitor()">刷新</button> <span class="hint" style="font-weight:normal" id="monHint"></span></h3>
          <div class="scrollbox" style="max-height:560px"><table><thead><tr>
            <th>角色名</th><th style="width:60px">等级</th><th style="width:110px">职业</th><th style="width:110px">账号</th><th style="width:60px">频道</th><th style="width:170px">位置</th><th style="width:110px">在线时长</th><th style="width:140px">IP</th>
          </tr></thead><tbody id="monRows"><tr class="cdk-empty-row"><td colspan="8" class="hint">载入中…</td></tr></tbody></table></div>
          <div class="hint">位置列：城镇显示「城镇 城镇ID/区域ID」；副本中显示「副本 #副本ID」（含难度在进入时确定）。未进角色的连接（选角界面）不在列表内，仅计入上方「网关连接」。</div>
        </div>
      </section>

      <section id="tab-accounts" style="display:none">
        <div class="card"><h3>授权子 GM</h3>
          <div class="row">
            <div><label>游戏账号名（须已注册）</label><input id="gmUser" placeholder="玩家账号名"></div>
            <div><label>子GM登录密码</label><input id="gmPass" type="password" placeholder="至少 6 位"></div>
            <div><label>权限范围（逗号分隔）</label><input id="gmScope" value="cdk,announcement" title="可选：account cdk announcement mail activities launcher-update pvf-update client-files server-info gmtool monitor"></div>
          </div>
          <div style="margin-top:12px"><button onclick="grantGM()">授权 / 更新</button></div>
          <div class="hint">可选 scope：account（账号查看）、cdk（CDK 管理）、announcement（公告）、mail（邮件发放）、activities（活动管理）、launcher-update（登录器更新）、pvf-update（PVF 更新）、client-files（客户端文件完整性）、server-info（服务器信息）、gmtool（GM 工具）、monitor（在线监控）、drop-rate（爆率控制）。授权与撤销仅主 GM(admin) 可用。</div>
        </div>
        <div class="card"><h3>子 GM 列表</h3>
          <div class="scrollbox"><table id="subgmTable"><thead><tr><th>用户名</th><th>权限范围</th><th>授权人</th><th>状态</th><th></th></tr></thead><tbody></tbody></table></div>
        </div>
        <div class="card"><h3>游戏账号列表</h3>
          <div class="scrollbox"><table id="accTable"><thead><tr><th>ID</th><th>用户名</th><th>已设密码</th><th>角色数</th><th>子GM</th><th>注册时间</th><th></th></tr></thead><tbody></tbody></table></div>
        </div>
      </section>

      <section id="tab-gmtool" style="display:none">
        <!-- 完整 GM 工具入口（gmbridge 反向代理） -->
        <div class="card accent">
          <h3 style="margin-bottom:6px">完整 GM 工具（转职/觉醒/主线/背包/装备发放/宠物/晶体/任务）</h3>
          <div class="hint" style="margin-bottom:12px">功能与启动器内的 GM 工具一致，由独立进程 gmbridge 提供。首次加载需要建立物品索引，可能需 10-30 秒。</div>
          <a href="/gm/" target="_blank" style="display:inline-block;padding:10px 20px;background:linear-gradient(135deg,#7c5cff,#9a6bff);color:#fff;border-radius:8px;text-decoration:none;font-weight:600;box-shadow:0 4px 14px rgba(124,92,255,.3)">在新窗口打开完整 GM 工具 →</a>
          <span class="hint" style="margin-left:12px">建议新窗口打开，便于对照下方快捷操作</span>
        </div>

        <!-- 快捷操作（轻量，无需启动 gmbridge） -->
        <div class="card"><h3>快捷操作（轻量）</h3>
          <div class="row">
            <div style="flex:2"><label>游戏账号名</label><input id="gmToolUser" placeholder="输入游戏账号名回车查询"></div>
            <div style="flex:0;min-width:auto;align-self:end"><button class="ghost" onclick="gmToolSearch()">查询</button></div>
          </div>
          <div id="gmToolAccountBox" style="display:none;margin-top:12px">
            <div class="row">
              <div><label>账号 ID</label><div class="mono" id="gmToolAccId" style="padding:8px 0">—</div></div>
              <div><label>用户名</label><div class="mono" id="gmToolAccName" style="padding:8px 0">—</div></div>
              <div><label>点券余额</label><div class="mono" id="gmToolAccCera" style="padding:8px 0;color:var(--yellow)">—</div></div>
              <div><label>角色数</label><div class="mono" id="gmToolAccChars" style="padding:8px 0">—</div></div>
            </div>
            <div class="row" style="margin-top:14px">
              <div style="flex:2"><label>新密码（至少 6 位）</label><input id="gmToolNewPass" type="password"></div>
              <div style="flex:0;min-width:auto;align-self:end"><button onclick="gmToolSetPassword()">重置密码</button></div>
              <div style="flex:2"><label>新用户名</label><input id="gmToolNewName"></div>
              <div style="flex:0;min-width:auto;align-self:end"><button onclick="gmToolRename()">改名</button></div>
            </div>
            <div class="row" style="margin-top:10px">
              <div style="flex:2"><label>点券数量（正数加 / 负数扣）</label><input id="gmToolCeraAmount" type="number" placeholder="例如 10000"></div>
              <div style="flex:2"><label>发放原因</label><input id="gmToolCeraReason" placeholder="例如：活动补偿"></div>
              <div style="flex:0;min-width:auto;align-self:end"><button onclick="gmToolGrantCera()">发放点券</button></div>
            </div>
          </div>
        </div>

        <!-- 角色列表 -->
        <div class="card" id="gmToolCharCard" style="display:none"><h3>角色列表</h3>
          <div class="scrollbox"><table><thead><tr>
            <th style="width:70px">ID</th><th>角色名</th><th style="width:80px">职业</th><th style="width:80px">等级</th><th style="width:140px">金币</th><th style="width:170px">创建时间</th><th style="width:80px">状态</th><th>操作</th>
          </tr></thead><tbody id="gmToolCharRows"></tbody></table></div>
          <div class="hint">金币/等级改动需要角色重新登录游戏后生效；等级仅改数值不重算属性（如需满属性请游戏内升级）。</div>
        </div>

        <!-- 邮件发放 -->
        <div class="card" id="gmToolMailCard" style="display:none"><h3>发送系统邮件（带附件物品）</h3>
          <div class="row">
            <div style="flex:2"><label>收件角色 ID</label><input id="gmMailCharId" type="number" placeholder="从上方角色列表选择"></div>
            <div><label>邮件标题</label><input id="gmMailTitle" value="GM 发放"></div>
          </div>
          <div style="margin-top:10px"><label>邮件正文</label><textarea id="gmMailBody" rows="3">您好，这是 GM 发放的物品。</textarea></div>
          <h3 style="margin-top:14px">附件物品 <span class="hint" style="font-weight:normal">每件物品一封邮件；金币请用角色行的"设置金币"</span></h3>
          <div class="row">
            <div style="flex:3"><input id="gmMailItemQuery" placeholder="搜索物品名或 ID，回车添加"></div>
            <div style="flex:0;min-width:auto"><button class="ghost sm" onclick="gmMailItemSearch()">搜索</button></div>
            <div style="flex:0;min-width:auto;align-self:center"><span class="hint" id="gmMailItemState"></span></div>
          </div>
          <div id="gmMailItemResults" style="display:none;margin-top:8px"></div>
          <table style="margin-top:10px"><thead><tr><th style="width:110px">物品 ID</th><th>名称</th><th style="width:110px">数量</th><th style="width:60px"></th></tr></thead>
            <tbody id="gmMailItemRows"><tr class="cdk-empty-row"><td colspan="4" class="hint">暂无附件物品</td></tr></tbody>
          </table>
          <div style="margin-top:8px"><button class="ghost sm" onclick="gmMailAddRow()">+ 手动添加一行</button></div>
          <div style="margin-top:14px"><button onclick="gmMailSend()">发送邮件</button> <span class="hint" id="gmMailSendState"></span></div>
        </div>
      </section>

      <section id="tab-bugreport" style="display:none">
        <!-- 统计概览 -->
        <div class="card"><h3>统计概览</h3>
          <div class="row">
            <div style="text-align:center;padding:14px;border-radius:8px;background:rgba(0,0,0,.3);border:1px solid rgba(138,99,255,.15)"><div style="font-size:26px;font-weight:700;line-height:1.3" id="bugStatTotal">—</div><div class="hint">总反馈数</div></div>
            <div style="text-align:center;padding:14px;border-radius:8px;background:rgba(255,120,80,.08);border:1px solid rgba(255,120,80,.2)"><div style="font-size:26px;font-weight:700;line-height:1.3;color:#ff8860" id="bugStatOpen">—</div><div class="hint">待处理</div></div>
            <div style="text-align:center;padding:14px;border-radius:8px;background:rgba(99,220,140,.08);border:1px solid rgba(99,220,140,.2)"><div style="font-size:26px;font-weight:700;line-height:1.3;color:#6ddc8c" id="bugStatResolved">—</div><div class="hint">已解决</div></div>
            <div style="text-align:center;padding:14px;border-radius:8px;background:rgba(120,140,180,.08);border:1px solid rgba(120,140,180,.2)"><div style="font-size:26px;font-weight:700;line-height:1.3;color:#9fb0c8" id="bugStatClosed">—</div><div class="hint">已关闭</div></div>
            <div style="text-align:center;padding:14px;border-radius:8px;background:rgba(0,0,0,.3);border:1px solid rgba(138,99,255,.15)"><div style="font-size:26px;font-weight:700;line-height:1.3" id="bugStatBug">—</div><div class="hint">Bug 反馈</div></div>
            <div style="text-align:center;padding:14px;border-radius:8px;background:rgba(0,0,0,.3);border:1px solid rgba(138,99,255,.15)"><div style="font-size:26px;font-weight:700;line-height:1.3" id="bugStatSug">—</div><div class="hint">建议/功能</div></div>
          </div>
        </div>

        <!-- 筛选 -->
        <div class="card"><h3>筛选</h3>
          <div class="row">
            <div><label>状态</label>
              <select id="bugFStatus"><option value="">全部</option><option value="open">待处理</option><option value="resolved">已解决</option><option value="closed">已关闭</option></select>
            </div>
            <div><label>分类</label>
              <select id="bugFCat"><option value="">全部</option><option value="bug">Bug</option><option value="suggestion">建议</option><option value="question">疑问</option><option value="feature">功能请求</option></select>
            </div>
            <div><label>严重度</label>
              <select id="bugFSev"><option value="">全部</option><option value="critical">紧急</option><option value="high">严重</option><option value="medium">一般</option><option value="low">轻微</option></select>
            </div>
            <div style="flex:2"><label>关键字</label><input id="bugFKw" placeholder="标题/正文/提交者"></div>
            <div style="flex:0;min-width:auto;align-self:end"><button onclick="loadBugReportList()">查询</button></div>
          </div>
        </div>

        <!-- 列表 -->
        <div class="card"><h3>反馈列表</h3>
          <div style="margin-bottom:10px"><button class="ghost sm" onclick="bugRepPrev()">上一页</button>
            <span class="hint" id="bugRepPageInfo" style="margin:0 12px"></span>
            <button class="ghost sm" onclick="bugRepNext()">下一页</button>
            <span class="hint" id="bugRepState" style="margin-left:14px"></span></div>
          <table><thead><tr>
            <th style="width:60px">#</th>
            <th style="width:80px">状态</th>
            <th style="width:70px">分类</th>
            <th style="width:70px">严重度</th>
            <th>标题</th>
            <th style="width:100px">提交者</th>
            <th style="width:140px">时间</th>
            <th style="width:220px">操作</th>
          </tr></thead>
            <tbody id="bugRepRows"><tr class="cdk-empty-row"><td colspan="8" class="hint">加载中…</td></tr></tbody>
          </table>
        </div>

        <!-- 详情弹窗（含自动生成公告选项） -->
        <div class="mask" id="maskBugDetail" hidden>
          <div class="dialog" style="width:780px;max-width:96%">
            <h2 id="bugDetailTitle">反馈详情</h2>
            <p class="hint" id="bugDetailMeta" style="margin:-6px 0 10px"></p>
            <div style="border:1px solid var(--panel-border);border-radius:8px;padding:12px 14px;background:rgba(0,0,0,.3);margin-bottom:12px;max-height:240px;overflow-y:auto" id="bugDetailBody"></div>
            <div id="bugDetailShotWrap" style="display:none;margin-bottom:12px">
              <label>玩家截图</label>
              <img id="bugDetailShot" style="max-width:100%;max-height:280px;border-radius:6px;border:1px solid var(--line)">
            </div>
            <label>解决说明 <span style="color:#ff6b8a">*</span>（将作为更新记录保存，并可自动生成公告）</label>
            <textarea id="bugDetailRes" rows="5" placeholder="写下处理过程或修复说明&#10;&#10;勾选下方选项可自动优化并发布一条公告到登录器首页"></textarea>
            <div style="margin-top:10px;padding:10px 14px;background:rgba(60,50,80,.4);border:1px solid rgba(138,99,255,.25);border-radius:8px">
              <label style="display:flex;align-items:center;gap:8px;cursor:pointer;color:var(--text)"><input type="checkbox" id="bugDetailPub" checked style="width:auto;margin:0">
                <strong>自动生成公告</strong>
              </label>
              <div class="hint" style="margin:6px 0 0;font-size:12px">
                标记"已解决"时，系统将根据报告分类自动优化标题：<br>
                Bug → <code>【已修复】原标题</code> ｜ 建议 → <code>【已采纳】原标题</code> ｜ 功能 → <code>【已更新】原标题</code><br>
                解决说明将作为公告正文直接发布到登录器首页。<br>
                （标记"关闭"时不生成公告）
              </div>
            </div>
            <div class="row-actions" style="margin-top:12px">
              <button class="ghost sm" onclick="bugDetailDelete()" style="color:#ff8860">彻底删除</button>
              <span class="spacer"></span>
              <button onclick="bugDetailClose()">关闭</button>
              <button onclick="bugDetailResolve('closed')">标记关闭（不发公告）</button>
              <button class="btn btn-primary" onclick="bugDetailResolve('resolved')">标记已解决 + 发公告</button>
            </div>
            <span class="hint" id="bugDetailState" style="margin-top:6px"></span>
          </div>
        </div>
      </section>

      <section id="tab-cdk" style="display:none">
        <!-- 新建批次 -->
        <div class="card">
          <h3>新建 CDK 批次 <span class="hint" style="font-weight:normal">奖励以系统邮件+附件发放，可同时附金币；码最多 10 万个</span></h3>
          <div class="row">
            <div style="flex:2"><label>批次名称</label><input id="cdkName" maxlength="64" placeholder="例如：国庆福利礼包"></div>
            <div style="flex:2"><label>备注（仅后台可见）</label><input id="cdkNote" maxlength="200" placeholder="渠道/用途说明"></div>
            <div><label>&nbsp;</label><label style="color:var(--text)"><input type="checkbox" id="cdkEnabled" checked style="width:auto;margin-right:6px">创建后立即启用</label></div>
          </div>
          <div class="row" style="margin-top:10px">
            <div style="flex:2"><label>邮件标题</label><input id="cdkMailTitle" maxlength="60" value="CDK 兑换奖励"></div>
            <div><label>附带金币</label><input id="cdkGold" type="number" min="0" max="2000000000" value="0"></div>
            <div><label>附带点券</label><input id="cdkCera" type="number" min="0" max="2000000000" value="0"></div>
          </div>

          <h3 style="margin-top:18px">奖励物品</h3>
          <div class="row">
            <div style="flex:3"><input id="cdkItemQuery" placeholder="搜索物品名或 ID（物品索引加载后可用），回车添加"></div>
            <div style="flex:0;min-width:auto"><button class="ghost sm" onclick="cdkItemSearch()">搜索</button></div>
            <div style="flex:0;min-width:auto;align-self:center"><span class="hint" id="cdkItemState"></span></div>
          </div>
          <div id="cdkItemResults" style="display:none;margin-top:8px"></div>
          <table style="margin-top:10px"><thead><tr><th style="width:110px">物品 ID</th><th>名称</th><th style="width:110px">数量</th><th style="width:60px"></th></tr></thead>
            <tbody id="cdkRewardRows"><tr class="cdk-empty-row"><td colspan="4" class="hint">还没有奖励物品，可手动输入物品 ID 或用上方搜索添加</td></tr></tbody>
          </table>
          <div style="margin-top:8px"><button class="ghost sm" onclick="cdkAddRewardRow()">+ 手动添加一行</button></div>

          <h3 style="margin-top:18px">兑换码格式</h3>
          <div class="row">
            <div><label>前缀</label><input id="cdkPrefix" maxlength="8" placeholder="如 DFO"></div>
            <div><label>后缀</label><input id="cdkSuffix" maxlength="8"></div>
            <div><label>随机段长度</label><input id="cdkRandomLen" type="number" min="4" max="32" value="12"></div>
            <div><label>分组大小</label><input id="cdkGroupSize" type="number" min="0" max="8" value="4"></div>
            <div><label>字符集</label>
              <select id="cdkCharset">
                <option value="0">去易混字符（无 0/O/1/I/L）</option>
                <option value="1">全部大写字母+数字</option>
                <option value="2">纯数字</option>
              </select>
            </div>
            <div><label>生成数量</label><input id="cdkCount" type="number" min="1" max="100000" value="10"></div>
          </div>

          <h3 style="margin-top:18px">限兑规则</h3>
          <div class="row">
            <div><label>每码可兑次数</label><input id="cdkMaxUses" type="number" min="1" max="100000" value="1"></div>
            <div><label>每账号限兑</label><input id="cdkPerAccount" type="number" min="0" max="100000" value="0"></div>
            <div><label>每角色限兑</label><input id="cdkPerCharacter" type="number" min="0" max="100000" value="0"></div>
            <div style="align-self:end"><span class="hint">0 = 不限制</span></div>
          </div>

          <h3 style="margin-top:18px">有效期 <span class="hint" style="font-weight:normal">留空 = 永久有效（服务器本地时间）</span></h3>
          <div class="row">
            <div><label>生效时间</label><input id="cdkValidFrom" type="datetime-local"></div>
            <div><label>失效时间</label><input id="cdkValidTo" type="datetime-local"></div>
          </div>

          <h3 style="margin-top:18px">角色限制 <span class="hint" style="font-weight:normal">0 / 留空 = 不限制</span></h3>
          <div class="row">
            <div><label>最低等级</label><input id="cdkMinLevel" type="number" min="0" max="255" value="0"></div>
            <div><label>最高等级</label><input id="cdkMaxLevel" type="number" min="0" max="255" value="0"></div>
            <div style="flex:2"><label>职业 ID 列表（逗号分隔，留空=不限）</label><input id="cdkJobs" placeholder="如：0,1,2"></div>
          </div>

          <h3 style="margin-top:18px">游戏内兑换提示</h3>
          <div class="row">
            <div style="flex:0;min-width:auto"><label style="color:var(--text)"><input type="radio" name="cdkAnnounce" value="0" style="width:auto;margin-right:6px">静默</label></div>
            <div style="flex:0;min-width:auto"><label style="color:var(--text)"><input type="radio" name="cdkAnnounce" value="1" checked style="width:auto;margin-right:6px">仅本人系统提示</label></div>
            <div style="flex:0;min-width:auto"><label style="color:var(--muted)"><input type="radio" name="cdkAnnounce" value="2" disabled style="width:auto;margin-right:6px">全服公告（暂不支持）</label></div>
          </div>
          <div style="margin-top:10px"><label>提示文本（支持 {char} {account} {batch} {rewards} 占位符）</label>
            <textarea id="cdkAnnounceText" rows="2">玩家 [{char}] 成功兑换礼包 [{batch}]，奖励已发放。</textarea>
          </div>

          <div style="margin-top:14px"><button onclick="createBatch()">创建批次并生成兑换码</button> <span class="hint" id="cdkCreateState"></span></div>
        </div>

        <!-- 批次列表 -->
        <div class="card"><h3>批次列表 <button class="ghost sm" onclick="loadBatches()">刷新</button></h3>
          <div class="scrollbox"><table id="batchTable"><thead><tr>
            <th>ID</th><th>批次名</th><th>状态</th><th>码数</th><th>已用</th><th>奖励</th><th>限兑</th><th>有效期</th><th>等级</th><th>创建时间</th><th>操作</th>
          </tr></thead><tbody></tbody></table></div>
        </div>

        <!-- 批次详情 -->
        <div class="card" id="cdkDetailCard" style="display:none">
          <h3>批次详情 <span id="cdkDetailTitle"></span>
            <button class="ghost sm" onclick="closeCdkDetail()">关闭</button>
          </h3>
          <div id="cdkDetailMeta" class="hint" style="margin-bottom:10px"></div>
          <div class="row">
            <div style="flex:0;min-width:auto"><button class="ghost sm" id="btnCdkToggle" onclick="cdkToggle()">停用</button></div>
            <div style="flex:0;min-width:auto"><button class="danger sm" onclick="cdkDelete()">删除批次</button></div>
            <div style="flex:0;min-width:auto"><button class="ghost sm" onclick="cdkExport()">导出全部码 (CSV)</button></div>
          </div>

          <h3 style="margin-top:18px">追加生成随机码</h3>
          <div class="row">
            <div><label>追加数量</label><input id="cdkAppendCount" type="number" min="1" max="100000" value="10"></div>
            <div style="flex:0;min-width:auto;align-self:end"><button class="ghost sm" onclick="cdkAppend()">追加生成</button></div>
          </div>

          <h3 style="margin-top:18px">导入自定义码 <span class="hint" style="font-weight:normal">每行一个</span></h3>
          <div class="row">
            <div style="flex:3"><textarea id="cdkImportInput" rows="4" placeholder="VIP2026ABC&#10;MYCODE-8888-XYZZ"></textarea></div>
            <div style="flex:0;min-width:auto;align-self:end"><button class="ghost sm" onclick="cdkImport()">导入</button></div>
          </div>

          <h3 style="margin-top:18px">兑换码列表
            <select id="cdkCodeStatus" style="width:auto;display:inline-block;margin-left:8px">
              <option value="">全部</option>
              <option value="unused">未使用</option>
              <option value="partial">部分使用</option>
              <option value="used">已耗尽</option>
              <option value="disabled">已禁用</option>
            </select>
            <button class="ghost sm" onclick="loadCdkCodes(1)">刷新</button>
          </h3>
          <div class="scrollbox"><table><thead><tr><th>ID</th><th>兑换码</th><th>已用/上限</th><th>状态</th><th>使用者</th><th>使用时间</th></tr></thead>
            <tbody id="cdkCodeRows"></tbody>
          </table></div>
          <div class="row" style="margin-top:8px" id="cdkCodePager"></div>

          <h3 style="margin-top:18px">兑换记录</h3>
          <div class="row">
            <div><label>按码筛选</label><input id="cdkRedCode" placeholder="CDK 模糊匹配"></div>
            <div><label>按账号筛选</label><input id="cdkRedAccount" placeholder="账号模糊匹配"></div>
            <div style="flex:0;min-width:auto;align-self:end"><button class="ghost sm" onclick="loadCdkRedemptions(1)">查询</button></div>
          </div>
          <div class="scrollbox" style="margin-top:10px"><table><thead><tr><th>时间</th><th>兑换码</th><th>账号</th><th>角色</th><th>奖励</th></tr></thead>
            <tbody id="cdkRedRows"></tbody>
          </table></div>
          <div class="row" style="margin-top:8px" id="cdkRedPager"></div>
        </div>
      </section>

      <section id="tab-announce" style="display:none">
        <div class="stat-chips">
          <div class="stat-chip"><span class="num" id="annCntAll">0</span><span class="lb">全部公告</span></div>
          <div class="stat-chip c-event"><span class="num" id="annCntEvent">0</span><span class="lb">活动</span></div>
          <div class="stat-chip c-hot"><span class="num" id="annCntHot">0</span><span class="lb">热点</span></div>
          <div class="stat-chip c-new"><span class="num" id="annCntNew">0</span><span class="lb">最新</span></div>
          <div class="stat-chip c-normal"><span class="num" id="annCntNormal">0</span><span class="lb">常规</span></div>
        </div>
        <div class="card">
          <div style="display:flex;gap:10px;align-items:center;flex-wrap:wrap;margin-bottom:12px">
            <button onclick="annModalOpen(0)">新建公告</button>
            <button class="ghost" onclick="loadAnnouncements()">刷新</button>
            <div style="flex:1"></div>
            <input id="annSearch" placeholder="搜索标题 / 内容…" style="width:220px" oninput="renderAnnouncements()">
            <select id="annStatusFilter" style="width:auto" onchange="renderAnnouncements()">
              <option value="">全部状态</option><option value="published">已发布</option><option value="draft">草稿</option><option value="offline">已下线</option>
            </select>
          </div>
          <div class="scrollbox"><table>
            <thead><tr><th style="width:80px">分类</th><th>标题</th><th style="width:80px">状态</th><th style="width:150px">更新时间</th><th style="width:210px">操作</th></tr></thead>
            <tbody id="annRows"></tbody>
          </table></div>
          <p class="hint" style="margin-top:10px">
            · 公告创建后写入服务端 <b>data/announcements.json</b>，登录器通过 <b>GET /api/launcher/announcements</b> 拉取<br>
            · 分类决定登录器上标题左侧的标签颜色（活动=琥珀 / 热点=红 / 最新=蓝 / 常规=灰）；已发布公告在登录器首页「最新公告」卡显示前 4 条<br>
            · 正文支持<b>富文本</b>：加粗 / 斜体 / 下划线 / 颜色 / 字号 / 对齐 / 列表 / 引用 / 分割线 / 链接 / 配图；配图上传后存到 <b>data/announcement-images/</b>，玩家登录器直接加载，无需外部图床<br>
            · 纯文本老公告照常显示；需要精细排版时可点「源码」直接写 HTML（危险标签会被登录器过滤）
          </p>
        </div>
      </section>

      <section id="tab-activities" style="display:none">
        <div class="card">
          <h3>活动参数总览 <button class="ghost sm" style="margin-left:8px" onclick="loadActivities()">刷新</button>
            <button style="margin-left:auto" onclick="saveActivities()">保存全部</button></h3>
          <div class="hint" id="actHint">改动即刻写入配置；<b>重启网关后生效</b>（活动入口在启动期构造）。标注「部署绑定」的参数保存时会同步更新 configs/pvf-default.json，其余写入 activity-settings.json；清空文本框保存 = 恢复代码默认。</div>
          <div id="actTabs" style="display:flex;flex-wrap:wrap;gap:6px;margin:12px 0" role="tablist"></div>
          <div id="actGroups"></div>
        </div>
      </section>

      <section id="tab-selfupdate" style="display:none">
        <div class="card">
          <h3>当前分发的登录器（data\launcher\DFOplayer.exe） <button class="ghost sm" style="margin-left:auto" onclick="loadSelfUpdate()">刷新</button></h3>
          <p class="hint" style="margin:0 0 12px">发布方式：把新版登录器以 <b>DFOplayer.exe</b> 命名，直接上传替换到服务器 <b>data\launcher\</b> 目录即可，本页信息与玩家登录器自动跟随，无需网页上传。版本号默认读取 exe 文件属性，也可在下方手动定义。</p>
          <div class="scrollbox"><table>
            <thead><tr><th>文件</th><th style="width:110px">版本号（文件属性）</th><th style="width:280px">MD5</th><th style="width:90px">大小</th><th style="width:150px">修改时间</th><th style="width:80px">状态</th></tr></thead>
            <tbody id="selfRows"></tbody>
          </table></div>
          <div class="field-row" style="margin-top:14px">
            <div class="field"><span class="field-label">版本号（手动定义，留空 = 自动读取文件属性）</span><input id="selfVersion" placeholder="例如 0.5.0"><div class="hint">登录器启动时先比对此版本号，不同则触发更新</div></div>
            <div class="field"><span class="field-label">更新说明（可选）</span><input id="selfNotes" placeholder="例如：全新界面、公告系统…"><div class="hint">随版本接口下发给玩家登录器</div></div>
          </div>
          <label class="switch-line" style="margin-top:14px"><input type="checkbox" id="selfForce" checked><span class="slider"></span> <b>强制版本校验</b> <span class="sw-sub">开启后，玩家登录器版本与服务器不一致时禁止启动游戏，必须更新到最新版；关闭则仅提示更新、可跳过（随「保存版本信息」一同生效）</span></label>
          <div class="row-actions"><button onclick="saveSelfMeta()">保存版本信息</button></div>
        </div>
        <div class="card">
          <h3>下载渠道</h3>
          <p class="hint" style="margin:-6px 0 12px">版本号与 MD5 基准始终取自服务器 data\launcher\DFOplayer.exe；下载渠道决定玩家登录器从哪里取文件。</p>
          <div class="field">
            <label class="radio-line"><input type="radio" name="selfChannel" value="server" checked> 服务器直取（默认）—— 玩家登录器从本服务器下载 DFOplayer.exe</label>
            <label class="radio-line"><input type="radio" name="selfChannel" value="custom"> 自定义下载链接 —— 玩家登录器直接从下面填写的地址下载</label>
          </div>
          <div class="field"><span class="field-label">自定义下载链接（支持 exe 直链或 zip 压缩包，登录器自动解压安装）</span><input id="selfCustomURL" placeholder="https://…/DFOplayer.exe 或 https://…/DFOplayer.zip"></div>
          <div class="row-actions"><button onclick="saveSelfMeta()">保存下载渠道</button></div>
          <p class="hint" style="margin-top:10px">说明：使用自定义链接时，链接须托管<b>同一份</b>文件或其 zip 压缩包（压缩包内为 DFOplayer.exe），登录器下载后会按本地重算的 MD5 校验，一致才安装。</p>
        </div>
      </section>

      <section id="tab-pvfupdate" style="display:none">
        <div class="card">
          <h3>服务器 PVF（data\Script.pvf） <button class="ghost sm" style="margin-left:auto" onclick="loadPVFAdmin()">刷新</button></h3>
          <p class="hint" style="margin:0 0 12px">这是登录器 PVF 更新的唯一来源：把新版 Script.pvf 直接替换到服务器 <b>data\</b> 目录即可（与游戏服务端同一份文件），本页信息与玩家登录器自动跟随，无需任何发布操作。版本标识取自文件修改时间。</p>
          <div class="scrollbox"><table>
            <thead><tr><th>文件</th><th style="width:110px">版本标识</th><th style="width:280px">MD5</th><th style="width:90px">大小</th><th style="width:150px">修改时间</th><th style="width:80px">状态</th></tr></thead>
            <tbody id="pvfRows"></tbody>
          </table></div>
          <p class="hint" style="margin-top:10px">说明：MD5 按「大小 + 修改时间」缓存，替换文件后点「刷新」立即重算；玩家登录器打开时自动比对本地 PVF，不一致即下载替换（下载完成后本地重算 MD5，一致才落盘）。</p>
        </div>
        <div class="card">
          <h3>下载渠道</h3>
          <p class="hint" style="margin:-6px 0 12px">版本标识与 MD5 基准始终取自服务器 data\Script.pvf；下载渠道决定玩家登录器从哪里取文件。</p>
          <div class="field">
            <label class="radio-line"><input type="radio" name="pvfChannel" value="server" checked> 服务器直取（默认）—— 玩家登录器从本服务器下载 data\Script.pvf</label>
            <label class="radio-line"><input type="radio" name="pvfChannel" value="custom"> 自定义下载链接 —— 玩家登录器直接从下面填写的地址下载</label>
          </div>
          <div class="field"><span class="field-label">自定义下载链接（支持 pvf 直链或 zip 压缩包，登录器自动解压）</span><input id="pvfCustomURL" placeholder="https://…/Script.pvf 或 https://…/Script.zip"></div>
          <label class="switch-line" style="margin-top:14px"><input type="checkbox" id="pvfForce" checked><span class="slider"></span> <b>强制 PVF 校验</b> <span class="sw-sub">开启后，玩家本地 PVF 与服务器不一致时禁止启动游戏，必须先更新；关闭则仅提示更新、可跳过（随「保存下载渠道」一同生效）</span></label>
          <div class="row-actions"><button onclick="savePVFChannel()">保存下载渠道</button></div>
          <p class="hint" style="margin-top:10px">说明：使用自定义链接时，链接须托管<b>同一份</b> Script.pvf 或其 zip 压缩包（压缩包内为 Script.pvf），登录器下载后会按服务器报出的 MD5 校验，一致才落盘。</p>
        </div>
      </section>

      <section id="tab-clientfiles" style="display:none">
        <div class="card">
          <h3>客户端关键文件完整性 <button class="ghost sm" style="margin-left:auto" onclick="loadClientFilesAdmin()">刷新</button> <button class="ghost sm" onclick="refreshClientFilesMD5()">重算 MD5</button></h3>
          <p class="hint" style="margin:0 0 12px">把客户端侧的<b>非官方内容控制关键文件</b>（DFO.exe、mod 宿主 dinput8.dll、汉化 DLL、.115us-mods 插件等）的 MD5 基准托管到 5051。登录器启动游戏前自动比对本地文件 MD5，不一致则拦截并提示下载基准版本覆盖，防止玩家本地篡改。</p>
          <p class="hint" style="margin:-4px 0 12px">发布方式：把各文件的基准版本放到服务器 <b>data\client-files\</b> 目录，<b>相对路径与玩家客户端目录保持一致</b>（如 data\client-files\DFO.exe、data\client-files\.115us-mods\ChineseInputProbe.dll）。本页自动读取并展示 MD5。</p>
          <div class="scrollbox"><table>
            <thead><tr><th style="width:240px">文件（相对客户端目录）</th><th>说明</th><th style="width:280px">MD5</th><th style="width:90px">大小</th><th style="width:150px">修改时间</th><th style="width:80px">状态</th></tr></thead>
            <tbody id="clientFilesRows"></tbody>
          </table></div>
          <label class="switch-line" style="margin-top:14px"><input type="checkbox" id="cfForce" checked><span class="slider"></span> <b>强制文件校验</b> <span class="sw-sub">开启后，玩家本地文件 MD5 与服务器基准不一致时禁止启动游戏，必须修复；关闭则仅提示、可跳过</span></label>
          <div class="row-actions"><button onclick="saveClientFilesPolicy()">保存校验策略</button></div>
          <p class="hint" style="margin-top:10px">说明：MD5 按「大小 + 修改时间」缓存，替换基准文件后点「重算 MD5」立即刷新缓存。官方运行库（D3DX9、fmod、cef 等）不在管控清单内，玩家可自行替换。</p>
        </div>
      </section>
      <section id="tab-droprate" style="display:none">
        <div class="card">
          <h3>全局爆率</h3>
          <div class="hint" style="margin:0 0 12px">百分比 <b>100 = 1.00 倍</b>，0 = 不改变（等价 1.00 倍）。<br>物品倍率覆盖普通掉落表、副本声明组、小怪专属池、世界掉落、地狱派对。<br>金币倍率同时覆盖金币掉落概率与金币数量。<br>修改后 <b>无需重启网关</b>，约 2 秒自动热生效。</div>
          <div class="field-row">
            <div class="field"><span class="field-label">物品爆率（%）</span><input id="drItemPercent" type="number" placeholder="100" min="0" max="100000" style="width:140px"></div>
            <div class="field"><span class="field-label">金币爆率（%）</span><input id="drGoldPercent" type="number" placeholder="100" min="0" max="100000" style="width:140px"></div>
            <div class="field" style="align-self:flex-end"><button onclick="saveDropRate()">保存全局设置</button></div>
          </div>
        </div>
        <div class="card" style="margin-top:16px">
          <h3>白名单（角色独立设置）</h3>
          <div class="hint" style="margin:0 0 12px">白名单角色的倍率<b>独立生效，覆盖全局设置</b>（即全局不再叠加）。未在白名单的角色使用全局倍率。</div>
          <div class="field-row">
            <div class="field"><span class="field-label">角色名</span><input id="drWName" placeholder="输入游戏角色名" style="width:180px"></div>
            <div class="field"><span class="field-label">物品倍率（%）</span><input id="drWItem" type="number" placeholder="100" min="0" max="100000" style="width:100px"></div>
            <div class="field"><span class="field-label">金币倍率（%）</span><input id="drWGold" type="number" placeholder="100" min="0" max="100000" style="width:100px"></div>
            <div class="field" style="align-self:flex-end"><button onclick="addDropRateWhitelist()">添加/更新</button></div>
          </div>
          <div class="scrollbox" style="margin-top:12px"><table>
            <thead><tr><th>角色名</th><th style="width:100px">角色ID</th><th style="width:100px">物品倍率</th><th style="width:100px">金币倍率</th><th style="width:80px">操作</th></tr></thead>
            <tbody id="drWRows"></tbody>
          </table></div>
        </div>
      </section>
    </main>
  </div>
</div>

<!-- 新建/编辑公告弹窗 -->
<div class="mask" id="annMask" style="display:none">
  <div class="dialog">
    <h2 id="annDlgTitle">新建公告</h2>
    <div class="field"><span class="field-label">公告分类</span>
      <div class="cat-picker" id="annCatPicker">
        <button class="cat-opt checked" data-cat="event" onclick="annPickCat('event')"><span class="ann-tag ann-tag-event">活动</span><span class="co-lb">限时活动 / 福利</span></button>
        <button class="cat-opt" data-cat="hot" onclick="annPickCat('hot')"><span class="ann-tag ann-tag-hot">热点</span><span class="co-lb">版本更新 / 焦点</span></button>
        <button class="cat-opt" data-cat="new" onclick="annPickCat('new')"><span class="ann-tag ann-tag-new">最新</span><span class="co-lb">维护 / 通知</span></button>
        <button class="cat-opt" data-cat="normal" onclick="annPickCat('normal')"><span class="ann-tag ann-tag-normal">常规</span><span class="co-lb">规则 / 长期</span></button>
      </div>
    </div>
    <div class="field"><span class="field-label">标题</span><input id="annDlgTitleInput" maxlength="120" placeholder="例如：周年庆典 · 双倍经验开启"></div>
    <div class="field-row">
      <div class="field"><span class="field-label">生效时间</span><input id="annDlgPublish" placeholder="2026-10-19 12:00（可空 = 立即）"></div>
      <div class="field"><span class="field-label">失效时间（可空 = 长期）</span><input id="annDlgExpire" placeholder="2026-10-26 23:59"></div>
    </div>
    <div class="field"><span class="field-label">正文（富文本：加粗 / 颜色 / 字号 / 对齐 / 列表 / 图片 / 链接，登录器按富文本展示）</span>
      <div class="rte">
        <div class="rte-bar" id="rteBar">
          <button type="button" class="rte-btn" title="加粗 Ctrl+B" onmousedown="event.preventDefault()" onclick="rteCmd('bold')"><b>B</b></button>
          <button type="button" class="rte-btn" title="斜体 Ctrl+I" onmousedown="event.preventDefault()" onclick="rteCmd('italic')"><i>I</i></button>
          <button type="button" class="rte-btn" title="下划线 Ctrl+U" onmousedown="event.preventDefault()" onclick="rteCmd('underline')"><u>U</u></button>
          <button type="button" class="rte-btn" title="删除线" onmousedown="event.preventDefault()" onclick="rteCmd('strikeThrough')"><s>S</s></button>
          <span class="rte-sep"></span>
          <select id="rteFontSize" title="字号（px）" onchange="rteFontSize(this.value);this.selectedIndex=0">
            <option value="">字号</option>
            <option value="12px">12</option><option value="14px">14</option><option value="16px">16</option>
            <option value="18px">18</option><option value="22px">22</option><option value="26px">26</option><option value="34px">34</option>
          </select>
          <span class="rte-sep"></span>
          <input type="color" class="rte-color" id="rteFore" value="#ffd866" title="文字颜色" onmousedown="rteSaveSel()" onchange="rteColor('fore', this.value)">
          <input type="color" class="rte-color" id="rteBack" value="#3a2a66" title="文字底色" onmousedown="rteSaveSel()" onchange="rteColor('back', this.value)">
          <span class="rte-sep"></span>
          <button type="button" class="rte-btn" title="左对齐" onmousedown="event.preventDefault()" onclick="rteCmd('justifyLeft')">左</button>
          <button type="button" class="rte-btn" title="居中" onmousedown="event.preventDefault()" onclick="rteCmd('justifyCenter')">中</button>
          <button type="button" class="rte-btn" title="右对齐" onmousedown="event.preventDefault()" onclick="rteCmd('justifyRight')">右</button>
          <span class="rte-sep"></span>
          <button type="button" class="rte-btn" title="项目符号列表" onmousedown="event.preventDefault()" onclick="rteCmd('insertUnorderedList')">• 列表</button>
          <button type="button" class="rte-btn" title="编号列表" onmousedown="event.preventDefault()" onclick="rteCmd('insertOrderedList')">1. 列表</button>
          <button type="button" class="rte-btn" title="大标题" onmousedown="event.preventDefault()" onclick="rteBlock('h2')">标题</button>
          <button type="button" class="rte-btn" title="引用段落" onmousedown="event.preventDefault()" onclick="rteBlock('blockquote')">引用</button>
          <button type="button" class="rte-btn" title="分割线" onmousedown="event.preventDefault()" onclick="rteCmd('insertHorizontalRule')">分割线</button>
          <span class="rte-sep"></span>
          <button type="button" class="rte-btn" title="插入链接" onmousedown="event.preventDefault()" onclick="rteLink()">链接</button>
          <button type="button" class="rte-btn" title="上传配图（≤5MB，跟随服务器分发）" onmousedown="event.preventDefault();rteSaveSel()" onclick="document.getElementById('annImgFile').click()">图片</button>
          <button type="button" class="rte-btn" title="清除选中文字的格式" onmousedown="event.preventDefault()" onclick="rteCmd('removeFormat')">清除格式</button>
          <button type="button" class="rte-btn" title="插入一段示例富文本，按需修改" onmousedown="event.preventDefault()" onclick="rteDemo()">示例</button>
        </div>
        <div class="rte-body" id="annDlgBody" contenteditable="true" data-ph="公告正文：可直接输入文字；选中文字后用上方按钮设样式；换行用 Enter。" onblur="rteSaveSel()"></div>
        <textarea id="annDlgSource" rows="9" style="display:none" placeholder="HTML 源码"></textarea>
      </div>
      <div class="rte-foot">
        <span class="hint">配图会保存在服务器 data\announcement-images\ 并随公告分发，玩家登录器直接加载；链接固定用系统浏览器打开，不影响登录器。</span>
        <button type="button" class="ghost sm" id="btnRteSource" onclick="rteToggleSource()">源码</button>
      </div>
      <input type="file" id="annImgFile" accept="image/png,image/jpeg,image/gif,image/webp,image/bmp" style="display:none" onchange="rteUploadImage(this)">
    </div>
    <div class="row-actions">
      <button class="ghost" onclick="annDlgSave(false)">存为草稿</button>
      <button class="ghost" onclick="annMaskClose()">取消</button>
      <button onclick="annDlgSave(true)">发布公告</button>
    </div>
  </div>
</div>

<script>
var ME = {username:"", scope:""};

function toast(text, isErr){
  var d = document.createElement("div");
  if(isErr) d.className = "err";
  d.textContent = text;
  document.getElementById("msg").appendChild(d);
  setTimeout(function(){ d.remove(); }, 4000);
}
function api(path, method, body){
  var opt = {method: method||"GET", headers:{}};
  if(body !== undefined){
    opt.headers["Content-Type"] = "application/json";
    opt.body = JSON.stringify(body);
  }
  return fetch(path, opt).then(function(r){
    return r.json().then(function(j){
      if(!r.ok) throw new Error(j.error||("HTTP "+r.status));
      return j;
    });
  });
}
function fmtTime(t){
  if(!t || t.indexOf("0001-01-01")===0) return "—";
  var d = new Date(t);
  return d.toLocaleString("zh-CN",{hour12:false});
}

// ---------- 登录 ----------
function showLogin(){
  document.getElementById("loginView").style.display = "block";
  document.getElementById("mainView").style.display = "none";
}
function showMain(){
  document.getElementById("loginView").style.display = "none";
  document.getElementById("mainView").style.display = "flex";
  document.getElementById("whoami").textContent = ME.username + (ME.scope==="*" ? "（主GM）" : "（子GM: "+ME.scope+"）");
}
function doLogin(){
  api("/api/account/login","POST",{username:document.getElementById("loginUser").value.trim(),password:document.getElementById("loginPass").value})
  .then(function(j){ ME.username=j.username; ME.scope=j.scope; showMain(); loadOverview(); loadAccounts(); loadBatches(); loadAnnouncements(); })
  .catch(function(e){ toast(e.message,true); });
}
function doLogout(){
  api("/api/account/logout","POST",{}).finally(function(){ showLogin(); });
}
document.getElementById("loginPass").addEventListener("keydown",function(e){ if(e.key==="Enter") doLogin(); });

// ---------- 侧边栏导航 ----------
var TAB_TITLES = {overview:"概览", monitor:"在线监控", accounts:"账号管理", cdk:"CDK 管理", gmtool:"GM 工具", announce:"公告管理", activities:"活动管理", selfupdate:"登录器更新", pvfupdate:"PVF 更新", clientfiles:"客户端文件", droprate:"爆率控制", bugreport:"Bug 反馈"};
function switchTab(name){
  document.querySelectorAll(".nav-item").forEach(function(b){ b.classList.toggle("active", b.dataset.tab===name); });
  ["overview","monitor","accounts","cdk","gmtool","announce","activities","selfupdate","pvfupdate","clientfiles","droprate","bugreport"].forEach(function(n){
    document.getElementById("tab-"+n).style.display = (n===name)?"":"none";
  });
  document.getElementById("pageTitle").textContent = TAB_TITLES[name]||name;
  document.getElementById("sidebar").classList.remove("open");
  if(name==="activities" && !window._activitiesLoaded){ loadActivities(); }
  if(name==="selfupdate" && !window._selfLoaded){ loadSelfUpdate(); }
  if(name==="droprate" && !window._droprateLoaded){ loadDropRate(); }
  if(name==="pvfupdate" && !window._pvfLoaded){ loadPVFAdmin(); }
  if(name==="clientfiles" && !window._clientFilesLoaded){ loadClientFilesAdmin(); }
  if(name==="bugreport" && !window._bugRepLoaded){ loadBugReport(); }
  if(name==="monitor"){ startMonitorTimer(); } else { stopMonitorTimer(); }
}
function toggleSidebar(){
  document.getElementById("sidebar").classList.toggle("open");
}

// ---------- 在线监控 ----------
var _monTimer = null;
function startMonitorTimer(){
  stopMonitorTimer();
  loadMonitor();
  _monTimer = setInterval(function(){ loadMonitor(true); }, 5000);
}
function stopMonitorTimer(){
  if(_monTimer){ clearInterval(_monTimer); _monTimer = null; }
}
function fmtDur(sec){
  sec = Math.max(0, Number(sec)||0);
  var h = Math.floor(sec/3600), m = Math.floor((sec%3600)/60), s = Math.floor(sec%60);
  return (h? h+"小时 ":"") + (m? m+"分 ":"") + ((h||m)? "" : s+"秒");
}
function loadMonitor(silent){
  api("/api/monitor/online").then(function(j){
    var rows = document.getElementById("monRows");
    if(!j.available){
      document.getElementById("monCount").textContent = "—";
      document.getElementById("monConns").textContent = "—";
      document.getElementById("monDungeon").textContent = "—";
      document.getElementById("monTime").textContent = "—";
      document.getElementById("monHint").textContent = j.message || "网关未在线";
      rows.innerHTML = '<tr class="cdk-empty-row"><td colspan="8" class="hint">'+esc(j.message||"网关未在线")+'</td></tr>';
      return;
    }
    var dungeon = 0;
    (j.players||[]).forEach(function(p){ if(p.in_dungeon) dungeon++; });
    document.getElementById("monCount").textContent = j.count;
    document.getElementById("monConns").textContent = j.connections;
    document.getElementById("monDungeon").textContent = dungeon;
    document.getElementById("monTime").textContent = j.server_time || "—";
    document.getElementById("monHint").textContent = "";
    if(!j.players || !j.players.length){
      rows.innerHTML = '<tr class="cdk-empty-row"><td colspan="8" class="hint">当前无在线角色</td></tr>';
      return;
    }
    rows.innerHTML = "";
    j.players.forEach(function(p){
      var loc;
      if(p.in_dungeon){
        loc = '<span class="pill" style="background:rgba(255,216,102,.14);color:var(--yellow)">副本 #'+(p.dungeon_id||0)+'</span>';
      } else if(p.selecting_dungeon){
        loc = '<span class="pill" style="background:rgba(74,163,255,.14);color:var(--blue)">选副本中</span>';
      } else {
        loc = '<span class="pill on">城镇</span> <span class="mono">'+p.town+'/'+p.area+'</span>';
      }
      var ip = esc(p.ip||"");
      if(ip.indexOf(":") > 0){ ip = esc(ip.split(":")[0]); }
      var tr = document.createElement("tr");
      tr.innerHTML = "<td><b>"+esc(p.name||"")+"</b></td><td>"+(p.level||0)+"</td>"+
        "<td>"+esc(p.profession_name||("职业 "+p.profession))+"</td>"+
        "<td>"+esc(p.account_name||("ID "+p.account_id))+"</td>"+
        "<td>"+(p.channel||0)+"</td><td>"+loc+"</td>"+
        "<td title=\"登录时间 "+esc(p.connected_since||"")+"\">"+fmtDur(p.online_seconds)+"</td>"+
        "<td class=\"mono\">"+ip+"</td>";
      rows.appendChild(tr);
    });
  }).catch(function(e){
    if(!silent){ toast(e.message,true); }
    document.getElementById("monHint").textContent = e.message;
  });
}

// ---------- 概览 ----------
function loadPvfStat(){
  api("/api/launcher").then(function(j){
    var p = j.pvf || {}, inner = p.inner || {};
    var size = inner.size || inner.Size || 0;
    document.getElementById("statPvfSize").textContent = size ? fmtSize(size) : "—";
  }).catch(function(){ document.getElementById("statPvfSize").textContent = "—"; });
}
function loadCheckPolicy(){
  api('/api/launcher/admin/check-policy').then(function(j){
    document.getElementById('skipVersionChecks').checked=!!j.policy.skip_version_checks;
    document.getElementById('checkPolicyStatus').textContent=j.policy.skip_version_checks?'已跳过两项版本检查':'按原有策略检查';
  }).catch(function(e){document.getElementById('checkPolicyStatus').textContent=e.message;});
}
function saveCheckPolicy(){
  api('/api/launcher/admin/check-policy','POST',{skip_version_checks:document.getElementById('skipVersionChecks').checked}).then(loadCheckPolicy).catch(function(e){alert(e.message);});
}
function loadServerInfo(){
  loadCheckPolicy();
  api("/api/launcher/admin/server-info").then(function(j){
    document.getElementById("srvInfoName").value = (j.info && j.info.name) || "";
  }).catch(function(e){ toast(e.message, true); });
}
function saveServerInfo(){
  api("/api/launcher/admin/server-info/save","POST",{name: document.getElementById("srvInfoName").value})
  .then(function(j){ toast(j.message); })
  .catch(function(e){ toast(e.message, true); });
}
function loadOverview(){
  api("/api/launcher").then(function(j){
    var st = j.status==="online" ? '<span class="pill on" style="font-size:15px">● 在线</span>' : '<span class="pill off" style="font-size:15px">● 离线</span>';
    document.getElementById("ovStatus").innerHTML = st;
    var sm = document.getElementById("srvMeta");
    sm.textContent = j.status==="online" ? "服务器在线" : "服务器离线";
    sm.className = j.status==="online" ? "pill on" : "pill off";
  }).catch(function(e){ document.getElementById("ovStatus").textContent = e.message; });
  loadPvfStat();
  loadServerInfo();
  // 统计
  var acc=0, batches=0, used=0;
  api("/api/account/list").then(function(j){ acc=j.accounts.length; refreshStats(); }).catch(function(){});
  api("/api/cdk/batches").then(function(j){
    batches = j.batches.length;
    j.batches.forEach(function(b){ used+=b.used_count; });
    refreshStats();
  }).catch(function(){});
  function refreshStats(){
    document.getElementById("statAcc").textContent = acc;
    document.getElementById("statBatches").textContent = batches;
    document.getElementById("statUsed").textContent = "已兑换 " + used + " 张";
  }
}

// ---------- 账号 ----------
function loadAccounts(){
  api("/api/account/list").then(function(j){
    var tb = document.querySelector("#accTable tbody"); tb.innerHTML="";
    j.accounts.forEach(function(a){
      var tr = document.createElement("tr");
      var actionBtn = "";
      if(!a.is_sub_gm){
        actionBtn = '<button class="ghost sm" onclick="grantGMSelf(\''+esc(a.username)+'\')">授权GM工具</button>';
      } else {
        actionBtn = '<span class="pill on">已授权</span>';
      }
      tr.innerHTML = "<td>"+a.id+"</td><td>"+esc(a.username)+"</td>"+
        "<td>"+(a.has_password?'<span class="ok">是</span>':'<span class="err">否</span>')+"</td>"+
        "<td>"+a.char_count+"</td>"+
        "<td>"+(a.is_sub_gm?'<span class="pill on">子GM</span>':"")+"</td>"+
        "<td>"+fmtTime(a.created_at)+"</td>"+
        "<td>"+actionBtn+"</td>";
      tb.appendChild(tr);
    });
  }).catch(function(e){ toast(e.message,true); });
  api("/api/account/subgms").then(function(j){
    var tb = document.querySelector("#subgmTable tbody"); tb.innerHTML="";
    (j.subgms||[]).forEach(function(s){
      var tr = document.createElement("tr");
      tr.innerHTML = "<td>"+esc(s.username)+"</td><td>"+esc(s.scope)+"</td><td>"+esc(s.granted_by)+"</td>"+
        "<td>"+(s.active?'<span class="pill on">生效中</span>':'<span class="pill off">已撤销</span>')+"</td>"+
        "<td>"+(s.active?'<button class="danger sm" onclick="revokeGM(\''+esc(s.username)+'\')">撤销</button>':"")+"</td>";
      tb.appendChild(tr);
    });
  }).catch(function(){});
}
function grantGM(){
  api("/api/account/grant-gm","POST",{username:document.getElementById("gmUser").value.trim(),password:document.getElementById("gmPass").value,scope:document.getElementById("gmScope").value.trim()})
  .then(function(j){ toast(j.message); document.getElementById("gmPass").value=""; loadAccounts(); })
  .catch(function(e){ toast(e.message,true); });
}
function revokeGM(u){
  if(!confirm("确认撤销 "+u+" 的子GM权限？")) return;
  api("/api/account/revoke-gm","POST",{username:u})
  .then(function(j){ toast(j.message); loadAccounts(); })
  .catch(function(e){ toast(e.message,true); });
}
function grantGMSelf(u){
  if(!confirm("确认授权 "+u+" 使用 GM 工具？授权后该账号可用游戏密码直接登录 /gm/ 页面。")) return;
  api("/api/account/grant-gm","POST",{username:u,scope:"gm-self"})
  .then(function(j){ toast(j.message); loadAccounts(); })
  .catch(function(e){ toast(e.message,true); });
}

// ---------- CDK ----------
var curBatch = 0;
var curBatchData = null;
var cdkCodePage = 1, cdkCodeSize = 50;
var cdkRedPage = 1, cdkRedSize = 50;

function cdkItemSearch(){
  var q = document.getElementById("cdkItemQuery").value.trim();
  if(!q){ toast("请输入物品名或 ID", true); return; }
  var st = document.getElementById("cdkItemState");
  st.textContent = "搜索中…";
  api("/api/items?q="+encodeURIComponent(q)+"&limit=20").then(function(j){
    st.textContent = j.loading ? "物品索引仍在加载，请稍后重试" : "";
    var box = document.getElementById("cdkItemResults");
    if(!j.items || j.items.length===0){ box.style.display="none"; if(!j.loading) toast("未找到匹配物品", true); return; }
    box.style.display = "";
    box.innerHTML = "";
    j.items.forEach(function(it){
      var d = document.createElement("div");
      d.className = "row item-result";
      d.innerHTML = '<span class="mono" style="width:90px">'+it.id+'</span><span style="flex:1">'+esc(it.name||"")+'</span><span class="hint">'+esc(it.kind||"")+'</span>';
      d.onclick = function(){ cdkAddRewardRow(it.id, it.name||"", 1); box.style.display="none"; };
      box.appendChild(d);
    });
  }).catch(function(e){ st.textContent = ""; toast(e.message, true); });
}
document.addEventListener("keydown", function(e){
  if(e.target && e.target.id==="cdkItemQuery" && e.key==="Enter"){ e.preventDefault(); cdkItemSearch(); }
});

function cdkAddRewardRow(id, name, amount){
  var tb = document.getElementById("cdkRewardRows");
  var empty = tb.querySelector(".cdk-empty-row");
  if(empty) empty.remove();
  var tr = document.createElement("tr");
  tr.innerHTML = '<td><input type="number" class="rw-t" min="1" value="'+(id||"")+'" style="width:100px"></td>'+
    '<td><input class="rw-n" value="'+esc(name||"")+'" placeholder="物品名（可选）"></td>'+
    '<td><input type="number" class="rw-a" min="1" value="'+(amount||1)+'" style="width:90px"></td>'+
    '<td><button class="danger sm" onclick="cdkDelRewardRow(this)">删</button></td>';
  tb.appendChild(tr);
}
function cdkDelRewardRow(btn){
  var tr = btn.parentNode.parentNode;
  var tb = tr.parentNode;
  tr.remove();
  if(tb.children.length===0){
    tb.innerHTML = '<tr class="cdk-empty-row"><td colspan="4" class="hint">还没有奖励物品，可手动输入物品 ID 或用上方搜索添加</td></tr>';
  }
}

function collectCdkRewards(){
  var rows = document.querySelectorAll("#cdkRewardRows tr:not(.cdk-empty-row)");
  var rewards = [];
  for(var i=0;i<rows.length;i++){
    var t = parseInt(rows[i].querySelector(".rw-t").value, 10);
    var a = parseInt(rows[i].querySelector(".rw-a").value, 10);
    if(!t || t<=0 || !a || a<=0){ return {err:"第 "+(i+1)+" 行奖励的物品ID或数量无效"}; }
    rewards.push({template:t, amount:a, title:"", body:""});
  }
  return {rewards: rewards};
}

function parseNum(id, dflt){
  var v = parseInt(document.getElementById(id).value, 10);
  return isNaN(v) ? dflt : v;
}

function createBatch(){
  var name = document.getElementById("cdkName").value.trim();
  if(!name){ toast("批次名称不能为空", true); return; }
  var rw = collectCdkRewards();
  if(rw.err){ toast(rw.err, true); return; }
  var gold = parseNum("cdkGold", 0);
  var cera = parseNum("cdkCera", 0);
  if(rw.rewards.length===0 && gold<=0 && cera<=0){ toast("奖励物品、金币与点券不能同时为空", true); return; }
  var mode = 0;
  var radios = document.getElementsByName("cdkAnnounce");
  for(var i=0;i<radios.length;i++) if(radios[i].checked){ mode = parseInt(radios[i].value,10); break; }
  var body = {
    name: name,
    note: document.getElementById("cdkNote").value,
    rewards: rw.rewards,
    gold: gold,
    cera: cera,
    mail_title: document.getElementById("cdkMailTitle").value,
    count: parseNum("cdkCount", 10),
    max_uses: parseNum("cdkMaxUses", 1),
    per_account: parseNum("cdkPerAccount", 0),
    per_character: parseNum("cdkPerCharacter", 0),
    valid_from: document.getElementById("cdkValidFrom").value,
    valid_to: document.getElementById("cdkValidTo").value,
    min_level: parseNum("cdkMinLevel", 0),
    max_level: parseNum("cdkMaxLevel", 0),
    jobs: document.getElementById("cdkJobs").value,
    announce_mode: mode,
    announce_style: 1,
    announce_text: document.getElementById("cdkAnnounceText").value,
    code_prefix: document.getElementById("cdkPrefix").value,
    code_suffix: document.getElementById("cdkSuffix").value,
    random_len: parseNum("cdkRandomLen", 12),
    group_size: parseNum("cdkGroupSize", 4),
    charset: parseNum("cdkCharset", 0),
    enabled: document.getElementById("cdkEnabled").checked
  };
  document.getElementById("cdkCreateState").textContent = "创建中…";
  api("/api/cdk/batches","POST",body).then(function(j){
    document.getElementById("cdkCreateState").textContent = "";
    toast(j.message+"（批次 #"+j.batch_id+"）");
    loadBatches();
    cdkViewDetail(j.batch_id);
  }).catch(function(e){
    document.getElementById("cdkCreateState").textContent = "";
    toast(e.message, true);
  });
}

function loadBatches(){
  api("/api/cdk/batches").then(function(j){
    var tb = document.querySelector("#batchTable tbody"); tb.innerHTML="";
    (j.batches||[]).forEach(function(b){
      var rw = (b.rewards||[]).map(function(x){ return x.template+"x"+x.amount; }).join(", ");
      if(b.gold>0){ rw = (rw? rw+" + ":"") + "金币 "+b.gold; }
      if(b.cera>0){ rw = (rw? rw+" + ":"") + "点券 "+b.cera; }
      var st = b.enabled ? '<span class="pill on">启用</span>' : '<span class="pill off">停用</span>';
      var limit = b.max_uses+"/"+(b.per_account||"∞")+"/"+(b.per_character||"∞");
      var valid = "";
      if(b.valid_from) valid += fmtTime(b.valid_from).substring(0,10);
      valid += " ~ ";
      if(b.valid_to) valid += fmtTime(b.valid_to).substring(0,10);
      if(valid===" ~ ") valid = "永久";
      var level = (b.min_level||0)+"~"+(b.max_level||0);
      var tr = document.createElement("tr");
      tr.innerHTML = "<td>"+b.id+"</td><td>"+esc(b.name)+"</td><td>"+st+"</td>"+
        "<td>"+b.count+"</td><td>"+b.used_count+"</td>"+
        "<td class='mono' style='max-width:200px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap' title='"+esc(rw)+"'>"+esc(rw||"—")+"</td>"+
        "<td class='mono'>"+limit+"</td>"+
        "<td style='font-size:12px'>"+valid+"</td>"+
        "<td>"+level+"</td>"+
        "<td>"+fmtTime(b.created_at)+"</td>"+
        "<td><button class='ghost sm' onclick='cdkViewDetail("+b.id+")'>详情</button></td>";
      tb.appendChild(tr);
    });
  }).catch(function(e){ toast(e.message,true); });
}

function cdkViewDetail(id){
  api("/api/cdk/batch?id="+id).then(function(j){
    curBatch = id;
    curBatchData = j.batch;
    var b = j.batch;
    document.getElementById("cdkDetailCard").style.display = "";
    document.getElementById("cdkDetailTitle").textContent = "#"+b.id+" "+b.name;
    var lines = [];
    lines.push("状态: " + (b.enabled?"启用":"停用"));
    if(b.note) lines.push("备注: " + b.note);
    lines.push("码数: " + b.count + " / 已兑换: " + b.used_count);
    lines.push("码格式: 前缀[" + (b.code_prefix||"") + "] 长度" + b.random_len + " 分组" + b.group_size + " 后缀[" + (b.code_suffix||"") + "]");
    lines.push("限兑: 单码 " + b.max_uses + " 次 / 每账号 " + (b.per_account||"∞") + " / 每角色 " + (b.per_character||"∞"));
    if(b.valid_from || b.valid_to){
      lines.push("有效期: " + (b.valid_from?fmtTime(b.valid_from):"") + " ~ " + (b.valid_to?fmtTime(b.valid_to):""));
    }
    if(b.min_level>0 || b.max_level>0) lines.push("等级: " + b.min_level + " ~ " + (b.max_level||"∞"));
    if(b.jobs) lines.push("职业: " + b.jobs);
    if(b.gold>0) lines.push("附带金币: " + b.gold);
    if(b.cera>0) lines.push("附带点券: " + b.cera);
    if(b.announce_mode===1 && b.announce_text) lines.push("提示: " + b.announce_text);
    document.getElementById("cdkDetailMeta").textContent = lines.join("  ·  ");
    document.getElementById("btnCdkToggle").textContent = b.enabled ? "停用" : "启用";
    cdkCodePage = 1; cdkRedPage = 1;
    loadCdkCodes(1);
    loadCdkRedemptions(1);
    document.getElementById("cdkDetailCard").scrollIntoView({behavior:"smooth"});
  }).catch(function(e){ toast(e.message, true); });
}
function closeCdkDetail(){
  document.getElementById("cdkDetailCard").style.display = "none";
  curBatch = 0; curBatchData = null;
}
function cdkToggle(){
  if(!curBatchData) return;
  var next = !curBatchData.enabled;
  api("/api/cdk/batch/toggle","POST",{id:curBatch, enabled:next}).then(function(){
    toast(next?"已启用":"已停用");
    loadBatches(); cdkViewDetail(curBatch);
  }).catch(function(e){ toast(e.message, true); });
}
function cdkDelete(){
  if(!curBatchData) return;
  if(!confirm("确认删除批次 #"+curBatch+" "+curBatchData.name+"？此操作不可恢复，已有兑换记录时将被拒绝。")) return;
  api("/api/cdk/batch/delete","POST",{id:curBatch}).then(function(){
    toast("已删除"); closeCdkDetail(); loadBatches();
  }).catch(function(e){ toast(e.message, true); });
}
function cdkExport(){
  if(!curBatch) return;
  var status = document.getElementById("cdkCodeStatus").value;
  window.open("/api/cdk/batch/export?id="+curBatch+(status?("&status="+status):""), "_blank");
}
function cdkAppend(){
  var n = parseNum("cdkAppendCount", 0);
  if(n<=0){ toast("追加数量必须为正数", true); return; }
  api("/api/cdk/batch/append","POST",{id:curBatch, count:n}).then(function(j){
    toast("已追加 "+j.added+" 个码"); loadBatches(); cdkViewDetail(curBatch);
  }).catch(function(e){ toast(e.message, true); });
}
function cdkImport(){
  var text = document.getElementById("cdkImportInput").value;
  var lines = text.split(/\r?\n/).map(function(s){ return s.trim(); }).filter(function(s){ return s; });
  if(lines.length===0){ toast("码列表为空", true); return; }
  api("/api/cdk/batch/import","POST",{id:curBatch, codes:lines}).then(function(j){
    toast("导入成功 "+j.inserted+" 个，跳过重复 "+j.skipped+" 个");
    document.getElementById("cdkImportInput").value = "";
    loadBatches(); cdkViewDetail(curBatch);
  }).catch(function(e){ toast(e.message, true); });
}

function loadCdkCodes(page){
  if(!curBatch) return;
  cdkCodePage = page || 1;
  var status = document.getElementById("cdkCodeStatus").value;
  var url = "/api/cdk/codes/paged?batch_id="+curBatch+"&page="+cdkCodePage+"&size="+cdkCodeSize;
  if(status) url += "&status="+status;
  api(url).then(function(j){
    var tb = document.getElementById("cdkCodeRows"); tb.innerHTML="";
    (j.codes||[]).forEach(function(c){
      var st = "";
      if(c.status==="disabled") st = '<span class="pill off">禁用</span>';
      else if(c.status==="used") st = '<span class="pill off">已耗尽</span>';
      else if(c.uses>0) st = '<span class="pill" style="background:rgba(255,216,102,.14);color:#ffd866">部分使用</span>';
      else st = '<span class="pill on">未使用</span>';
      var tr = document.createElement("tr");
      tr.innerHTML = "<td>"+c.id+"</td><td class='mono'>"+esc(c.code)+"</td>"+
        "<td>"+c.uses+" / "+(curBatchData? curBatchData.max_uses : "?")+"</td>"+
        "<td>"+st+"</td>"+
        "<td>"+esc(c.used_by||"—")+"</td><td>"+fmtTime(c.used_at)+"</td>";
      tb.appendChild(tr);
    });
    renderPager("cdkCodePager", j.total, cdkCodePage, cdkCodeSize, loadCdkCodes);
  }).catch(function(e){ toast(e.message, true); });
}
function loadCdkRedemptions(page){
  if(!curBatch) return;
  cdkRedPage = page || 1;
  var code = document.getElementById("cdkRedCode").value.trim();
  var acc = document.getElementById("cdkRedAccount").value.trim();
  var url = "/api/cdk/redemptions?batch_id="+curBatch+"&page="+cdkRedPage+"&size="+cdkRedSize;
  if(code) url += "&code="+encodeURIComponent(code);
  if(acc) url += "&account="+encodeURIComponent(acc);
  api(url).then(function(j){
    var tb = document.getElementById("cdkRedRows"); tb.innerHTML="";
    (j.redemptions||[]).forEach(function(r){
      var rw = (r.rewards||[]).map(function(x){ return x.template+"x"+x.amount; }).join(", ");
      var tr = document.createElement("tr");
      tr.innerHTML = "<td>"+fmtTime(r.redeemed_at)+"</td><td class='mono'>"+esc(r.code)+"</td>"+
        "<td>"+esc(r.account)+"</td><td>"+esc(r.character)+"</td>"+
        "<td class='mono'>"+esc(rw)+"</td>";
      tb.appendChild(tr);
    });
    renderPager("cdkRedPager", j.total, cdkRedPage, cdkRedSize, loadCdkRedemptions);
  }).catch(function(e){ toast(e.message, true); });
}

function renderPager(elId, total, page, size, cb){
  var el = document.getElementById(elId);
  var pages = Math.max(1, Math.ceil(total/size));
  var html = '<span class="hint">共 '+total+' 条 · '+pages+' 页 · 当前 '+page+'</span>';
  if(page>1) html += ' <button class="ghost sm" onclick="(' + cb.name + ')('+(page-1)+')">上一页</button>';
  if(page<pages) html += ' <button class="ghost sm" onclick="(' + cb.name + ')('+(page+1)+')">下一页</button>';
  el.innerHTML = html;
}

// ---------- 公告（列表式 CRUD） ----------
var ANN_CATS = {event:["活动","ann-tag-event"],hot:["热点","ann-tag-hot"],new:["最新","ann-tag-new"],normal:["常规","ann-tag-normal"]};
var ANN_STATUS = {published:["已发布","pub"],draft:["草稿","draft"],offline:["已下线","off"]};
var annItems = [];
var annDlgID = 0, annDlgCat = "event";

function loadAnnouncements(){
  api("/api/launcher/announcement/list").then(function(j){
    annItems = j.items||[];
    renderAnnouncements();
  }).catch(function(e){ toast(e.message,true); });
}
function renderAnnouncements(){
  var q = (document.getElementById("annSearch").value||"").toLowerCase();
  var sf = document.getElementById("annStatusFilter").value;
  var cnt = {all:annItems.length,event:0,hot:0,new:0,normal:0};
  annItems.forEach(function(it){ if(cnt[it.category]!==undefined) cnt[it.category]++; });
  document.getElementById("annCntAll").textContent = cnt.all;
  document.getElementById("annCntEvent").textContent = cnt.event;
  document.getElementById("annCntHot").textContent = cnt.hot;
  document.getElementById("annCntNew").textContent = cnt.new;
  document.getElementById("annCntNormal").textContent = cnt.normal;
  var rows = annItems.filter(function(it){
    if(sf && it.status!==sf) return false;
    if(q && (it.title||"").toLowerCase().indexOf(q)<0 && (it.body||"").toLowerCase().indexOf(q)<0) return false;
    return true;
  });
  var tb = document.getElementById("annRows");
  if(!rows.length){ tb.innerHTML = '<tr class="cdk-empty-row"><td colspan="5" class="hint">暂无公告，点击「新建公告」创建第一条</td></tr>'; return; }
  var html = "";
  rows.forEach(function(it){
    var cat = ANN_CATS[it.category]||["常规","ann-tag-normal"];
    var st = ANN_STATUS[it.status]||[it.status,"off"];
    var statusBtn = it.status==="published"
      ? '<button class="ghost sm" onclick="annSetStatus('+it.id+',\'offline\')">下线</button>'
      : '<button class="ghost sm" onclick="annSetStatus('+it.id+',\'published\')">发布</button>';
    var period = "";
    if(it.publish_at || it.expire_at){
      period = "有效期 " + (it.publish_at||"立即") + " ~ " + (it.expire_at||"长期");
    } else if(it.status==="published"){ period = "长期生效"; }
    html += '<tr>'
      + '<td><span class="ann-tag '+cat[1]+'">'+cat[0]+'</span></td>'
      + '<td><div class="tt">'+esc(it.title)+'</div><div class="hint" style="margin:0">'+esc(period)+'</div></td>'
      + '<td><span class="adm-status '+st[1]+'">'+st[0]+'</span></td>'
      + '<td class="muted" style="font-size:12px">'+esc(it.updated_at||"—")+(it.updated_by?'<div class="hint" style="margin:0">'+esc(it.updated_by)+'</div>':'')+'</td>'
      + '<td><div style="display:flex;gap:6px;flex-wrap:wrap">'
      + '<button class="ghost sm" onclick="annModalOpen('+it.id+')">编辑</button> '
      + statusBtn + ' '
      + '<button class="ghost sm" style="color:var(--red)" onclick="annDelete('+it.id+')">删除</button>'
      + '</div></td></tr>';
  });
  tb.innerHTML = html;
}
function annPickCat(c){
  annDlgCat = c;
  document.querySelectorAll("#annCatPicker .cat-opt").forEach(function(b){ b.classList.toggle("checked", b.dataset.cat===c); });
}
function annMaskClose(){ document.getElementById("annMask").style.display = "none"; }
function annModalOpen(id){
  annDlgID = id;
  var it = null;
  if(id>0){ annItems.forEach(function(x){ if(x.id===id) it=x; }); }
  document.getElementById("annDlgTitle").textContent = id>0 ? "编辑公告 #"+id : "新建公告";
  annPickCat(it ? it.category : "event");
  document.getElementById("annDlgTitleInput").value = it ? it.title : "";
  document.getElementById("annDlgPublish").value = it ? (it.publish_at||"") : "";
  document.getElementById("annDlgExpire").value = it ? (it.expire_at||"") : "";
  rteSetHTML(it ? it.body : "");
  document.getElementById("annMask").style.display = "flex";
}
function annDlgSave(publish){
  var payload = {
    id: annDlgID,
    category: annDlgCat,
    title: document.getElementById("annDlgTitleInput").value.trim(),
    body: rteGetHTML(),
    status: publish ? "published" : "draft",
    publish_at: document.getElementById("annDlgPublish").value.trim(),
    expire_at: document.getElementById("annDlgExpire").value.trim()
  };
  if(!payload.title){ toast("公告标题不能为空", true); return; }
  api("/api/launcher/announcement/save","POST",payload)
  .then(function(j){ toast(j.message); annMaskClose(); loadAnnouncements(); })
  .catch(function(e){ toast(e.message,true); });
}
function annSetStatus(id,status){
  api("/api/launcher/announcement/status","POST",{id:id,status:status})
  .then(function(j){ toast(j.message); loadAnnouncements(); })
  .catch(function(e){ toast(e.message,true); });
}
function annDelete(id){
  if(!confirm("确定删除公告 #"+id+"？删除后不可恢复。")) return;
  api("/api/launcher/announcement/delete","POST",{id:id})
  .then(function(j){ toast(j.message); loadAnnouncements(); })
  .catch(function(e){ toast(e.message,true); });
}

// ---------- 公告富文本编辑器 ----------
// 用 contenteditable + execCommand 实现所见即所得；正文以 HTML 存进 announcements.json，
// 登录器侧再做一遍标签白名单清洗后才渲染，所以这里不做转义，只把明显的脏东西去掉。
var rteSavedRange = null, rteSourceMode = false;

function rteEditor(){ return document.getElementById("annDlgBody"); }
function rteSaveSel(){
  var ed = rteEditor();
  if(!ed || document.activeElement !== ed) return;
  var sel = window.getSelection();
  if(sel && sel.rangeCount){
    var r = sel.getRangeAt(0);
    if(ed.contains(r.commonAncestorContainer)) rteSavedRange = r.cloneRange();
  }
}
document.addEventListener("selectionchange", rteSaveSel);
function rteRestoreSel(){
  var ed = rteEditor();
  if(!ed) return;
  ed.focus();
  if(!rteSavedRange) return;
  if(!ed.contains(rteSavedRange.commonAncestorContainer)){ rteSavedRange = null; return; }
  var sel = window.getSelection();
  sel.removeAllRanges();
  sel.addRange(rteSavedRange);
}
function rteCmd(cmd, val){
  if(rteSourceMode){ toast("请先切回「所见即所得」再排版", true); return; }
  rteRestoreSel();
  try { document.execCommand("styleWithCSS", false, true); } catch(e){}
  document.execCommand(cmd, false, val === undefined ? null : val);
  rteSaveSel();
}
function rteBlock(tag){ rteCmd("formatBlock", tag); }
function rteFontSize(px){
  if(!px) return;
  var units = {"12px":"1","14px":"2","16px":"3","18px":"4","22px":"5","26px":"6","34px":"7"};
  rteCmd("fontSize", units[px] || "3");
  rteFontFixed();
}
function rteColor(kind, color){
  if(!color) return;
  rteCmd(kind === "back" ? "hiliteColor" : "foreColor", color);
  rteFontFixed();
}
function rteLink(){
  rteRestoreSel();
  var url = prompt("链接地址（必须以 http:// 或 https:// 开头）", "https://");
  if(!url) return;
  url = url.trim();
  if(!/^https?:\/\//i.test(url)){ toast("链接需以 http:// 或 https:// 开头", true); return; }
  rteCmd("createLink", url);
}
// rteFontFixed 把浏览器生成的 <font size/color> 统一成 <span style>，便于登录器白名单渲染
function rteFontFixed(){
  var ed = rteEditor();
  if(!ed) return;
  var units = {"1":"12px","2":"14px","3":"16px","4":"18px","5":"22px","6":"26px","7":"34px"};
  ed.querySelectorAll("font").forEach(function(f){
    var span = document.createElement("span");
    for(var i=0;i<f.attributes.length;i++){
      var n = f.attributes[i].name.toLowerCase(), v = f.attributes[i].value;
      if(n === "size"){ span.style.fontSize = units[v] || "16px"; }
      else if(n === "color"){ span.style.color = v; }
      else if(n === "style"){ span.setAttribute("style", v); }
    }
    while(f.firstChild) span.appendChild(f.firstChild);
    f.parentNode.replaceChild(span, f);
  });
}
function rteClean(){
  var ed = rteEditor();
  rteFontFixed();
  ed.querySelectorAll("script,iframe,object,embed,link,meta,style,form,input,button").forEach(function(n){ n.remove(); });
  ed.querySelectorAll("*").forEach(function(n){
    for(var i=n.attributes.length-1;i>=0;i--){
      var a = n.attributes[i], name = a.name.toLowerCase();
      if(name.indexOf("on") === 0){ n.removeAttribute(a.name); }
      else if((name === "href" || name === "src") && /^\s*javascript:/i.test(a.value)){ n.removeAttribute(a.name); }
    }
  });
}
function rteInsertHTML(html){
  if(rteSourceMode){ toast("请先切回「所见即所得」再插入", true); return; }
  rteRestoreSel();
  document.execCommand("insertHTML", false, html);
  rteSaveSel();
}
function rteToggleSource(){
  var ed = rteEditor(), src = document.getElementById("annDlgSource"), bar = document.getElementById("rteBar");
  if(!rteSourceMode){
    rteClean();
    src.value = ed.innerHTML;
    ed.style.display = "none"; bar.style.display = "none";
    src.style.display = "block"; src.focus();
    rteSourceMode = true;
    document.getElementById("btnRteSource").textContent = "所见即所得";
    toast("已切到源码模式：可直接编辑 HTML");
  } else {
    ed.innerHTML = src.value;
    src.style.display = "none"; ed.style.display = "block"; bar.style.display = "flex";
    rteSourceMode = false;
    document.getElementById("btnRteSource").textContent = "源码";
  }
}
function rteSetHTML(html){
  rteSourceMode = false;
  rteSavedRange = null;
  var ed = rteEditor(), src = document.getElementById("annDlgSource"), bar = document.getElementById("rteBar");
  src.value = ""; src.style.display = "none";
  ed.style.display = "block"; ed.innerHTML = html || "";
  bar.style.display = "flex";
  document.getElementById("btnRteSource").textContent = "源码";
}
function rteGetHTML(){
  var ed = rteEditor(), src = document.getElementById("annDlgSource");
  if(rteSourceMode){ ed.innerHTML = src.value; }
  rteClean();
  var html = ed.innerHTML.replace(/&nbsp;/g, " ").trim();
  if(html === "<br>" || html === "<div><br></div>" || html === "<p><br></p>") return "";
  return html;
}
function rteDemo(){
  if(rteSourceMode){ rteToggleSource(); }
  rteEditor().innerHTML =
    '<h2 style="color:#ffd866">周年庆典 · 双倍经验开启</h2>' +
    '<p>活动时间：<b>10 月 20 日 12:00 ~ 10 月 27 日 23:59</b></p>' +
    '<ul><li>全副本经验 <span style="color:#ffd866">×2</span></li>' +
    '<li>深渊派对门票掉率提升</li>' +
    '<li>累计在线 2 小时可领 <span style="color:#00d68f">+10 强化券</span></li></ul>' +
    '<hr>' +
    '<p style="text-align:center">（此处点工具栏「图片」上传活动海报）</p>' +
    '<p>详情见 <a href="https://www.example.com">活动专题页</a></p>';
  toast("已插入示例内容，可直接修改");
}
function rteUploadImage(input){
  var f = input.files && input.files[0];
  input.value = "";
  if(!f) return;
  if(f.size > 5*1024*1024){ toast("图片过大（≤5MB）", true); return; }
  var fd = new FormData();
  fd.append("file", f);
  fetch("/api/launcher/announcement/image/upload", {method:"POST", body:fd})
  .then(function(r){ return r.json().then(function(j){ if(!r.ok) throw new Error(j.error||("HTTP "+r.status)); return j; }); })
  .then(function(j){
    rteInsertHTML('<img src="' + j.url + '" style="max-width:100%">');
    toast("配图已插入，保存公告后玩家即可看到");
  })
  .catch(function(e){ toast("配图上传失败：" + e.message, true); });
}

// ---------- 登录器更新管理 ----------
function fmtSize(n){
  if(!n) return "—";
  if(n>=1073741824) return (n/1073741824).toFixed(2)+" GB";
  if(n>=1048576) return (n/1048576).toFixed(1)+" MB";
  return Math.round(n/1024)+" KB";
}
// ---------- 登录器更新管理（直读 data/launcher/DFOplayer.exe，无网页上传） ----------
function loadSelfUpdate(){
  api("/api/launcher/admin/selfupdate").then(function(j){
    window._selfLoaded = true;
    var tb = document.getElementById("selfRows");
    var c = j.current;
    if(!c){
      tb.innerHTML = '<tr class="cdk-empty-row"><td colspan="6" class="hint">未找到 data\\launcher\\DFOplayer.exe —— 把新版登录器以 DFOplayer.exe 命名放到服务器 data\\launcher\\ 目录即可</td></tr>';
    } else {
      var v = (j.meta && j.meta.version) ? j.meta.version + "（手动定义）" : (c.version || "（未读取到，请手动定义）");
      tb.innerHTML = '<tr><td><div class="tt">'+esc(c.path)+'</div><div class="hint" style="margin:0">登录器下载来源（直读本文件）</div></td>'
        +'<td><b>'+esc(v)+'</b></td><td><span class="mono">'+esc(c.md5)+'</span></td>'
        +'<td>'+fmtSize(c.size)+'</td><td class="muted" style="font-size:12px">'+esc(c.updated_at)+'</td>'
        +'<td><span class="adm-status pub">就绪</span></td></tr>';
    }
    var m = j.meta || {};
    document.getElementById("selfVersion").value = m.version || "";
    document.getElementById("selfNotes").value = m.notes || "";
    document.getElementById("selfCustomURL").value = m.custom_url || "";
    document.getElementById("selfForce").checked = (m.force_update === undefined) ? true : !!m.force_update;
    var ch = m.channel === "custom" ? "custom" : "server";
    document.querySelectorAll('input[name="selfChannel"]').forEach(function(el){ el.checked = (el.value===ch); });
  }).catch(function(e){ toast(e.message, true); });
}
function saveSelfMeta(){
  var ch = "server";
  document.querySelectorAll('input[name="selfChannel"]').forEach(function(el){ if(el.checked) ch = el.value; });
  api("/api/launcher/admin/selfupdate/meta","POST",{
    version: document.getElementById("selfVersion").value,
    notes: document.getElementById("selfNotes").value,
    channel: ch,
    custom_url: document.getElementById("selfCustomURL").value,
    force_update: document.getElementById("selfForce").checked
  })
  .then(function(j){ toast(j.message); loadSelfUpdate(); })
  .catch(function(e){ toast(e.message, true); });
}

// ---------- PVF 更新管理（只读：直读 data/Script.pvf，无网页发布） ----------
function loadPVFAdmin(){
  api("/api/launcher/admin/pvf").then(function(j){
    window._pvfLoaded = true;
    var tb = document.getElementById("pvfRows");
    var c = j.current;
    if(!c){
      tb.innerHTML = '<tr class="cdk-empty-row"><td colspan="6" class="hint">未找到 data\\Script.pvf —— 请把新版 Script.pvf 放到服务器 data 目录（与游戏服务端同一份）</td></tr>';
    } else {
      tb.innerHTML = '<tr><td><div class="tt">'+esc(c.path)+'</div><div class="hint" style="margin:0">登录器下载来源（直读本文件）</div></td>'
        +'<td><b>'+esc(c.version)+'</b></td><td><span class="mono">'+esc(c.md5)+'</span></td>'
        +'<td>'+fmtSize(c.size)+'</td><td class="muted" style="font-size:12px">'+esc(c.updated_at)+'</td>'
        +'<td><span class="adm-status pub">就绪</span></td></tr>';
    }
    var ch = (j.channel && j.channel.channel === "custom") ? "custom" : "server";
    document.querySelectorAll('input[name="pvfChannel"]').forEach(function(el){ el.checked = (el.value===ch); });
    document.getElementById("pvfCustomURL").value = (j.channel && j.channel.custom_url) || "";
    document.getElementById("pvfForce").checked = (!j.channel || j.channel.force_check === undefined) ? true : !!j.channel.force_check;
  }).catch(function(e){ toast(e.message, true); });
}
function savePVFChannel(){
  var ch = "server";
  document.querySelectorAll('input[name="pvfChannel"]').forEach(function(el){ if(el.checked) ch = el.value; });
  api("/api/launcher/admin/pvf/channel","POST",{
    channel: ch,
    custom_url: document.getElementById("pvfCustomURL").value,
    force_check: document.getElementById("pvfForce").checked
  })
  .then(function(j){ toast(j.message); })
  .catch(function(e){ toast(e.message, true); });
}

// ---------- 客户端文件完整性管理（只读：直读 data/client-files/，无网页上传） ----------
function loadClientFilesAdmin(){
  api("/api/launcher/admin/client-files").then(function(j){
    window._clientFilesLoaded = true;
    document.getElementById("cfForce").checked = (j.force === undefined) ? true : !!j.force;
    var tb = document.getElementById("clientFilesRows");
    var list = j.files || [];
    if(list.length === 0){
      tb.innerHTML = '<tr class="cdk-empty-row"><td colspan="6" class="hint">暂无受控文件</td></tr>';
      return;
    }
    var html = "";
    list.forEach(function(f){
      var status = f.present
        ? '<span class="adm-status pub">已托管</span>'
        : '<span class="adm-status draft">未放置</span>';
      html += '<tr><td><div class="tt">'+esc(f.path)+'</div></td>'
        +'<td class="muted" style="font-size:12px">'+esc(f.desc||"")+'</td>'
        +'<td><span class="mono">'+esc(f.md5||"—")+'</span></td>'
        +'<td>'+(f.present?fmtSize(f.size):"—")+'</td>'
        +'<td class="muted" style="font-size:12px">'+esc(f.updated_at||"—")+'</td>'
        +'<td>'+status+'</td></tr>';
    });
    tb.innerHTML = html;
  }).catch(function(e){ toast(e.message, true); });
}
function refreshClientFilesMD5(){
  api("/api/launcher/admin/client-files/refresh","POST",{})
  .then(function(j){ toast(j.message); loadClientFilesAdmin(); })
  .catch(function(e){ toast(e.message, true); });
}
function saveClientFilesPolicy(){
  api("/api/launcher/admin/client-files/policy","POST",{
    force: document.getElementById("cfForce").checked
  })
  .then(function(j){ toast(j.message); })
  .catch(function(e){ toast(e.message, true); });
}

// ---------- 爆率控制 ----------
function loadDropRate(){
  api("/api/drop-rate").then(function(j){
    window._droprateLoaded = true;
    document.getElementById("drItemPercent").value = j.item_percent||"";
    document.getElementById("drGoldPercent").value = j.gold_percent||"";
    var tb = document.getElementById("drWRows");
    var list = j.whitelist||[];
    if(list.length===0){ tb.innerHTML='<tr class="cdk-empty-row"><td colspan="5" class="hint">暂无白名单</td></tr>'; return; }
    var html = "";
    list.forEach(function(w){
      html += '<tr><td><div class="tt">'+esc(w.name||"ID:"+w.character_id)+'</div></td>'
        +'<td class="muted mono">'+w.character_id+'</td>'
        +'<td class="mono">'+(w.item_percent||100)+'%</td>'
        +'<td class="mono">'+(w.gold_percent||100)+'%</td>'
        +'<td><button class="ghost sm" onclick="removeDropRateWhitelist('+w.character_id+')">移除</button></td></tr>';
    });
    tb.innerHTML = html;
  }).catch(function(e){ toast(e.message,true); });
}
function saveDropRate(){
  var item = Number(document.getElementById("drItemPercent").value)||0;
  var gold = Number(document.getElementById("drGoldPercent").value)||0;
  api("/api/drop-rate/save","POST",{item_percent:item,gold_percent:gold})
  .then(function(j){ toast(j.message); loadDropRate(); })
  .catch(function(e){ toast(e.message,true); });
}
function addDropRateWhitelist(){
  var name = document.getElementById("drWName").value.trim();
  var item = Number(document.getElementById("drWItem").value)||0;
  var gold = Number(document.getElementById("drWGold").value)||0;
  if(!name){ toast("请输入角色名", true); return; }
  api("/api/drop-rate/whitelist","POST",{character_name:name,item_percent:item,gold_percent:gold})
  .then(function(j){ toast(j.message); document.getElementById("drWName").value=""; loadDropRate(); })
  .catch(function(e){ toast(e.message,true); });
}
function removeDropRateWhitelist(id){
  api("/api/drop-rate/whitelist/remove","POST",{character_id:id})
  .then(function(j){ toast(j.message); loadDropRate(); })
  .catch(function(e){ toast(e.message,true); });
}

// ---------- 活动管理 ----------
var activeActivityGroup = "fatigue";
function selectActivityGroup(id){
  activeActivityGroup = id;
  document.querySelectorAll(".act-group").forEach(function(el){el.style.display = el.dataset.group===id ? "" : "none";});
  document.querySelectorAll(".act-tab").forEach(function(el){var on=el.dataset.group===id;el.classList.toggle("ghost",!on);el.setAttribute("aria-selected",String(on));});
}
function loadActivities(){
  api("/api/launcher/activities").then(function(j){
    window._activitiesLoaded = true;
    var locked = j.locked||{}, settings = j.settings||{};
    var html = "", tabs = "";
    (j.groups||[]).forEach(function(g){
      tabs += '<button type="button" role="tab" class="act-tab ghost sm" data-group="'+esc(g.id)+'">'+esc(g.name)+'</button>';
      html += '<div class="card act-group" role="tabpanel" data-group="'+esc(g.id)+'"><h3>'+esc(g.name)+'</h3><div class="hint" style="margin:-6px 0 10px">'+esc(g.desc)+'</div>';
      (g.items||[]).forEach(function(p){
        var val = (p.env in settings) ? settings[p.env] : "";
        var isLocked = p.env in locked;
        var effVal = isLocked ? locked[p.env] : (val!=="" ? val : p.default);
        var on = effVal!=="" && effVal!=="0" && String(effVal).toLowerCase()!=="off" && String(effVal).toLowerCase()!=="false";
        var control = "";
        if(p.type==="bool"){
          control = '<select class="act-input" data-env="'+esc(p.env)+'">'
            + '<option value="1"'+(on?' selected':'')+'>'+(p.env==="DFO_DUNGEON_TICKET_FREE"?'开启免票（不扣门票）':'开启')+'</option>'
            + '<option value="0"'+(!on?' selected':'')+'>'+(p.env==="DFO_DUNGEON_TICKET_FREE"?'正常扣票（默认）':'关闭')+'</option></select>';
        }else if(p.type==="int"){
          control = '<input class="act-input" data-env="'+esc(p.env)+'" type="number" value="'+esc(effVal)+'">';
        }else{
          control = '<input class="act-input" data-env="'+esc(p.env)+'" type="text" value="'+esc(effVal)+'" placeholder="'+esc(p.hint||"")+'">';
        }
        var state = isLocked
          ? ' <span class="pill" style="background:#3a2f18;color:#ffd866">部署绑定</span>'
          : (val!=="" ? ' <span class="pill on">已配置</span>' : ' <span class="pill">默认</span>');
        html += '<div style="display:flex;gap:14px;align-items:flex-start;padding:10px 0;border-bottom:1px solid rgba(255,255,255,.05)">'
          + '<div style="flex:1;min-width:0"><div style="font-size:13.5px">'+esc(p.label)+'</div>'
          + '<div class="hint" style="margin:2px 0 0">'+esc(p.desc)+'</div>'
          + '<div class="hint" style="margin:2px 0 0;color:#5d638a">'+esc(p.env)+' · 默认 '+(p.default===""?"(空)":esc(p.default))+'</div></div>'
          + '<div style="width:180px;flex-shrink:0">'+control+state+'</div></div>';
      });
      html += '</div>';
    });
    document.getElementById("actGroups").innerHTML = html || '<div class="hint">编目为空。</div>';
    document.getElementById("actTabs").innerHTML = tabs;
    document.querySelectorAll(".act-tab").forEach(function(el){el.onclick=function(){selectActivityGroup(el.dataset.group);};});
    document.querySelectorAll(".act-input").forEach(function(el){el.dataset.original=el.value;});
    selectActivityGroup(activeActivityGroup);
    document.getElementById("actHint").textContent = j.restart_hint||"";
  }).catch(function(e){ toast(e.message,true); });
}
function saveActivities(){
  var settings = {};
  document.querySelectorAll(".act-input").forEach(function(el){
    if(el.value!==el.dataset.original) settings[el.dataset.env] = el.value;
  });
  if(!Object.keys(settings).length){toast("没有需要保存的改动");return;}
  api("/api/launcher/activities/set","POST",{settings:settings})
  .then(function(j){
    var extra = j.profile_applied>0 ? "（含部署绑定 "+j.profile_applied+" 项，已同步 pvf-default.json）" : "";
    var other = (j.keys||[]).some(function(k){return k!=="DFO_FATIGUE_FREE" && k!=="DFO_DUNGEON_TICKET_FREE";});
    var tail = other ? "；其他活动参数请重启网关后生效。" : "";
    if(j.hot){
      tail += j.hot.applied
        ? "；免疲劳已即时下发网关，无需重启。"
        : "；免疲劳热下发未成功（"+(j.hot.error||"网关未在线")+"），该项重启网关后生效。";
    }
    if(j.ticket_hot){
      tail += j.ticket_hot.applied
        ? "；门票设置已下发，下一次入场或再次挑战生效。"
        : "；门票设置已保存，下发失败（"+(j.ticket_hot.error||"网关未在线")+"），需重启网关后生效。";
    }
    toast("已保存 "+j.saved+" 个活动参数"+extra+tail);
    loadActivities();
  })
  .catch(function(e){ toast(e.message,true); });
}

function esc(s){ return String(s==null?"":s).replace(/[&<>"']/g,function(c){return{"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c];}); }

// ---------- GM 工具 ----------
var gmToolAccount = null; // {id, username}

function gmToolSearch(){
  var u = document.getElementById("gmToolUser").value.trim();
  if(!u){ toast("请输入账号名", true); return; }
  api("/api/gm/account/find?username="+encodeURIComponent(u)).then(function(j){
    gmToolAccount = {id: j.account_id, username: j.username};
    document.getElementById("gmToolAccId").textContent = j.account_id;
    document.getElementById("gmToolAccName").textContent = j.username;
    document.getElementById("gmToolAccCera").textContent = j.cera.toLocaleString();
    document.getElementById("gmToolAccountBox").style.display = "";
    return api("/api/gm/characters?account_id="+j.account_id).then(function(c){
      gmToolRenderChars(c);
    });
  }).catch(function(e){ toast(e.message, true); });
}
document.addEventListener("keydown", function(e){
  if(e.target && e.target.id==="gmToolUser" && e.key==="Enter"){ e.preventDefault(); gmToolSearch(); }
});

function gmToolRenderChars(j){
  document.getElementById("gmToolAccCera").textContent = j.cera.toLocaleString();
  document.getElementById("gmToolAccChars").textContent = j.count;
  var tb = document.getElementById("gmToolCharRows");
  tb.innerHTML = "";
  if(!j.characters || j.characters.length===0){
    tb.innerHTML = '<tr class="cdk-empty-row"><td colspan="8" class="hint">该账号暂无角色</td></tr>';
  } else {
    j.characters.forEach(function(c){
      var tr = document.createElement("tr");
      var statusHtml = c.deleted_at ? '<span class="pill off">已删</span>' : '<span class="pill on">正常</span>';
      tr.innerHTML = '<td class="mono">'+c.id+'</td><td>'+esc(c.name)+'</td>'+
        '<td class="mono">'+c.profession+'</td>'+
        '<td class="mono">'+c.level+'</td>'+
        '<td class="mono">'+c.gold.toLocaleString()+'</td>'+
        '<td class="mono" style="font-size:11px">'+fmtTime(c.created_at)+'</td>'+
        '<td>'+statusHtml+'</td>'+
        '<td><button class="ghost sm" onclick="gmToolEditLevel('+c.id+','+c.level+')">等级</button> '+
        '<button class="ghost sm" onclick="gmToolEditGold('+c.id+','+c.gold+')">金币</button> '+
        '<button class="ghost sm" onclick="gmToolPickChar('+c.id+',\''+esc(c.name).replace(/'/g,"\\'")+'\')">发邮件</button></td>';
      tb.appendChild(tr);
    });
  }
  document.getElementById("gmToolCharCard").style.display = "";
  document.getElementById("gmToolMailCard").style.display = "";
}

function gmToolSetPassword(){
  var np = document.getElementById("gmToolNewPass").value;
  if(np.length<6){ toast("新密码至少 6 位", true); return; }
  if(!confirm("确定要把账号 "+gmToolAccount.username+" 的密码重置为输入的值？")) return;
  api("/api/gm/account/password","POST",{username:gmToolAccount.username, new_password:np})
  .then(function(j){ toast(j.message); document.getElementById("gmToolNewPass").value=""; })
  .catch(function(e){ toast(e.message,true); });
}

function gmToolRename(){
  var nn = document.getElementById("gmToolNewName").value.trim();
  if(!nn){ toast("请输入新用户名", true); return; }
  if(!confirm("确定要把账号 "+gmToolAccount.username+" 改名为 "+nn+"？（同名子GM 不会联动改）")) return;
  api("/api/gm/account/rename","POST",{old_username:gmToolAccount.username, new_username:nn})
  .then(function(j){ toast(j.message); gmToolAccount.username=nn; document.getElementById("gmToolAccName").textContent=nn; document.getElementById("gmToolUser").value=nn; document.getElementById("gmToolNewName").value=""; })
  .catch(function(e){ toast(e.message,true); });
}

function gmToolGrantCera(){
  var amt = parseInt(document.getElementById("gmToolCeraAmount").value, 10);
  if(!amt || isNaN(amt)){ toast("请输入非零点券数量", true); return; }
  var reason = document.getElementById("gmToolCeraReason").value.trim()||"GM 发放";
  if(!confirm("确定要给账号 "+gmToolAccount.username+" 发放 "+amt+" 点券？")) return;
  api("/api/gm/cera/grant","POST",{account_id:gmToolAccount.id, amount:amt, reason:reason})
  .then(function(j){
    toast("发放成功，新余额 "+j.balance.toLocaleString());
    document.getElementById("gmToolAccCera").textContent = j.balance.toLocaleString();
    document.getElementById("gmToolCeraAmount").value="";
  }).catch(function(e){ toast(e.message,true); });
}

function gmToolEditLevel(cid, cur){
  var v = prompt("修改角色等级（当前 "+cur+"，范围 1-255；仅改数值不重算属性）：", cur);
  if(v===null) return;
  var lv = parseInt(v, 10);
  if(isNaN(lv) || lv<1 || lv>255){ toast("等级需在 1-255 之间", true); return; }
  api("/api/gm/character/level","POST",{character_id:cid, level:lv})
  .then(function(j){ toast(j.message); gmToolSearch(); })
  .catch(function(e){ toast(e.message,true); });
}

function gmToolEditGold(cid, cur){
  var v = prompt("设置角色背包金币（当前 "+cur.toLocaleString()+"，上限 4294967295）：", cur);
  if(v===null) return;
  var g = parseInt(v, 10);
  if(isNaN(g) || g<0 || g>4294967295){ toast("金币需在 0 - 4294967295 之间", true); return; }
  api("/api/gm/character/gold","POST",{character_id:cid, gold:g})
  .then(function(j){ toast(j.message); gmToolSearch(); })
  .catch(function(e){ toast(e.message,true); });
}

function gmToolPickChar(cid, name){
  document.getElementById("gmMailCharId").value = cid;
  toast("已选择角色 #"+cid+" "+name);
  document.getElementById("gmToolMailCard").scrollIntoView({behavior:"smooth"});
}

// 邮件物品搜索（与 CDK 搜索同一接口）
function gmMailItemSearch(){
  var q = document.getElementById("gmMailItemQuery").value.trim();
  if(!q){ toast("请输入物品名或 ID", true); return; }
  var st = document.getElementById("gmMailItemState");
  st.textContent = "搜索中…";
  api("/api/items?q="+encodeURIComponent(q)+"&limit=20").then(function(j){
    st.textContent = j.loading ? "物品索引仍在加载，请稍后重试" : "";
    var box = document.getElementById("gmMailItemResults");
    if(!j.items || j.items.length===0){ box.style.display="none"; if(!j.loading) toast("未找到匹配物品", true); return; }
    box.style.display = ""; box.innerHTML = "";
    j.items.forEach(function(it){
      var d = document.createElement("div");
      d.className = "row item-result";
      d.innerHTML = '<span class="mono" style="width:90px">'+it.id+'</span><span style="flex:1">'+esc(it.name||"")+'</span><span class="hint">'+esc(it.kind||"")+'</span>';
      d.onclick = function(){ gmMailAddRow(it.id, it.name||"", 1); box.style.display="none"; };
      box.appendChild(d);
    });
  }).catch(function(e){ st.textContent=""; toast(e.message,true); });
}
document.addEventListener("keydown", function(e){
  if(e.target && e.target.id==="gmMailItemQuery" && e.key==="Enter"){ e.preventDefault(); gmMailItemSearch(); }
});

function gmMailAddRow(id, name, amount){
  var tb = document.getElementById("gmMailItemRows");
  var empty = tb.querySelector(".cdk-empty-row");
  if(empty) empty.remove();
  var tr = document.createElement("tr");
  tr.innerHTML = '<td><input type="number" class="gm-t" min="1" value="'+(id||"")+'" style="width:100px"></td>'+
    '<td><input type="text" class="gm-n" value="'+esc(name||"")+'" readonly></td>'+
    '<td><input type="number" class="gm-a" min="1" value="'+(amount||1)+'"></td>'+
    '<td><button class="ghost sm" onclick="this.closest(\'tr\').remove()">删</button></td>';
  tb.appendChild(tr);
}

function gmMailSend(){
  var cid = parseInt(document.getElementById("gmMailCharId").value, 10);
  if(!cid || cid<=0){ toast("请先输入收件角色 ID（点角色行的【发邮件】按钮自动填）", true); return; }
  if(!gmToolAccount){ toast("请先搜索账号", true); return; }
  var rows = document.querySelectorAll("#gmMailItemRows tr");
  var items = [];
  rows.forEach(function(tr){
    if(tr.classList.contains("cdk-empty-row")) return;
    var t = parseInt(tr.querySelector(".gm-t").value, 10);
    var a = parseInt(tr.querySelector(".gm-a").value, 10);
    if(t>0 && a>0) items.push({template:t, amount:a});
  });
  if(items.length===0){ toast("请至少添加一件附件物品", true); return; }
  if(!confirm("确定要给角色 #"+cid+" 发送 "+items.length+" 封邮件（每件物品一封）？")) return;
  var title = document.getElementById("gmMailTitle").value.trim()||"GM 发放";
  var body = document.getElementById("gmMailBody").value;
  var st = document.getElementById("gmMailSendState");
  st.textContent = "发送中 0/"+items.length;
  var sent = 0, failed = 0;
  var chain = Promise.resolve();
  items.forEach(function(it){
    chain = chain.then(function(){
      return api("/api/mail/send","POST",{to_account_id:gmToolAccount.id, to_character_id:cid, template:it.template, amount:it.amount, title:title, body:body})
      .then(function(){ sent++; st.textContent = "发送中 "+sent+"/"+items.length; })
      .catch(function(e){ failed++; st.textContent = "已发 "+sent+" 失败 "+failed; toast("物品 "+it.template+" 发送失败: "+e.message, true); });
    });
  });
  chain.then(function(){
    st.textContent = "完成：成功 "+sent+" 封"+(failed>0?("，失败 "+failed):"");
    if(failed===0){ toast("全部发送成功"); document.getElementById("gmMailItemRows").innerHTML='<tr class="cdk-empty-row"><td colspan="4" class="hint">暂无附件物品</td></tr>'; }
  });
}

// ---------- Bug 反馈管理 ----------
var _bugRepLoaded = false, _bugRepPage = 1, _bugRepSize = 20, _bugRepTotal = 0, _bugRepCurrentId = 0;
function loadBugReport(){
  window._bugRepLoaded = true;
  Promise.all([
    api("/api/launcher/admin/bug-report/stats").catch(function(){ return null; }),
    loadBugReportList()
  ]).then(function(rs){
    if(rs[0] && rs[0].stats){
      var s = rs[0].stats;
      document.getElementById("bugStatTotal").textContent = s.total||0;
      document.getElementById("bugStatOpen").textContent = s.open||0;
      document.getElementById("bugStatResolved").textContent = s.resolved||0;
      document.getElementById("bugStatClosed").textContent = s.closed||0;
      document.getElementById("bugStatBug").textContent = s.bug||0;
      document.getElementById("bugStatSug").textContent = (s.suggestion||0)+(s.feature||0);
    }
  });
}
function loadBugReportList(){
  var st = document.getElementById("bugRepState"); st.textContent = "加载中…";
  var p = new URLSearchParams({page:_bugRepPage,size:_bugRepSize});
  ["bugFStatus","bugFCat","bugFSev"].forEach(function(id){ var v=document.getElementById(id).value; if(v) p.set(id.replace("bugF",""),v); });
  var kw = document.getElementById("bugFKw").value.trim(); if(kw) p.set("keyword",kw);
  return api("/api/launcher/admin/bug-reports?"+p.toString()).then(function(j){
    _bugRepTotal = j.total||0;
    var tb = document.getElementById("bugRepRows"); tb.innerHTML = "";
    if(!j.items || !j.items.length){ tb.innerHTML = '<tr class="cdk-empty-row"><td colspan="8" class="hint">暂无反馈</td></tr>'; }
    else { j.items.forEach(function(r){ tb.appendChild(bugRepRow(r)); }); }
    var pages = Math.max(1, Math.ceil(_bugRepTotal/_bugRepSize));
    document.getElementById("bugRepPageInfo").textContent = "第 "+_bugRepPage+" / "+pages+" 页 · 共 "+_bugRepTotal+" 条";
    st.textContent = "";
  }).catch(function(e){ st.textContent = "加载失败："+e.message; });
}
function bugRepRow(r){
  var tr = document.createElement("tr");
  var catMap = {bug:"Bug",suggestion:"建议",question:"疑问",feature:"功能"};
  var sevMap = {critical:{t:"紧急",c:"#ff4040"},high:{t:"严重",c:"#ff8860"},medium:{t:"一般",c:"#ffcc66"},low:{t:"轻微",c:"#8fbfc8"}};
  var stMap = {open:{t:"待处理",c:"#ff8860"},resolved:{t:"已解决",c:"#6ddc8c"},closed:{t:"已关闭",c:"#9fb0c8"}};
  var time = new Date(r.created_at/1000000).toLocaleString();
  tr.innerHTML = '<td style="font-family:monospace">#'+r.id+'</td>'+
    '<td style="font-weight:600;color:'+(stMap[r.status]?stMap[r.status].c:"")+'">'+(stMap[r.status]?stMap[r.status].t:r.status)+'</td>'+
    '<td>'+(catMap[r.category]||r.category)+'</td>'+
    '<td style="color:'+(sevMap[r.severity]?sevMap[r.severity].c:"")+'">'+(sevMap[r.severity]?sevMap[r.severity].t:r.severity)+'</td>'+
    '<td style="max-width:280px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap" title="'+esc(r.title)+'">'+esc(r.title)+'</td>'+
    '<td>'+esc(r.username||"—")+'</td>'+
    '<td class="hint" style="font-size:11px">'+time+'</td>'+
    '<td><button class="ghost sm" onclick="bugDetailOpen('+r.id+')">查看/处理</button></td>';
  return tr;
}
function bugRepPrev(){ if(_bugRepPage>1){ _bugRepPage--; loadBugReportList(); } }
function bugRepNext(){ var pages=Math.max(1,Math.ceil(_bugRepTotal/_bugRepSize)); if(_bugRepPage<pages){ _bugRepPage++; loadBugReportList(); } }
document.addEventListener("change",function(e){ if(["bugFStatus","bugFCat","bugFSev"].indexOf(e.target.id)>=0 && _bugRepLoaded){ _bugRepPage=1; loadBugReportList(); } });
document.addEventListener("keydown",function(e){ if(e.target.id==="bugFKw" && e.key==="Enter"){ _bugRepPage=1; loadBugReportList(); } });

function bugDetailOpen(id){
  _bugRepCurrentId = id;
  return api("/api/launcher/admin/bug-report/detail?id="+id).then(function(j){
    var r = j.report;
    document.getElementById("bugDetailTitle").textContent = "#"+r.id+" "+r.title;
    var catMap = {bug:"Bug",suggestion:"建议",question:"疑问",feature:"功能"};
    var sevMap = {critical:"紧急",high:"严重",medium:"一般",low:"轻微"};
    var stMap = {open:"待处理",resolved:"已解决",closed:"已关闭"};
    var meta = "提交者："+esc(r.username||"—")+" · 分类："+(catMap[r.category]||r.category)+
      " · 严重度："+(sevMap[r.severity]||r.severity)+" · 状态："+stMap[r.status]+
      " · 提交时间："+new Date(r.created_at/1000000).toLocaleString();
    if(r.resolved_at){ meta += " · 解决时间："+new Date(r.resolved_at/1000000).toLocaleString(); }
    if(r.resolved_by){ meta += " · 解决者："+esc(r.resolved_by); }
    document.getElementById("bugDetailMeta").textContent = meta;
    document.getElementById("bugDetailBody").innerHTML = r.body || "<em>（无详细描述）</em>";
    var shotWrap = document.getElementById("bugDetailShotWrap");
    if(r.screenshot){ shotWrap.style.display="block"; document.getElementById("bugDetailShot").src="/api/launcher/bug-report/image?f="+encodeURIComponent(r.screenshot); }
    else { shotWrap.style.display="none"; }
    document.getElementById("bugDetailRes").value = r.resolution || "";
    document.getElementById("bugDetailState").textContent = "";
    document.getElementById("maskBugDetail").hidden = false;
  });
}
function bugDetailClose(){ document.getElementById("maskBugDetail").hidden=true; _bugRepCurrentId=0; }
function bugDetailResolve(status){
  if(!_bugRepCurrentId) return;
  var res = document.getElementById("bugDetailRes").value.trim();
  if(!res){ toast("请先填写解决说明（作为更新记录保存）", true); return; }
  var pub = document.getElementById("bugDetailPub").checked;
  if(status==="closed") pub = false; // 关闭不发公告
  var st = document.getElementById("bugDetailState"); st.textContent = "更新中…";
  api("/api/launcher/admin/bug-report/resolve","POST",{id:_bugRepCurrentId, resolution:res, status:status, publish_announcement:pub})
  .then(function(j){
    var msg = status==="resolved" ? "已标记已解决" : "已标记关闭";
    if(j.announcement_id){ msg += "，已自动发布公告"; }
    st.textContent = msg; toast(msg);
    loadBugReport(); setTimeout(bugDetailClose, 900);
  }).catch(function(e){ st.textContent = "更新失败："+e.message; });
}
function bugDetailDelete(){
  if(!_bugRepCurrentId) return;
  if(!confirm("确定彻底删除 #"+_bugRepCurrentId+"？此操作不可恢复。")) return;
  api("/api/launcher/admin/bug-report/delete","POST",{id:_bugRepCurrentId})
  .then(function(){ toast("已删除"); bugDetailClose(); loadBugReport(); })
  .catch(function(e){ toast(e.message, true); });
}

// 启动：检查会话
api("/api/account/me").then(function(j){ ME.username=j.username; ME.scope=j.scope; showMain(); loadOverview(); loadAccounts(); loadBatches(); loadAnnouncements(); })
.catch(function(){ showLogin(); });
</script>
</body>
</html>`
