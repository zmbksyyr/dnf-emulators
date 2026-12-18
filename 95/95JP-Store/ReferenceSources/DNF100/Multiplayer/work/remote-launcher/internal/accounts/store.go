package accounts

import (
	"crypto/pbkdf2"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"sync"
	"time"
	"unicode/utf8"
)

const Iterations = 600000

var ErrCredentials = errors.New("账号或密码错误")
var ErrExists = errors.New("账号名称已被使用")
var usernamePattern = regexp.MustCompile(`^[a-z0-9_]{3,24}$`)

type Account struct {
	Username   string    `json:"username"`
	Mid        uint32    `json:"mid"`
	Salt       string    `json:"salt"`
	Hash       string    `json:"hash"`
	Iterations int       `json:"iterations"`
	CreatedAt  time.Time `json:"createdAt"`
}
type diskState struct {
	Version  int                `json:"version"`
	NextMid  uint32             `json:"nextMid"`
	Accounts map[string]Account `json:"accounts"`
}
type Store struct {
	mu    sync.Mutex
	path  string
	state diskState
}

func Open(path string) (*Store, error) {
	s := &Store{path: path, state: diskState{Version: 1, NextMid: 100001, Accounts: map[string]Account{}}}
	b, e := os.ReadFile(path)
	if errors.Is(e, os.ErrNotExist) {
		return s, nil
	}
	if e != nil {
		return nil, e
	}
	if e = json.Unmarshal(b, &s.state); e != nil {
		return nil, fmt.Errorf("account store invalid: %w", e)
	}
	if s.state.Version != 1 || s.state.NextMid < 100001 || s.state.Accounts == nil {
		return nil, errors.New("unsupported account store")
	}
	mids := map[uint32]bool{}
	for name, a := range s.state.Accounts {
		salt, se := hex.DecodeString(a.Salt)
		hash, he := hex.DecodeString(a.Hash)
		if name != a.Username || !usernamePattern.MatchString(name) || a.Mid < 100001 || a.Mid >= s.state.NextMid || mids[a.Mid] || se != nil || len(salt) != 16 || he != nil || len(hash) != 32 || a.Iterations < Iterations || a.Iterations > 2000000 {
			return nil, errors.New("account store consistency check failed")
		}
		mids[a.Mid] = true
	}
	return s, nil
}
func normalize(name string) string { return strings.ToLower(strings.TrimSpace(name)) }
func Validate(name, password string) error {
	if !usernamePattern.MatchString(normalize(name)) {
		return errors.New("账号需为 3–24 位英文字母、数字或下划线")
	}
	if !utf8.ValidString(password) || utf8.RuneCountInString(password) < 8 || len(password) > 256 {
		return errors.New("密码至少 8 个字符，最多 256 字节")
	}
	return nil
}
func (s *Store) Register(name, password string) (uint32, error) {
	if e := Validate(name, password); e != nil {
		return 0, e
	}
	name = normalize(name)
	salt := make([]byte, 16)
	if _, e := rand.Read(salt); e != nil {
		return 0, e
	}
	hash, e := pbkdf2.Key(sha256.New, password, salt, Iterations, 32)
	if e != nil {
		return 0, e
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if _, ok := s.state.Accounts[name]; ok {
		return 0, ErrExists
	}
	if s.state.NextMid == ^uint32(0) {
		return 0, errors.New("account capacity exceeded")
	}
	mid := s.state.NextMid
	s.state.Accounts[name] = Account{Username: name, Mid: mid, Salt: hex.EncodeToString(salt), Hash: hex.EncodeToString(hash), Iterations: Iterations, CreatedAt: time.Now().UTC()}
	s.state.NextMid++
	if e := s.save(); e != nil {
		delete(s.state.Accounts, name)
		s.state.NextMid--
		return 0, e
	}
	return mid, nil
}
func (s *Store) Authenticate(name, password string) (uint32, error) {
	s.mu.Lock()
	a, ok := s.state.Accounts[normalize(name)]
	s.mu.Unlock()
	salt := make([]byte, 16)
	iterations := Iterations
	if ok {
		salt, _ = hex.DecodeString(a.Salt)
		iterations = a.Iterations
	}
	hash, e := pbkdf2.Key(sha256.New, password, salt, iterations, 32)
	if e != nil {
		return 0, e
	}
	expected, _ := hex.DecodeString(a.Hash)
	if !ok || subtle.ConstantTimeCompare(expected, hash) != 1 {
		return 0, ErrCredentials
	}
	return a.Mid, nil
}

func (s *Store) ValidatePilotMIDs(allowed map[uint32]struct{}) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if len(allowed) == 0 || len(s.state.Accounts) != len(allowed) {
		return errors.New("pilot store must contain exactly the configured test accounts")
	}
	for _, account := range s.state.Accounts {
		if _, ok := allowed[account.Mid]; !ok {
			return errors.New("pilot account MID does not match the listener allowlist")
		}
	}
	return nil
}

func (s *Store) save() error {
	if e := os.MkdirAll(filepath.Dir(s.path), 0700); e != nil {
		return e
	}
	b, e := json.MarshalIndent(s.state, "", "  ")
	if e != nil {
		return e
	}
	f, e := os.CreateTemp(filepath.Dir(s.path), ".accounts-*.tmp")
	if e != nil {
		return e
	}
	defer os.Remove(f.Name())
	if e = f.Chmod(0600); e != nil {
		f.Close()
		return e
	}
	if _, e = f.Write(b); e != nil {
		f.Close()
		return e
	}
	if e = f.Sync(); e != nil {
		f.Close()
		return e
	}
	if e = f.Close(); e != nil {
		return e
	}
	return os.Rename(f.Name(), s.path)
}
