package gamewire

import "fmt"

const (
	ExitSummaryOpcode         uint16 = 2286
	ExitSummaryStatisticsSize        = 128
	ExitSummaryReplySize             = 144
)

// DefaultExitSummaryStatistics returns a fresh 128-byte all-zero statistics
// block, matching Cn115BootstrapOptions.ExitSummaryStatisticsHex ("0" * 256).
func DefaultExitSummaryStatistics() []byte {
	return make([]byte, ExitSummaryStatisticsSize)
}

// ExitSummaryReply encodes the 144-byte opcode 2286 success body:
// [0]=1, [1:129]=128-byte statistics, [129:144]=0.
func ExitSummaryReply(statistics []byte) ([]byte, error) {
	if len(statistics) != ExitSummaryStatisticsSize {
		return nil, fmt.Errorf("exit summary statistics length = %d, want %d", len(statistics), ExitSummaryStatisticsSize)
	}
	body := make([]byte, ExitSummaryReplySize)
	body[0] = 1
	copy(body[1:1+ExitSummaryStatisticsSize], statistics)
	return body, nil
}

// ValidateExitSummaryRequest checks the opcode 2286 request body, which is
// empty (the client sends a 13-byte frame: 13-byte header plus empty body).
func ValidateExitSummaryRequest(plain []byte) error {
	if len(plain) != 0 {
		return fmt.Errorf("exit summary request body length = %d, want 0", len(plain))
	}
	return nil
}
