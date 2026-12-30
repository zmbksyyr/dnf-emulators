package gmtool

import (
	"crypto/rand"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"net/http"
	"os"
	"strings"
	"time"

	"dnf90.local/gateway/internal/platform/filex"
)

const (
	// accessTokenBytes 是新访问 Token 的熵：32 字节 = 256 bit，base64url 后 43 字符。
	// 与登录会话用的随机源一致（crypto/rand），不可猜测。
	accessTokenBytes = 32
	// accessTokenStateVersion 是落盘文件的格式版本。
	accessTokenStateVersion = 1
	// accessTokenFingerprintLen 是审计里展示的指纹尾号长度（后 6 位）。
	accessTokenFingerprintLen = 6
)

// accessTokenState 是「重新生成访问 Token」的持久化格式。
//
// **只保存 SHA-256 指纹，不保存明文**：进程重启后照旧校验新 Token，
// 而磁盘泄露也拿不到可用凭据。明文只在 rotate 的那一次 HTTP 响应里出现。
type accessTokenState struct {
	Version     int    `json:"version"`
	SHA256      string `json:"sha256"`
	Fingerprint string `json:"fingerprint"`
	RotatedAt   string `json:"rotatedAt"`
}

// loginKeySHA256 返回当前用于校验登录的凭据 SHA-256（hex）。
//
// cfg.LoginKeySHA256 只是受保护配置里的初始值；磁盘上持久化的 rotate 结果
// 会覆盖它，所以运行期重新生成和重启恢复都读这里。
func (s *Server) loginKeySHA256() string {
	if s == nil {
		return ""
	}
	s.accessMu.RLock()
	defer s.accessMu.RUnlock()
	if s.accessHash != "" {
		return s.accessHash
	}
	return s.cfg.LoginKeySHA256
}

func (s *Server) setLoginKeySHA256(hash string) {
	s.accessMu.Lock()
	s.accessHash = hash
	s.accessMu.Unlock()
}

// accessTokenStatePath 返回 rotate 结果的落盘位置；空表示该部署不支持重新生成。
func (s *Server) accessTokenStatePath() string {
	if s.cfg.AccessTokenStatePath != "" {
		return s.cfg.AccessTokenStatePath
	}
	if s.cfg.SessionStorePath != "" {
		return s.cfg.SessionStorePath + ".token.json"
	}
	return ""
}

// accessTokenAuditPath 是审计追加文件：每次重新生成记一行 JSON，绝不含明文。
func (s *Server) accessTokenAuditPath() string {
	path := s.accessTokenStatePath()
	if path == "" {
		return ""
	}
	return path + ".audit.jsonl"
}

// validAccessTokenSHA256 只接受小写 hex 的 SHA-256。
func validAccessTokenSHA256(value string) bool {
	if len(value) != 64 || strings.ToLower(value) != value {
		return false
	}
	_, err := hex.DecodeString(value)
	return err == nil
}

// fingerprintOf 取校验值的后 6 位作为展示/审计指纹；明文从不参与。
func fingerprintOf(hash string) string {
	if len(hash) < accessTokenFingerprintLen {
		return ""
	}
	return hash[len(hash)-accessTokenFingerprintLen:]
}

// loadRotatedAccessToken 应用上一次重新生成的凭据。它在服务器开始服务之前
// 调用：配置里的旧 Token 一旦被 rotate 覆盖，重启后也不会复活。
//
// 与 loadRememberedSessions 一样按“失败即拒绝启动”处理：状态文件损坏时宁可
// 启动失败让运维介入，也不悄悄退回旧凭据。
func (s *Server) loadRotatedAccessToken() error {
	path := s.accessTokenStatePath()
	if path == "" {
		return nil
	}
	raw, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		return nil
	}
	if err != nil || len(raw) > 64<<10 {
		return errors.New("rotated access token state unavailable")
	}
	var saved accessTokenState
	if json.Unmarshal(raw, &saved) != nil || saved.Version != accessTokenStateVersion || !validAccessTokenSHA256(saved.SHA256) {
		return errors.New("rotated access token state invalid")
	}
	s.setLoginKeySHA256(saved.SHA256)
	return nil
}

// sessionRemembered 判断当前请求的 Cookie 是否来自「记住连接」会话。
// rotate 时据此决定重连后是否继续保持 30 天记忆。
func (s *Server) sessionRemembered(token string) bool {
	if token == "" {
		return false
	}
	key := sessionDigest(token)
	s.mu.Lock()
	defer s.mu.Unlock()
	_, ok := s.remembered[key]
	return ok
}

// auditAccessTokenRotation 追加一条审计记录。字段固定为“谁、何时、旧/新指纹”，
// 不含明文 Token，也不含会话 Cookie。
func (s *Server) auditAccessTokenRotation(r *http.Request, result, oldFingerprint, newFingerprint, reason string) {
	path := s.accessTokenAuditPath()
	if path == "" {
		return
	}
	record := map[string]any{
		"time":           time.Now().UTC().Format(time.RFC3339),
		"event":          "access_token.rotate",
		"result":         result,
		"actor":          "console-session",
		"remoteAddr":     clientIP(r),
		"oldFingerprint": oldFingerprint,
		"newFingerprint": newFingerprint,
	}
	if cookie, err := r.Cookie(CookieName); err == nil && cookie != nil && cookie.Value != "" {
		record["sessionFingerprint"] = fingerprintOf(sessionDigest(cookie.Value))
	}
	if reason != "" {
		record["reason"] = reason
	}
	line, err := json.Marshal(record)
	if err != nil {
		return
	}
	line = append(line, '\n')
	f, err := os.OpenFile(path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o600)
	if err != nil {
		return
	}
	_, _ = f.Write(line)
	_ = f.Close()
}

// handleRotateAccessToken 重新生成访问 Token（POST /api/auth/token/rotate）。
//
// 契约：
//   - 必须带当前 console 会话 Cookie，否则 401 + loginRequired；
//   - 新 Token 用 crypto/rand 生成（256 bit），只把 SHA-256 落盘；
//   - 旧 Token 立即可失效：内存校验值切到新值，所有活动会话与「记住连接」清空；
//   - 新 Token 明文只在本次响应的 data 里出现一次，审计/日志只记后 6 位指纹。
//
// 旧凭据失效后当前会话也一并作废，前端拿到新 Token 后立即用它重新登录，
// 这样“重连”本身就是对新凭据有效性的端到端验证。
func (s *Server) handleRotateAccessToken(w http.ResponseWriter, r *http.Request) {
	// 轮到本次请求时再检查登录状态，防止同一会话并发轮换两次。
	s.rotateMu.Lock()
	defer s.rotateMu.Unlock()
	cookie, err := r.Cookie(CookieName)
	if err != nil || cookie == nil || cookie.Value == "" || !s.authenticated(r) {
		w.Header().Set("Content-Type", "application/json; charset=utf-8")
		w.WriteHeader(http.StatusUnauthorized)
		_ = json.NewEncoder(w).Encode(map[string]any{
			"success":       false,
			"error":         "请先登录。",
			"loginRequired": true,
		})
		return
	}
	if !managementOriginAllowed(r) {
		v1Fail(w, r, http.StatusForbidden, "origin_required", "来源验证失败", false)
		return
	}
	if !s.v1CheckWrite(w, r) {
		return
	}

	statePath := s.accessTokenStatePath()
	if statePath == "" {
		s.auditAccessTokenRotation(r, "failed", s.currentCredentialFingerprint(), "", "state_path_missing")
		writeFailure(w, "当前部署未配置可持久化的访问凭据存储，无法重新生成 Token")
		return
	}
	raw := make([]byte, accessTokenBytes)
	if _, err := rand.Read(raw); err != nil {
		s.auditAccessTokenRotation(r, "failed", s.currentCredentialFingerprint(), "", "random_source_unavailable")
		writeFailure(w, "新 Token 生成失败，请稍后重试")
		return
	}
	token := base64.RawURLEncoding.EncodeToString(raw)
	digest := sha256Sum(token)
	newHash := hex.EncodeToString(digest[:])
	oldHash := s.loginKeySHA256()
	if oldHash == "" {
		// 口令模式（只配置了 Password）时，旧凭据指纹取 Password 的 SHA-256。
		passwordDigest := sha256Sum(s.cfg.Password)
		oldHash = hex.EncodeToString(passwordDigest[:])
	}
	oldFingerprint := fingerprintOf(oldHash)
	newFingerprint := fingerprintOf(newHash)
	rotatedAt := time.Now().UTC().Format(time.RFC3339)
	remembered := s.sessionRemembered(cookie.Value)

	savedState, err := json.Marshal(accessTokenState{
		Version:     accessTokenStateVersion,
		SHA256:      newHash,
		Fingerprint: newFingerprint,
		RotatedAt:   rotatedAt,
	})
	if err == nil {
		err = filex.AtomicWriteFile(statePath, savedState, 0o600)
	}
	if err != nil {
		s.cfg.Logger("gm-access-token-rotate-failed", "action", "rotate", "reason", "state_write_failed")
		s.auditAccessTokenRotation(r, "failed", oldFingerprint, newFingerprint, "state_write_failed")
		writeFailure(w, "新 Token 保存失败，访问凭据未变更；请稍后重试")
		return
	}

	// 旧凭据立即失效：活动会话与「记住连接」全部清退。持久化的 remembered
	// 文件以新凭据身份重写，旧身份的文件内容重启后也不会被再次接受。
	s.mu.Lock()
	s.setLoginKeySHA256(newHash)
	invalidatedSessions := len(s.sessions)
	invalidatedRemembered := len(s.remembered)
	s.sessions = make(map[string]time.Time)
	for key := range s.remembered {
		delete(s.remembered, key)
	}
	var sessionErr error
	if s.cfg.SessionStorePath != "" {
		sessionErr = s.saveRememberedSessions()
	}
	s.mu.Unlock()
	if sessionErr != nil {
		// 凭据已经切换成功；记忆文件写失败最坏只是重启后需要重新登录。
		s.cfg.Logger("gm-access-token-session-store-failed", "action", "rotate", "reason", "session_store_write_failed")
	}

	s.auditAccessTokenRotation(r, "ok", oldFingerprint, newFingerprint, "")
	s.cfg.Logger("gm-access-token-rotated", "action", "rotate", "old_fingerprint", oldFingerprint, "new_fingerprint", newFingerprint, "invalidated_sessions", invalidatedSessions, "invalidated_remembered", invalidatedRemembered)
	writeOK(w, map[string]any{
		"token":       token,
		"fingerprint": newFingerprint,
		"remember":    remembered,
		"rotatedAt":   rotatedAt,
	})
}

// currentCredentialFingerprint 是失败审计用的“旧凭据指纹”（成功路径单独算）。
func (s *Server) currentCredentialFingerprint() string {
	hash := s.loginKeySHA256()
	if hash == "" {
		passwordDigest := sha256Sum(s.cfg.Password)
		hash = hex.EncodeToString(passwordDigest[:])
	}
	return fingerprintOf(hash)
}
