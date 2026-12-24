package main

import (
	"encoding/json"
	"net/http"
	"os"
	"sync"
)

const clientCheckPolicyPath = "data/client-check-policy.json"

// Operator policy only; never changes server-side PVF parsing or save checks.
type clientCheckPolicy struct {
	SkipVersionChecks bool `json:"skip_version_checks"`
}

var clientCheckPolicyMu sync.Mutex

func loadClientCheckPolicy() (clientCheckPolicy, error) {
	clientCheckPolicyMu.Lock()
	defer clientCheckPolicyMu.Unlock()
	var p clientCheckPolicy
	b, err := os.ReadFile(clientCheckPolicyPath)
	if os.IsNotExist(err) {
		return p, nil
	}
	if err != nil {
		return p, err
	}
	err = json.Unmarshal(b, &p)
	return p, err
}

func skipClientVersionChecks() bool {
	p, err := loadClientCheckPolicy()
	return err == nil && p.SkipVersionChecks
}

func (s *server) handleClientCheckPolicy(w http.ResponseWriter, r *http.Request) {
	if r.Method == http.MethodGet {
		p, err := loadClientCheckPolicy()
		if err != nil {
			writeErr(w, 500, "读取客户端版本检查策略失败：%v", err)
			return
		}
		launcherJSON(w, 200, map[string]any{"ok": true, "policy": p})
		return
	}
	var req struct {
		Skip *bool `json:"skip_version_checks"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.Skip == nil {
		writeErr(w, 400, "必须指定 skip_version_checks")
		return
	}
	clientCheckPolicyMu.Lock()
	err := atomicWriteJSON(clientCheckPolicyPath, clientCheckPolicy{SkipVersionChecks: *req.Skip})
	clientCheckPolicyMu.Unlock()
	if err != nil {
		writeErr(w, 500, "保存客户端版本检查策略失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true})
}
