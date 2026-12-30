package dnfbridge

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"io"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"time"
)

// One independent bearer ticket per successful launcher login. Only its digest
// stays in memory. The session table, not a request field, selects the role.
type assistLogin struct {
	account string
	expires time.Time
	last    time.Time
}

// All ticket table operations share the login replacement lock.
func (p *accountLoginSessions) issuePlayerTicket(account string) string {
	now := time.Now()
	if p.playerTickets == nil {
		p.playerTickets = make(map[[32]byte]assistLogin)
	}
	for key, entry := range p.playerTickets {
		if entry.account == account || !entry.expires.After(now) {
			delete(p.playerTickets, key)
		}
	}
	var random [32]byte
	rand.Read(random[:])
	value := hex.EncodeToString(random[:])
	p.playerTickets[sha256.Sum256([]byte(value))] = assistLogin{account: account, expires: now.Add(12 * time.Hour)}
	return value
}
func (p *accountLoginSessions) playerTicketSession(hash [32]byte) (string, *gameSession, string) {
	p.mu.Lock()
	defer p.mu.Unlock()
	entry, ok := p.playerTickets[hash]
	now := time.Now()
	if !ok || !entry.expires.After(now) {
		delete(p.playerTickets, hash)
		return "", nil, "cap"
	}
	if now.Sub(entry.last) < 100*time.Millisecond {
		return "", nil, "busy"
	}
	entry.last = now
	p.playerTickets[hash] = entry
	var target *gameSession
	for session, id := range p.sessions {
		if id == entry.account && !session.loginRevoked.Load() {
			if target != nil {
				return "", nil, "busy"
			}
			target = session
		}
	}
	if target == nil {
		return "", nil, "offline"
	}
	return entry.account, target, ""
}

// Never accept raw console commands, account IDs, character IDs or privileges.
type playerAssistRequest struct {
	Action, Direction, Phase, Req, Snap string
	Grades                              []int
}

func assistHex(s string, n int) bool {
	if len(s) != n {
		return false
	}
	_, e := hex.DecodeString(s)
	return e == nil
}
func (q playerAssistRequest) arguments() ([]string, bool) {
	switch q.Action {
	case "status", "sss":
		return nil, true
	case "tp":
		switch q.Direction {
		case "left", "right", "up", "down":
			return []string{q.Direction}, true
		}
		return nil, false
	case "disjoint", "sell":
		if q.Phase == "commit" {
			return []string{"commit", q.Snap, "--req", q.Req}, assistHex(q.Snap, 40) && assistHex(q.Req, 32)
		}
		if q.Phase != "preview" {
			return nil, false
		}
	case "pick":
		if !assistHex(q.Req, 32) {
			return nil, false
		}
	default:
		return nil, false
	}
	if len(q.Grades) == 0 || len(q.Grades) > 6 {
		return nil, false
	}
	var args []string
	if q.Action != "pick" {
		args = append(args, "preview")
	}
	for _, grade := range q.Grades {
		if grade < 0 || grade > 5 {
			return nil, false
		}
		args = append(args, strconv.Itoa(grade))
	}
	if q.Action == "pick" {
		args = append(args, "--req", q.Req)
	}
	return args, true
}

func (a *accountAPIServer) servePlayerAssist(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	fail := func(code int, reason, message string) {
		writeAccountAPIJSON(w, code, assistErrorReply{Err: reason, Out: message})
	}
	bearer, ok := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer ")
	if r.Method != "POST" || !ok || !assistHex(bearer, 64) {
		fail(401, "cap", "请从登录器重新启动内辅")
		return
	}
	d := json.NewDecoder(http.MaxBytesReader(w, r.Body, 2048))
	d.DisallowUnknownFields()
	var q playerAssistRequest
	if d.Decode(&q) != nil || d.Decode(new(any)) != io.EOF {
		fail(400, "badargs", "参数错误")
		return
	}
	args, ok := q.arguments()
	if !ok {
		fail(400, "badargs", "请求参数无效")
		return
	}
	s := a.service
	p := &s.accountLogins
	hash := sha256.Sum256([]byte(bearer))
	account, session, code := p.playerTicketSession(hash)
	if code == "cap" {
		fail(401, code, "内辅凭据已过期")
		return
	}
	if code != "" {
		fail(200, code, "请先进入角色，稍后再试")
		return
	}
	id, ok := s.boundGameSessionCharacterSnapshot(session)
	if !ok || id.generation == 0 {
		fail(200, "offline", "请先选择角色")
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 5*time.Second)
	defer cancel()
	var reply any
	err := s.callGameSession(ctx, session, "open-player-assist", func() error {
		p.mu.Lock()
		entry, valid := p.playerTickets[hash]
		valid = valid && entry.account == account && p.sessions[session] == account && entry.expires.After(time.Now())
		p.mu.Unlock()
		if !valid || session.loginRevoked.Load() || !s.boundGameSessionCharacterCurrent(id) || !session.accountFromToken || session.accountID != account {
			return errLoginReplaced
		}
		if q.Action == "status" {
			reply = map[string]any{"ok": true, "features": playerAssistFeatures, "townReady": session.loginBannerReady()}
			return nil
		}
		if !slices.Contains(playerAssistFeatures[:], q.Action) {
			reply = assistErrorReply{Err: "badargs", Out: "不支持的内辅操作"}
			return nil
		}
		var out string
		switch q.Action {
		case "tp":
			out = s.gmTeleport(session, args, false)
		case "sss":
			out = s.gmForceSSS(session, nil)
		case "pick":
			out = s.gmPickupAll(session, args)
		case "sell":
			out = s.gmAssistSell(session, args)
		case "disjoint":
			out = s.gmDisjoint(session, args)
		}
		if raw, ok := strings.CutPrefix(out, assistReplyPrefix); ok && json.Valid([]byte(raw)) {
			reply = json.RawMessage(raw)
		} else {
			reply = map[string]any{"ok": true, "out": out}
		}
		return nil
	})
	if err != nil {
		fail(200, "busy", "角色状态变化，请稍后重试")
		return
	}
	writeAccountAPIJSON(w, 200, reply)
}
