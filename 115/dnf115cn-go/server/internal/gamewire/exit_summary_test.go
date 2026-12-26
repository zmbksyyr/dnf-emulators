package gamewire

import (
	"bytes"
	"testing"
)

func TestStage4ExitSummaryReplyAndValidation(t *testing.T) {
	if ExitSummaryOpcode != 2286 || ExitSummaryStatisticsSize != 128 || ExitSummaryReplySize != 144 {
		t.Fatalf("exit summary constants = opcode %d statistics %d reply %d", ExitSummaryOpcode, ExitSummaryStatisticsSize, ExitSummaryReplySize)
	}

	stats := DefaultExitSummaryStatistics()
	if len(stats) != ExitSummaryStatisticsSize {
		t.Fatalf("default statistics bytes = %d, want %d", len(stats), ExitSummaryStatisticsSize)
	}
	if !bytes.Equal(stats, make([]byte, ExitSummaryStatisticsSize)) {
		t.Fatalf("default statistics must be 128 zero bytes: % x", stats)
	}
	stats[0] = 0xff
	fresh := DefaultExitSummaryStatistics()
	if fresh[0] != 0 || !bytes.Equal(fresh, make([]byte, ExitSummaryStatisticsSize)) {
		t.Fatalf("default statistics must be a fresh allocation: % x", fresh)
	}

	body, err := ExitSummaryReply(DefaultExitSummaryStatistics())
	if err != nil {
		t.Fatalf("default exit summary reply: %v", err)
	}
	if len(body) != ExitSummaryReplySize {
		t.Fatalf("exit summary reply bytes = %d, want %d", len(body), ExitSummaryReplySize)
	}
	if body[0] != 1 {
		t.Fatalf("exit summary reply status = %d, want 1", body[0])
	}
	for i := 1; i <= 128; i++ {
		if body[i] != 0 {
			t.Fatalf("exit summary default statistics byte[%d] = %d, want 0", i, body[i])
		}
	}
	for i := 129; i < 144; i++ {
		if body[i] != 0 {
			t.Fatalf("exit summary reply tail byte[%d] = %d, want 0", i, body[i])
		}
	}

	nonZero := make([]byte, ExitSummaryStatisticsSize)
	for i := range nonZero {
		nonZero[i] = byte(i)
	}
	body, err = ExitSummaryReply(nonZero)
	if err != nil {
		t.Fatalf("non-zero exit summary reply: %v", err)
	}
	if len(body) != ExitSummaryReplySize || body[0] != 1 {
		t.Fatalf("non-zero exit summary header = len %d status %d", len(body), body[0])
	}
	if !bytes.Equal(body[1:129], nonZero) {
		t.Fatalf("statistics not copied verbatim:\n got % x\nwant % x", body[1:129], nonZero)
	}
	if !bytes.Equal(body[129:], make([]byte, 15)) {
		t.Fatalf("exit summary non-zero reply tail must be zero: % x", body[129:])
	}

	for _, size := range []int{127, 129, 0} {
		bad := make([]byte, size)
		if reply, err := ExitSummaryReply(bad); err == nil {
			t.Fatalf("ExitSummaryReply(%d bytes) must fail, got % x", size, reply)
		}
	}
	if reply, err := ExitSummaryReply(nil); err == nil {
		t.Fatalf("ExitSummaryReply(nil) must fail, got % x", reply)
	}

	if err := ValidateExitSummaryRequest(nil); err != nil {
		t.Fatalf("nil exit summary request must be accepted: %v", err)
	}
	if err := ValidateExitSummaryRequest([]byte{}); err != nil {
		t.Fatalf("empty exit summary request must be accepted: %v", err)
	}
	for _, size := range []int{1, 16} {
		if err := ValidateExitSummaryRequest(make([]byte, size)); err == nil {
			t.Fatalf("exit summary request with %d-byte body must be rejected", size)
		}
	}
}
