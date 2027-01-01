package main

import (
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func TestPublicEdges(t *testing.T) {
	var received int
	peer := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		received++
		if r.Header.Get("X-Player-Proxy-Key") != "internal-only" || r.Header.Get("X-DNF-GM-Admin-Command") != "" || r.Header.Get("Cookie") != "" {
			t.Error("header isolation")
		}
		if (r.Header.Get("Authorization") != "") != (r.URL.Path == "/api/assist") {
			t.Error("unexpected bearer forwarding")
		}
		if r.URL.Path == "/api/account/login" && r.Header.Get("X-Mo90-Proof") != "test" {
			t.Error("missing proof")
		}
		io.WriteString(w, "ok")
	}))
	defer peer.Close()
	api := handler(config{Upstream: peer.URL, ProxySecret: "internal-only"})
	for _, path := range []string{"/api/open/notice", "/api/account/login", "/api/assist", "/api/game/admin", "/api/player/admin", "/console/", "/api/v1/hub/", "/api/assist?x=1", "/api/assist/../game/admin"} {
		r := httptest.NewRequest("POST", path, strings.NewReader("{}"))
		r.Header.Set("Authorization", "Bearer test")
		r.Header.Set("Cookie", "stale")
		r.Header.Set("X-DNF-GM-Admin-Command", "1")
		r.Header.Set("X-Mo90-Proof", "test")
		w := httptest.NewRecorder()
		api.ServeHTTP(w, r)
		allowed := path == "/api/open/notice" || path == "/api/account/login" || path == "/api/assist"
		if (w.Code == 200) != allowed {
			t.Errorf("unexpected route %s %d", path, w.Code)
		}
	}
	if received != 3 {
		t.Fatal("unexpected service request")
	}
}
