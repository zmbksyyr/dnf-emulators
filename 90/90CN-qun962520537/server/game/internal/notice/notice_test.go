package notice

import (
	"bytes"
	"crypto/hmac"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

func TestNoticeRoundTrip(t *testing.T) {
	original := ReleaseID
	defer func() { ReleaseID = original }()
	for _, invalid := range []string{"", strings.Repeat("0", 64), strings.Repeat("AB", 32), strings.Repeat("a", 63)} {
		ReleaseID = invalid
		if EditionReady() || Proof("client", "a", "b") != "" {
			t.Fatal("invalid release accepted")
		}
	}
	paired := strings.Repeat("12", 32)
	ReleaseID = paired
	var gate Gate
	c := strings.Repeat("ac", 32)
	req := httptest.NewRequest("POST", "/api/open/notice", nil)
	req.Header.Set("X-Mo90-Client", c)
	w := httptest.NewRecorder()
	gate.Challenge(w, req)
	var reply struct{ Server, Proof string }
	if w.Code != 200 || json.Unmarshal(w.Body.Bytes(), &reply) != nil || len(reply.Server) != 64 {
		t.Fatal("challenge failed")
	}
	text, err := Text()
	if err != nil || text != "墨客开源，切勿倒卖，交流群号：962520537" {
		t.Fatal("notice mismatch")
	}
	mac := hmac.New(sha256.New, []byte(text))
	fmt.Fprintf(mac, "mo90/v2/0/118/11/%s/server/%s/%s", ReleaseID, c, reply.Server)
	if reply.Proof != hex.EncodeToString(mac.Sum(nil)) {
		t.Fatal("wrong server proof")
	}
	var calls int
	login := gate.Require(func(w http.ResponseWriter, r *http.Request) { calls++; w.WriteHeader(204) })
	run := func(nonce, proof string) int {
		w := httptest.NewRecorder()
		r := httptest.NewRequest("POST", "/api/account/login", bytes.NewReader(nil))
		r.Header.Set("X-Mo90-Server", nonce)
		r.Header.Set("X-Mo90-Proof", proof)
		login(w, r)
		return w.Code
	}
	proof := Proof("client", c, reply.Server)
	if run("", "") != 403 || run(reply.Server, proof) != 204 || run(reply.Server, proof) != 403 {
		t.Fatal("missing, paired or replay check failed")
	}
	// Submit a correctly formed proof from a different build to the real handler.
	gate.challenges[reply.Server] = pending{c, time.Now().Add(time.Minute)}
	ReleaseID = strings.Repeat("34", 32)
	otherProof := Proof("client", c, reply.Server)
	ReleaseID = paired
	if len(otherProof) != 64 || run(reply.Server, otherProof) != 403 || run(reply.Server, proof) != 403 {
		t.Fatal("different release or reused challenge accepted")
	}
	gate.challenges[reply.Server] = pending{c, time.Now().Add(time.Minute)}
	if run(reply.Server, reply.Proof) != 403 || run(reply.Server, proof) != 403 {
		t.Fatal("wrong direction or nonce reuse")
	}
	gate.challenges[reply.Server] = pending{c, time.Now().Add(-time.Minute)}
	if run(reply.Server, proof) != 403 || calls != 1 {
		t.Fatal("expired challenge")
	}
}
