package main

import (
	"context"
	"dfolan/internal/localgm"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestGMBridgeRefreshResult(t *testing.T) {
	for _, success := range []bool{true, false} {
		t.Run(map[bool]string{true: "online", false: "unavailable"}[success], func(t *testing.T) {
			db := filepath.Join(t.TempDir(), "save.sqlite3")
			if err := os.WriteFile(db, nil, 0600); err != nil {
				t.Fatal(err)
			}
			calls := 0
			if success {
				stop, err := localgm.Serve(db, func(_ context.Context, req localgm.Request) localgm.Result {
					calls++
					var target gmBridgeRefreshTarget
					_ = json.Unmarshal(req.Body, &target)
					if req.Path != "/api/gm/refresh-inventory" || target.Account != 10 || target.Character != 20 {
						t.Error("wrong refresh target")
					}
					return localgm.JSON(200, map[string]any{"client_refreshed": true})
				})
				if err != nil {
					t.Fatal(err)
				}
				defer stop()
			}
			s := &server{dbPath: db}
			r := httptest.NewRequest("POST", "/gm/api/equipment/send", nil)
			r = r.WithContext(context.WithValue(r.Context(), gmBridgeRefreshKey{}, gmBridgeRefreshTarget{Account: 10, Character: 20}))
			res := &http.Response{StatusCode: 200, Request: r, Header: make(http.Header), Body: io.NopCloser(strings.NewReader(`{"ok":true,"applied":true,"grant_id":"original","note":"请在游戏内重新选择角色或小退重进后查看。 保留打造说明。"}`))}
			if err := s.refreshGMBridgeResponse(res); err != nil {
				t.Fatal(err)
			}
			var result struct {
				OK        bool   `json:"ok"`
				Refreshed bool   `json:"client_refreshed"`
				GrantID   string `json:"grant_id"`
				Note      string `json:"note"`
			}
			if err := json.NewDecoder(res.Body).Decode(&result); err != nil {
				t.Fatal(err)
			}
			if !result.OK || result.GrantID != "original" || result.Refreshed != success || !strings.Contains(result.Note, "保留打造说明") {
				t.Fatalf("bad result: %+v", result)
			}
			if success && calls != 1 {
				t.Fatal("missing refresh")
			}
			if !success && !strings.Contains(result.Note, "不要重复发放") {
				t.Fatal("missing committed-grant warning")
			}
		})
	}
}

func TestGMBridgeRefreshRouting(t *testing.T) {
	for _, tc := range []struct {
		path, body string
		want       bool
	}{
		{"/gm/api/equipment/send", `{"account":1,"character":2}`, true},
		{"/gm/api/equipment/send-batch", `{"account":1,"character":2}`, true},
		{"/gm/api/grant", `{"account":1,"character":2,"gold":100}`, true},
		{"/gm/api/grant", `{"account":1,"character":2,"delivery":"mail"}`, false},
		{"/gm/api/grant", `{"account":1,"character":0,"cera":100}`, false},
	} {
		r := httptest.NewRequest("POST", tc.path, strings.NewReader(tc.body))
		(&server{}).serveGMBridge(http.HandlerFunc(func(_ http.ResponseWriter, r *http.Request) {
			_, got := r.Context().Value(gmBridgeRefreshKey{}).(gmBridgeRefreshTarget)
			body, _ := io.ReadAll(r.Body)
			if got != tc.want || string(body) != tc.body {
				t.Errorf("routing %s: refresh=%v body=%s", tc.path, got, body)
			}
		}), httptest.NewRecorder(), r)
	}
}
