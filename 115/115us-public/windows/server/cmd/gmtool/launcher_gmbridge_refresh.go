package main

import (
	"bytes"
	"context"
	"dfolan/internal/localgm"
	"encoding/json"
	"io"
	"net/http"
	"strconv"
	"strings"
	"time"
)

type gmBridgeRefreshKey struct{}
type gmBridgeRefreshTarget struct {
	Account   int64  `json:"account"`
	Character int64  `json:"character"`
	Delivery  string `json:"delivery"`
}

func (s *server) serveGMBridge(proxy http.Handler, w http.ResponseWriter, r *http.Request) {
	path := strings.TrimPrefix(r.URL.Path, "/gm")
	if r.Method == http.MethodPost && (path == "/api/grant" || path == "/api/equipment/send" || path == "/api/equipment/send-batch") {
		body, err := io.ReadAll(http.MaxBytesReader(w, r.Body, 1<<20))
		if err != nil {
			writeErr(w, http.StatusRequestEntityTooLarge, "发放请求过大或读取失败")
			return
		}
		r.Body.Close()
		r.Body = io.NopCloser(bytes.NewReader(body))
		var target gmBridgeRefreshTarget
		if json.Unmarshal(body, &target) == nil && target.Account > 0 && target.Character > 0 && target.Delivery != "mail" {
			// Preserve the self-GM account boundary even if an upstream version is old.
			if lock, ok := r.Context().Value(ctxAccountLock).(int64); ok && lock != target.Account {
				writeErr(w, http.StatusForbidden, "不能操作其他账号")
				return
			}
			r = r.WithContext(context.WithValue(r.Context(), gmBridgeRefreshKey{}, target))
			r.Header.Set("Accept-Encoding", "identity")
		}
	}
	proxy.ServeHTTP(w, r)
}

func (s *server) refreshGMBridgeResponse(res *http.Response) error {
	target, ok := res.Request.Context().Value(gmBridgeRefreshKey{}).(gmBridgeRefreshTarget)
	if !ok || res.StatusCode != http.StatusOK {
		return nil
	}
	body, err := io.ReadAll(res.Body)
	if err != nil {
		return err
	}
	res.Body.Close()
	defer func() {
		res.Body = io.NopCloser(bytes.NewReader(body))
		res.ContentLength = int64(len(body))
		res.Header.Set("Content-Length", strconv.Itoa(len(body)))
	}()
	var result map[string]json.RawMessage
	if json.Unmarshal(body, &result) != nil || string(result["ok"]) != "true" {
		return nil
	}
	// A refresh failure must not turn an already committed grant into a failed
	// grant response: the old UI creates a new grant ID when submitted again.
	note := "发放已保存，但未完成在线刷新；请小退查看，不要重复发放。"
	refreshed := false
	ctx, cancel := context.WithTimeout(res.Request.Context(), 10*time.Second)
	defer cancel()
	if d, err := localgm.Read(s.dbPath); err == nil {
		payload, _ := json.Marshal(target)
		if reply, err := localgm.Call(ctx, d, &localgm.Request{Path: "/api/gm/refresh-inventory", Body: payload}); err == nil && reply.Status == http.StatusOK {
			var status struct {
				Refreshed bool `json:"client_refreshed"`
			}
			if json.Unmarshal(reply.Body, &status) == nil && status.Refreshed {
				refreshed = true
				note = "发放已保存，已向在线角色发送背包刷新，无需小退。"
			}
		}
	}
	var previous string
	_ = json.Unmarshal(result["note"], &previous)
	// Keep equipment attribute caveats while replacing obsolete relog guidance.
	previous = strings.ReplaceAll(previous, "请在游戏内重新选择角色或小退重进后查看。", "")
	previous = strings.ReplaceAll(previous, "游戏内的角色如果正在线上，需要重新选择角色（或小退再进）才能看到新的金币/物品。", "")
	if strings.TrimSpace(previous) != "" {
		note += " " + previous
	}
	result["note"], _ = json.Marshal(note)
	result["client_refreshed"], _ = json.Marshal(refreshed)
	body, err = json.Marshal(result)
	return err
}
