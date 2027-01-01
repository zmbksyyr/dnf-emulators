package dnfbridge

import (
	"crypto/sha256"
	"strings"
	"testing"
)

func TestOpenAssistScopes(t *testing.T) {
	var sessions accountLoginSessions
	var a, b gameSession
	sessions.sessions = map[*gameSession]string{&a: "one", &b: "two"}
	token := sessions.issuePlayerTicket("one")
	hash := sha256.Sum256([]byte(token))
	id, session, code := sessions.playerTicketSession(hash)
	if code != "" || id != "one" || session != &a {
		t.Fatal("role mismatch")
	}
	sessions.issuePlayerTicket("one")
	if _, _, code = sessions.playerTicketSession(hash); code != "cap" {
		t.Fatal("ticket survived a login replacement")
	}
	for _, q := range []playerAssistRequest{{Action: "gm_command"}, {Action: "tp", Direction: "1"}, {Action: "pick", Grades: []int{7}, Req: strings.Repeat("a", 32)}, {Action: "sell", Phase: "commit"}, {Action: "disjoint", Phase: "preview"}} {
		if _, ok := q.arguments(); ok {
			t.Fatal("unapproved request accepted")
		}
	}
	for _, q := range []playerAssistRequest{{Action: "tp", Direction: "left"}, {Action: "pick", Grades: []int{0, 1}, Req: strings.Repeat("a", 32)}, {Action: "sell", Phase: "preview", Grades: []int{1}}, {Action: "disjoint", Phase: "commit", Req: strings.Repeat("b", 32), Snap: strings.Repeat("1", 40)}} {
		if _, ok := q.arguments(); !ok {
			t.Fatal("valid request rejected")
		}
	}
}
