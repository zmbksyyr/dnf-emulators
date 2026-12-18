package accounts

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestRegistrationPersistenceAndCredentials(t *testing.T) {
	path := filepath.Join(t.TempDir(), "accounts.json")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	mid, e := s.Register(" Player_One ", "Test-only-password-123")
	if e != nil || mid != 100001 {
		t.Fatalf("register %d %v", mid, e)
	}
	if _, e = s.Register("PLAYER_ONE", "different-password"); e != ErrExists {
		t.Fatalf("duplicate %v", e)
	}
	if _, e = s.Authenticate("player_one", "wrong-password"); e != ErrCredentials {
		t.Fatalf("wrong password %v", e)
	}
	if _, e = s.Authenticate("missing", "wrong-password"); e != ErrCredentials {
		t.Fatal(e)
	}
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	if got, e := s.Authenticate("PLAYER_ONE", "Test-only-password-123"); e != nil || got != mid {
		t.Fatalf("restart %d %v", got, e)
	}
	second, e := s.Register("second_player", "Second-test-password")
	if e != nil || second == mid {
		t.Fatalf("MID collision %v", e)
	}
	b, _ := os.ReadFile(path)
	if strings.Contains(string(b), "Test-only-password") {
		t.Fatal("plaintext password persisted")
	}
}
func TestCorruptStoreRefused(t *testing.T) {
	path := filepath.Join(t.TempDir(), "accounts.json")
	os.WriteFile(path, []byte(`{"version":1,"nextMid":100002,"accounts":{"bad":{"username":"bad","mid":100001}}}`), 0600)
	if _, e := Open(path); e == nil {
		t.Fatal("corrupt store accepted")
	}
}
func TestValidation(t *testing.T) {
	for _, v := range []struct{ n, p string }{{"a", "password123"}, {"x../y", "password123"}, {"valid_name", "short"}} {
		if Validate(v.n, v.p) == nil {
			t.Fatal("invalid credentials accepted")
		}
	}
}
