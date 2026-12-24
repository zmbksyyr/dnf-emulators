// [115US-NEW:gmbridge] 二开新增（上游基线无此文件）
package main

// gmbridge 完整 GM 工具的反向代理：
// - 5051 已登录 session 才能命中（gmAuth("gmtool")）
// - 自动把共享 token 以 X-GM-Token 头注入到上游，避免把 token 暴露在 URL
// - /gm 与 /gm/ 重定向到 /gm/（保证 gmbridge 前端相对路径解析正确）
// - 子GM 通过 /gm/login 登录后，以 X-GM-Account-Lock 头锁定到本人账号

import (
	"context"
	"net/http"
	"net/http/httputil"
	"net/url"
	"strconv"
	"strings"
)

type ctxKeyAccountLock int

const ctxAccountLock ctxKeyAccountLock = 0

// registerGMBridgeRoutes 挂载 /gm 与 /gm/* 到 gmbridge。
// 只在 s.gmbridgeTarget 非空时调用；token 在 main 启动时校验非空。
func (s *server) registerGMBridgeRoutes(mux *http.ServeMux) {
	target, err := url.Parse(s.gmbridgeTarget)
	if err != nil {
		// 启动期就该报错，不要等运行时才挂
		panic("gmbridge target 解析失败：" + err.Error())
	}
	proxy := httputil.NewSingleHostReverseProxy(target)
	proxy.ModifyResponse = s.refreshGMBridgeResponse
	// 默认 Director 会保留原路径；gmbridge 只认根路径 / 与 /api/*，
	// 需要把 /gm 前缀剥掉再转发。
	origDirector := proxy.Director
	proxy.Director = func(r *http.Request) {
		origDirector(r)
		r.URL.Path = strings.TrimPrefix(r.URL.Path, "/gm")
		if r.URL.Path == "" {
			r.URL.Path = "/"
		}
		// 把共享 token 注到上游；gmbridge 的 auth 同时认 query.token 与 X-GM-Token，
		// 用 Header 避免出现在访问日志与浏览器历史里。
		r.Header.Set("X-GM-Token", s.gmbridgeToken)
		// 上游 session 不需要也不能透传 5051 的 cookie，避免误伤
		r.Header.Del("Cookie")
		// 子GM 自助模式：注入账号锁定头（仅限该账号）
		if lock, ok := r.Context().Value(ctxAccountLock).(int64); ok && lock > 0 {
			r.Header.Set("X-GM-Account-Lock", strconv.FormatInt(lock, 10))
		}
	}
	proxy.ErrorHandler = func(w http.ResponseWriter, r *http.Request, err error) {
		writeErr(w, http.StatusBadGateway, "GM 工具后端暂不可用：%v（gmbridge 是否已启动？）", err)
	}

	// /gm 与 /gm/ 都进同一个 handler；只有 /gm 精确命中才做重定向，其余直通
	handler := func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/gm" {
			http.Redirect(w, r, "/gm/", http.StatusMovedPermanently)
			return
		}
		// 1) 5051 管理员会话（scope 含 gmtool）→ 全量代理
		if sess, ok := s.gmIdentity(r); ok && scopeHas(sess.Scope, "gmtool") {
			s.serveGMBridge(proxy, w, r)
			return
		}
		// 2) 子GM 自助会话 → 锁定账号代理
		if self, ok := s.selfIdentity(r); ok {
			ctx := context.WithValue(r.Context(), ctxAccountLock, self.AccountID)
			s.serveGMBridge(proxy, w, r.WithContext(ctx))
			return
		}
		// 3) 未登录 → 引导到登录页
		if strings.HasPrefix(r.URL.Path, "/gm/api/") || r.URL.Path == "/gm/login" || r.URL.Path == "/gm/logout" {
			writeErr(w, http.StatusUnauthorized, "未登录或会话已过期")
			return
		}
		http.Redirect(w, r, "/gm/login", http.StatusFound)
	}
	mux.HandleFunc("/gm", handler)
	mux.HandleFunc("/gm/", handler)
	mux.HandleFunc("/gm/login", s.handleGMSelfLogin)
	mux.HandleFunc("/gm/logout", s.handleGMSelfLogout)
}

// handleGMBridgeUnavailable 是 gmbridge 未启用时 /gm/ 的兜底提示页，
// 用于区分"代理未配置"与"上游不可用"两种故障，替代裸 404。
func (s *server) handleGMBridgeUnavailable(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	_, _ = w.Write([]byte(gmbridgeUnavailableHTML))
}

const gmbridgeUnavailableHTML = `<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>完整 GM 工具未启用</title>
<style>
body{margin:0;font:14px/1.7 "Microsoft YaHei",system-ui,sans-serif;background:#151824;color:#e8eaf6;display:flex;align-items:center;justify-content:center;min-height:100vh}
.box{max-width:560px;background:#222745;border:1px solid #2e3354;border-radius:14px;padding:28px 32px;box-shadow:0 10px 30px rgba(0,0,0,.4)}
h1{font-size:18px;margin:0 0 14px;color:#a48bff}
ol{margin:0 0 16px;padding-left:22px;color:#b9bedd}
li{margin-bottom:6px}
code{background:#171a2e;border:1px solid #2e3354;border-radius:4px;padding:1px 6px;font-size:12px;color:#8f9bc4}
a{display:inline-block;padding:8px 18px;background:linear-gradient(135deg,#7c5cff,#9a6bff);color:#fff;border-radius:8px;text-decoration:none;font-weight:600}
.hint{color:#7f86ad;font-size:12px;margin-top:14px}
</style></head><body><div class="box">
<h1>完整 GM 工具（gmbridge）未启用</h1>
<ol>
<li>部署目录缺少 <code>gmbridge\gmbridge.exe</code> —— 请确认部署包完整；</li>
<li>启动脚本未生成或未传入 <code>GM_BRIDGE_TOKEN</code> —— 请使用最新版 <code>start-server.bat</code>（已修复括号块内变量延迟展开问题）；</li>
<li>gmbridge 进程启动失败 —— 请查看 <code>runtime\gmbridge.log</code>。</li>
</ol>
<a href="/">返回管理后台</a>
<div class="hint">5051 的轻量快捷操作（账号/密码/点券/邮件）不受影响，可在「GM 工具」标签页直接使用。</div>
</div></body></html>`
