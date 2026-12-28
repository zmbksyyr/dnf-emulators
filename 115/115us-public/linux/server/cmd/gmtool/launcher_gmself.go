// [115US-NEW:gm-subaccount] 二开新增（上游基线无此文件）
package main

import (
	"crypto/rand"
	"crypto/subtle"
	"encoding/hex"
	"net/http"
	"sync"
	"time"
)

// ---------- 子GM 自助会话（/gm/ 专用） ----------

type selfSession struct {
	AccountID int64
	Username  string
	Expires   time.Time
}

type selfSessionStore struct {
	mu sync.Mutex
	m  map[string]selfSession
}

func newSelfSessionStore() *selfSessionStore {
	return &selfSessionStore{m: make(map[string]selfSession)}
}

func (st *selfSessionStore) create(accountID int64, username string) string {
	buf := make([]byte, 24)
	_, _ = rand.Read(buf)
	tok := hex.EncodeToString(buf)
	st.mu.Lock()
	st.m[tok] = selfSession{AccountID: accountID, Username: username, Expires: time.Now().Add(12 * time.Hour)}
	st.mu.Unlock()
	return tok
}

func (st *selfSessionStore) get(tok string) (selfSession, bool) {
	st.mu.Lock()
	defer st.mu.Unlock()
	s, ok := st.m[tok]
	if !ok || time.Now().After(s.Expires) {
		if ok {
			delete(st.m, tok)
		}
		return selfSession{}, false
	}
	return s, true
}

func (st *selfSessionStore) drop(tok string) {
	st.mu.Lock()
	delete(st.m, tok)
	st.mu.Unlock()
}

// ---------- 中间件 / 辅助 ----------

func (s *server) selfIdentity(r *http.Request) (selfSession, bool) {
	c, err := r.Cookie("dfo_gm_self_session")
	if err != nil {
		return selfSession{}, false
	}
	return s.selfSessions.get(c.Value)
}

// ---------- 登录 / 登出 ----------

func (s *server) handleGMSelfLogin(w http.ResponseWriter, r *http.Request) {
	if r.Method == http.MethodGet {
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		_, _ = w.Write([]byte(gmSelfLoginHTML))
		return
	}
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET / POST")
		return
	}
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	// 1) 验证玩家账号密码（与登录器/CDK 通道一致）
	if !validUsername(req.Username) || len(req.Password) < 6 {
		writeErr(w, 400, "用户名或密码格式不正确")
		return
	}
	id, stored, found, err := s.launcher.FindAccount(r.Context(), req.Username)
	if err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	}
	if !found {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	if stored == "" || subtle.ConstantTimeCompare([]byte(stored), []byte(hashLauncherPassword(req.Password))) != 1 {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	// 2) 检查是否已授权 GM 自助
	_, _, active, err := s.launcher.FindSubGM(r.Context(), req.Username)
	if err != nil || !active {
		writeErr(w, 403, "该账号未被授权使用 GM 工具")
		return
	}
	// 3) 签发自助会话
	tok := s.selfSessions.create(id, req.Username)
	http.SetCookie(w, &http.Cookie{
		Name:     "dfo_gm_self_session",
		Value:    tok,
		Path:     "/gm",
		HttpOnly: true,
		Expires:  time.Now().Add(12 * time.Hour),
		SameSite: http.SameSiteLaxMode,
	})
	launcherJSON(w, 200, map[string]any{"ok": true, "username": req.Username})
}

func (s *server) handleGMSelfLogout(w http.ResponseWriter, r *http.Request) {
	c, err := r.Cookie("dfo_gm_self_session")
	if err == nil {
		s.selfSessions.drop(c.Value)
	}
	http.SetCookie(w, &http.Cookie{Name: "dfo_gm_self_session", Value: "", Path: "/gm", MaxAge: -1})
	launcherJSON(w, 200, map[string]any{"ok": true})
}

const gmSelfLoginHTML = `<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>GM 工具登录</title>
<style>
html,body{height:100%}
body{margin:0;font:14px/1.7 "Microsoft YaHei",system-ui,sans-serif;background:#0b0d17;color:#e8eaf6;display:flex;align-items:center;justify-content:center}
.card{max-width:420px;width:92%;background:#1a1e2e;border:1px solid #2e3354;border-radius:14px;padding:28px 30px;box-shadow:0 10px 30px rgba(0,0,0,.4)}
h1{font-size:18px;margin:0 0 18px;color:#a48bff}
label{display:block;margin:12px 0 4px;font-size:12px;color:#8f9bc4}
input{width:100%;padding:10px 12px;background:#11141f;border:1px solid #2e3354;border-radius:8px;color:#e8eaf6;box-sizing:border-box;font-size:14px}
input:focus{outline:none;border-color:#7c5cff}
button{margin-top:18px;width:100%;padding:10px;background:linear-gradient(135deg,#7c5cff,#9a6bff);color:#fff;border:none;border-radius:8px;font-size:14px;font-weight:600;cursor:pointer}
button:active{opacity:.9}
#msg{margin-top:10px;font-size:13px;color:#ff7b7b;min-height:20px}
.hint{margin-top:14px;font-size:12px;color:#7f86ad;text-align:center}
</style></head>
<body>
<div class="card">
<h1>GM 工具登录</h1>
<div><label>游戏账号</label><input id="u" placeholder="账号名" autocomplete="username"></div>
<div><label>密码</label><input id="p" type="password" placeholder="登录密码" autocomplete="current-password"></div>
<div id="msg"></div>
<button onclick="login()">登录</button>
<div class="hint">仅已授权的 GM 子账号可使用本工具</div>
</div>
<script>
function login(){
  var u=document.getElementById("u").value.trim();
  var p=document.getElementById("p").value;
  var msg=document.getElementById("msg"); msg.textContent="登录中…"; msg.style.color="#8f9bc4";
  fetch("/gm/login",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({username:u,password:p})})
  .then(function(r){ return r.json().then(function(j){ if(!r.ok) throw new Error(j.error||("HTTP "+r.status)); return j; }); })
  .then(function(j){ msg.style.color="#6dd67a"; msg.textContent="登录成功，跳转中…"; location.href="/gm/"; })
  .catch(function(e){ msg.style.color="#ff7b7b"; msg.textContent=e.message||"登录失败"; });
}
document.getElementById("p").addEventListener("keydown",function(e){ if(e.key==="Enter") login(); });
</script>
</body></html>`
