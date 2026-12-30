package notice

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"sync"
	"time"
)

// The key ships in source. This protects the integrity of the distribution text,
// and is never used to authorize an account or authenticate the server's TLS identity.
const keyHex = "4372b4fdc3fe905c8e4ed49e7f104a4e70c3532aebd8b65932984a44e9d5ab16"
const digest = "a02dff129be3a676f6e660d57377d86a1d2026c1bd81b8ac7fbcc20009f58d4e"

func Text() (string, error) {
	k, err := hex.DecodeString(keyHex)
	if err != nil {
		return "", err
	}
	block, err := aes.NewCipher(k)
	if err != nil {
		return "", err
	}
	a, err := cipher.NewGCM(block)
	if err != nil {
		return "", err
	}
	var msg []byte
	for i, part := range []string{credit, terms, community} {
		b, e := hex.DecodeString(part)
		if e != nil || len(b) < 28 {
			return "", errors.New("开源声明分段损坏")
		}
		text, e := a.Open(nil, b[:12], b[12:], []byte(fmt.Sprintf("mo90/notice/%d", i)))
		if e != nil {
			return "", e
		}
		msg = append(msg, text...)
	}
	if fmt.Sprintf("%x", sha256.Sum256(msg)) != digest {
		return "", errors.New("开源声明不一致")
	}
	return string(msg), nil
}
// ReleaseID is the public edition identifier emitted by the signed Windows build.
// The v2 proof retains its original domain string for compatibility. It no longer selects a chat opcode.
var ReleaseID string

func EditionReady() bool {
	b, err := hex.DecodeString(ReleaseID)
	return err == nil && len(b) == 32 && hex.EncodeToString(b) == ReleaseID && ReleaseID != fmt.Sprintf("%064d", 0)
}

func Startup() error {
	if !EditionReady() {
		return errors.New("未配置配套客户端发行编号，游戏服务未启动")
	}
	text, err := Text()
	if err != nil {
		return err
	}
	fmt.Println(text)
	return show(text)
}

// This exchange detects mismatched distributions. It is deliberately separate
// from credentials, TLS, and game session tokens. A modified open source peer
// cannot prove to a remote host that a human actually viewed its window.
func Proof(role, client, server string) string {
	key, err := Text()
	if err != nil || !EditionReady() {
		return ""
	}
	h := hmac.New(sha256.New, []byte(key))
	fmt.Fprintf(h, "mo90/v2/0/118/11/%s/%s/%s/%s", ReleaseID, role, client, server)
	return hex.EncodeToString(h.Sum(nil))
}

type pending struct {
	client string
	expiry time.Time
}
type Gate struct {
	sync.Mutex
	challenges map[string]pending
}

func (g *Gate) Challenge(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	c := r.Header.Get("X-Mo90-Client")
	if r.Method != "POST" || len(c) != 64 {
		http.Error(w, "invalid challenge", 400)
		return
	}
	if _, err := hex.DecodeString(c); err != nil {
		http.Error(w, "invalid challenge", 400)
		return
	}
	var b [32]byte
	rand.Read(b[:])
	nonce := hex.EncodeToString(b[:])
	now := time.Now()
	proof := Proof("server", c, nonce)
	if proof == "" {
		http.Error(w, "invalid notice", 503)
		return
	}
	g.Lock()
	if g.challenges == nil {
		g.challenges = map[string]pending{}
	}
	if len(g.challenges) >= 1024 {
		for n, item := range g.challenges {
			if !item.expiry.After(now) {
				delete(g.challenges, n)
			}
		}
	}
	if len(g.challenges) >= 2048 {
		g.Unlock()
		http.Error(w, "busy", 429)
		return
	}
	g.challenges[nonce] = pending{c, now.Add(time.Minute)}
	g.Unlock()
	w.Header().Set("Content-Type", "application/json")
	_ = json.NewEncoder(w).Encode(map[string]string{"server": nonce, "proof": proof})
}
func (g *Gate) Require(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		n := r.Header.Get("X-Mo90-Server")
		proof := r.Header.Get("X-Mo90-Proof")
		g.Lock()
		item, ok := g.challenges[n]
		delete(g.challenges, n)
		g.Unlock()
		if r.Method != "POST" || !ok || !item.expiry.After(time.Now()) || len(proof) != 64 || !hmac.Equal([]byte(proof), []byte(Proof("client", item.client, n))) {
			http.Error(w, "开源声明未通过，请用配套登录器重新登录。", 403)
			return
		}
		next(w, r)
	}
}
