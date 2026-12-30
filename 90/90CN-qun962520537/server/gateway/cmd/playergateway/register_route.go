package main

import (
	"bytes"
	"encoding/json"
	"io"
	"net"
	"net/http"
)

// This entry accepts clients directly. Forwarded headers are not trusted.
func clientIP(r *http.Request) string {
	host, _, err := net.SplitHostPort(r.RemoteAddr)
	if err == nil {
		return host
	}
	return r.RemoteAddr
}

// accountRequest 只解析注册需要的字段。
type accountRequest struct {
	Account string `json:"account"`
	Device  string `json:"device"`
}

// serveRegister 在转发前做"一机一IP一账号"限制，注册成功后再记录绑定。
func serveRegister(w http.ResponseWriter, r *http.Request, next http.Handler, guard *registerGuard) {
	body, err := io.ReadAll(http.MaxBytesReader(w, r.Body, 4096))
	if err != nil {
		http.Error(w, "bad request", http.StatusBadRequest)
		return
	}
	var req accountRequest
	_ = json.Unmarshal(body, &req)

	ip := clientIP(r)
	if ok, _ := guard.Allow(req.Device, ip); !ok {
		w.Header().Set("Content-Type", "application/json; charset=utf-8")
		w.WriteHeader(http.StatusForbidden)
		_ = json.NewEncoder(w).Encode(map[string]any{
			"ok":      false,
			"code":    "account_limit",
			"message": "同一设备或IP只能注册一个账号，如需更换请联系管理员。",
		})
		return
	}

	r.Body = io.NopCloser(bytes.NewReader(body))
	r.ContentLength = int64(len(body))
	rec := &recordingWriter{ResponseWriter: w, status: http.StatusOK}
	next.ServeHTTP(rec, r)

	if rec.status == http.StatusOK && bytes.Contains(rec.body.Bytes(), []byte(`"ok":true`)) {
		guard.Record(req.Device, ip, req.Account)
	}
}

type recordingWriter struct {
	http.ResponseWriter
	status int
	body   bytes.Buffer
}

func (w *recordingWriter) WriteHeader(code int) {
	w.status = code
	w.ResponseWriter.WriteHeader(code)
}

func (w *recordingWriter) Write(p []byte) (int, error) {
	w.body.Write(p)
	return w.ResponseWriter.Write(p)
}
