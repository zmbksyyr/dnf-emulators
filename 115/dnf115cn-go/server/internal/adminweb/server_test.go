package adminweb

import (
	"database/sql"
	"encoding/json"
	"net/http/httptest"
	"strings"
	"testing"
)

func TestSecurityAndBoundedSearch(t *testing.T) {
	db, e := sql.Open("sqlite", "file:../../../data/catalog/admin-items-v114.sqlite?mode=ro")
	if e != nil {
		t.Fatal(e)
	}
	defer db.Close()
	if e = db.Ping(); e != nil {
		t.Fatal(e)
	}
	s := &Server{Index: db, Token: "test-secret", Host: "127.0.0.1:18088"}
	call := func(path, token, origin, host string) *httptest.ResponseRecorder {
		r := httptest.NewRequest("GET", "http://"+host+path, nil)
		if token != "" {
			r.Header.Set("Authorization", "Bearer "+token)
		}
		if origin != "" {
			r.Header.Set("Origin", origin)
		}
		w := httptest.NewRecorder()
		s.ServeHTTP(w, r)
		return w
	}
	if w := call("/api/items", "", "", s.Host); w.Code != 401 {
		t.Fatal(w.Code)
	}
	if w := call("/api/items", s.Token, "http://evil.test", s.Host); w.Code != 403 {
		t.Fatal(w.Code)
	}
	if w := call("/api/items", s.Token, "", "evil.test"); w.Code != 403 {
		t.Fatal(w.Code)
	}
	w := call("/api/items", s.Token, "", s.Host)
	if w.Code != 200 {
		t.Fatal(w.Code, w.Body.String())
	}
	var p struct {
		Items []Item
		More  bool
		Next  uint32
	}
	if e = json.Unmarshal(w.Body.Bytes(), &p); e != nil {
		t.Fatal(e)
	}
	if len(p.Items) != 50 || !p.More {
		t.Fatal(len(p.Items), p.More)
	}
	w = call("/api/items?q=10000541", s.Token, "", s.Host)
	if w.Code != 200 || !strings.Contains(w.Body.String(), "10000541") {
		t.Fatal(w.Body.String())
	}
	if strings.Contains(w.Body.String(), "未解析名称") {
		t.Fatal("Chinese source name missing")
	}
}
