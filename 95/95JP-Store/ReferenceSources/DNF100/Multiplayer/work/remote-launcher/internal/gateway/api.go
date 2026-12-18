package gateway

import (
	"crypto/rand"
	"dnf100remote/internal/accounts"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"net"
	"net/http"
	"strings"
	"sync"
	"time"
)

const AuthenticatedChannelPort = 27127
const activeGameSessionGrace = 10 * time.Minute

type session struct {
	Mid                          uint32    `json:"mid"`
	ExpiresAt                    time.Time `json:"expiresAt"`
	GameChannelPort              int       `json:"gameChannelPort,omitempty"`
	AuthenticatedRaidRecruitment bool      `json:"authenticatedRaidRecruitment,omitempty"`
}
type bucket struct {
	Start time.Time
	Count int
}
type API struct {
	Store                        *accounts.Store
	GameChannelPort              int
	GamePilotMIDs                map[uint32]struct{}
	PilotOnly                    bool
	AuthenticatedRaidRecruitment bool
	mu                           sync.Mutex
	sessions                     map[string]session
	attempts                     map[string]bucket
	kdfSlots                     chan struct{}
}

func New(s *accounts.Store) *API {
	return &API{Store: s, sessions: map[string]session{}, attempts: map[string]bucket{}, kdfSlots: make(chan struct{}, 4)}
}

func (a *API) raidRecruitmentAvailable() bool {
	return a.AuthenticatedRaidRecruitment && a.GameChannelPort == AuthenticatedChannelPort &&
		!a.PilotOnly && a.GamePilotMIDs == nil
}

func reply(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	json.NewEncoder(w).Encode(v)
}
func failure(w http.ResponseWriter, status int, code, message string) {
	reply(w, status, map[string]string{"code": code, "message": message})
}
func (a *API) allow(key string, n int, period time.Duration) bool {
	a.mu.Lock()
	defer a.mu.Unlock()
	now := time.Now()
	for k, b := range a.attempts {
		if now.Sub(b.Start) > 10*time.Minute {
			delete(a.attempts, k)
		}
	}
	b := a.attempts[key]
	if now.Sub(b.Start) > period {
		b = bucket{Start: now}
	}
	if b.Count >= n || (len(a.attempts) >= 10000 && b.Count == 0) {
		return false
	}
	b.Count++
	a.attempts[key] = b
	return true
}
func (a *API) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	a.serve(w, r, false)
}

func (a *API) serve(w http.ResponseWriter, r *http.Request, gameLookup bool) {
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("X-Content-Type-Options", "nosniff")
	if r.TLS == nil {
		failure(w, 400, "TLS_REQUIRED", "需要安全连接")
		return
	}
	if r.Header.Get("Origin") != "" {
		failure(w, 403, "NATIVE_CLIENT_REQUIRED", "请使用配套登录器")
		return
	}
	switch {
	case r.Method == "GET" && r.URL.Path == "/launcher/v1/meta":
		meta := map[string]any{"apiVersion": 1, "regionName": "DNF100 远程服务器", "registrationEnabled": !a.PilotOnly, "gameReady": false, "gameStatus": "客户端适配尚未完成，暂不可启动游戏", "nativeAccountProvisioning": false}
		if a.GameChannelPort == AuthenticatedChannelPort {
			meta["authenticatedChannelAvailable"] = true
		}
		if a.raidRecruitmentAvailable() {
			meta["authenticatedRaidRecruitmentAvailable"] = true
		}
		reply(w, 200, meta)
		return
	case r.Method == "POST" && (r.URL.Path == "/launcher/v1/accounts" || r.URL.Path == "/launcher/v1/sessions"):
		a.credentials(w, r)
		return
	case r.URL.Path == "/launcher/v1/session" && (r.Method == "GET" || r.Method == "DELETE"):
		token := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
		a.mu.Lock()
		s, ok := a.sessions[token]
		now := time.Now().UTC()
		if ok && !now.Before(s.ExpiresAt) {
			delete(a.sessions, token)
			ok = false
		}
		if r.Method == "DELETE" {
			delete(a.sessions, token)
		} else if ok && gameLookup && s.AuthenticatedRaidRecruitment && s.GameChannelPort == AuthenticatedChannelPort {
			// The loopback game listener checks active raids every ten seconds.
			// Leave time to reselect the same character after losing the connection.
			if through := now.Add(activeGameSessionGrace); through.After(s.ExpiresAt) {
				s.ExpiresAt = through
				a.sessions[token] = s
			}
		}
		a.mu.Unlock()
		if !ok {
			failure(w, 401, "SESSION_INVALID", "登录已过期，请重新登录")
			return
		}
		if r.Method == "DELETE" {
			w.WriteHeader(204)
		} else {
			reply(w, 200, s)
		}
		return
	default:
		failure(w, 404, "NOT_FOUND", "接口不存在")
	}
}

func (a *API) SessionLookup(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet || r.URL.Path != "/launcher/v1/session" {
		http.NotFound(w, r)
		return
	}
	a.serve(w, r, true)
}

func (a *API) credentials(w http.ResponseWriter, r *http.Request) {
	host, _, _ := net.SplitHostPort(r.RemoteAddr)
	registration := r.URL.Path == "/launcher/v1/accounts"
	if registration && a.PilotOnly {
		failure(w, 403, "REGISTRATION_DISABLED", "备用频道仅开放给预留测试账号")
		return
	}
	key := "login:" + host
	n := 20
	period := time.Minute
	if registration {
		key = "register:" + host
		n = 5
		period = 10 * time.Minute
	}
	if !a.allow(key, n, period) {
		failure(w, 429, "RATE_LIMITED", "请求过于频繁，请稍后再试")
		return
	}
	select {
	case a.kdfSlots <- struct{}{}:
		defer func() { <-a.kdfSlots }()
	default:
		failure(w, 503, "BUSY", "服务繁忙，请稍后再试")
		return
	}
	if !strings.HasPrefix(strings.ToLower(r.Header.Get("Content-Type")), "application/json") {
		failure(w, 415, "JSON_REQUIRED", "请求格式错误")
		return
	}
	var req struct {
		Username                        string          `json:"username"`
		Password                        string          `json:"password"`
		UseAuthenticatedChannel         json.RawMessage `json:"useAuthenticatedChannel"`
		UseAuthenticatedRaidRecruitment json.RawMessage `json:"useAuthenticatedRaidRecruitment"`
	}
	d := json.NewDecoder(http.MaxBytesReader(w, r.Body, 2048))
	d.DisallowUnknownFields()
	if e := d.Decode(&req); e != nil {
		failure(w, 400, "INVALID_REQUEST", "请求格式错误")
		return
	}
	if e := d.Decode(new(any)); e != io.EOF {
		failure(w, 400, "INVALID_REQUEST", "请求格式错误")
		return
	}
	channelChoice := string(req.UseAuthenticatedChannel)
	if channelChoice != "" && (registration || a.GameChannelPort != AuthenticatedChannelPort ||
		(channelChoice != "true" && channelChoice != "false")) {
		failure(w, 400, "INVALID_REQUEST", "请求格式错误")
		return
	}
	raidChoice := string(req.UseAuthenticatedRaidRecruitment)
	if raidChoice != "" && (registration || (raidChoice != "true" && raidChoice != "false")) {
		failure(w, 400, "INVALID_REQUEST", "请求格式错误")
		return
	}
	recruitment := raidChoice == "true"
	if recruitment && (channelChoice != "true" || !a.raidRecruitmentAvailable()) {
		failure(w, 400, "INVALID_REQUEST", "当前登录线路未启用团本招募")
		return
	}
	if e := accounts.Validate(req.Username, req.Password); e != nil {
		failure(w, 400, "INVALID_CREDENTIALS", e.Error())
		return
	}
	if registration {
		mid, e := a.Store.Register(req.Username, req.Password)
		if errors.Is(e, accounts.ErrExists) {
			failure(w, 409, "ACCOUNT_EXISTS", e.Error())
			return
		}
		if e != nil {
			failure(w, 500, "STORE_UNAVAILABLE", "账号暂时无法保存，请稍后重试")
			return
		}
		reply(w, 201, map[string]any{"mid": mid, "gameReady": false, "message": "账号已注册，游戏启动仍在适配中"})
		return
	}
	mid, e := a.Store.Authenticate(req.Username, req.Password)
	_, pilotMember := a.GamePilotMIDs[mid]
	if e != nil || (a.PilotOnly && !pilotMember) {
		failure(w, 401, "INVALID_CREDENTIALS", accounts.ErrCredentials.Error())
		return
	}
	raw := make([]byte, 32)
	if _, e = rand.Read(raw); e != nil {
		failure(w, 500, "RANDOM_UNAVAILABLE", "登录暂不可用")
		return
	}
	token := hex.EncodeToString(raw)
	port := a.GameChannelPort
	if (port == AuthenticatedChannelPort && channelChoice != "true") || (a.GamePilotMIDs != nil && !pilotMember) {
		port = 0
	}
	s := session{Mid: mid, ExpiresAt: time.Now().UTC().Add(2 * time.Hour), GameChannelPort: port, AuthenticatedRaidRecruitment: recruitment}
	a.mu.Lock()
	for t, x := range a.sessions {
		if x.Mid == mid || !time.Now().Before(x.ExpiresAt) {
			delete(a.sessions, t)
		}
	}
	a.sessions[token] = s
	a.mu.Unlock()
	result := map[string]any{"token": token, "mid": mid, "expiresAt": s.ExpiresAt, "gameReady": false}
	if s.GameChannelPort == AuthenticatedChannelPort {
		result["gameChannelPort"] = s.GameChannelPort
	}
	if s.AuthenticatedRaidRecruitment {
		result["authenticatedRaidRecruitment"] = true
	}
	reply(w, 200, result)
}
