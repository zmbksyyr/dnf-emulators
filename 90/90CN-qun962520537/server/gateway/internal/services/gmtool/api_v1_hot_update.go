package gmtool

import (
	"net/http"

	"dnf90.local/gateway/internal/modules/dnf/adminapi"
)

// Only the authenticated GM mux can address these two game-owned sections.
// Clients never supply a path, a forwarding URL or a management credential.
func (s *Server) v1HotUpdate(w http.ResponseWriter, r *http.Request) {
	var key string
	switch r.URL.Path {
	case "/api/v1/hot-update/abyss-drop":
		key = "abyssDrop"
	case "/api/v1/hot-update/raid-config":
		key = "raidConfig"
	default:
		v1Fail(w, r, 404, "not_found", "配置项不存在", false)
		return
	}
	if r.URL.RawQuery != "" {
		v1Fail(w, r, 400, "invalid_query", "热更新不接受查询参数", false)
		return
	}
	if s.deps.Runtime == nil {
		v1Fail(w, r, 503, "runtime_unavailable", "游戏服管理接口尚未连接", true)
		return
	}
	req := adminapi.Request{Action: adminapi.ActionHotRead, HotSection: key}
	if r.Method == http.MethodPost {
		mutation, ok := v1Idempotency(w, r)
		if !ok {
			return
		}
		var change adminapi.HotSettings
		if !v1DecodeLimit(w, r, &change, 192<<10) {
			return
		}
		if len(change.Revision) != 64 || len(change.Config) == 0 {
			v1Fail(w, r, 400, "invalid_body", "请先读取当前版本和完整配置", false)
			return
		}
		req.Action, req.Hot, req.HotMutation = adminapi.ActionHotSave, &change, mutation
	}
	result, err := s.deps.Runtime.Call(r.Context(), req)
	if err != nil || result.Hot == nil {
		switch result.ErrorCode {
		case "revision_conflict":
			v1Fail(w, r, 409, result.ErrorCode, "配置已经更新，请重新读取后再保存", false)
		case "invalid_hot_config":
			v1Fail(w, r, 400, result.ErrorCode, result.Error, false)
		default:
			v1Fail(w, r, 503, "hot_config_unavailable", "无法读写游戏服配置，请检查游戏服务及配置目录权限", true)
		}
		return
	}
	v1Reply(w, r, 200, v1Envelope{Data: result.Hot})
}
