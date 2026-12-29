package characters

import (
	"bytes"
	"fmt"
	"golang.org/x/text/encoding/simplifiedchinese"
)

// Native CN narrow strings use the same GBK code page as mail recipients.
// SQLite keeps Unicode; lengths and offsets on the wire count encoded bytes.
func EncodeName(name string) ([]byte, error) {
	b, e := simplifiedchinese.GBK.NewEncoder().Bytes([]byte(name))
	if e != nil || len(b) < 1 || len(b) > 31 {
		return nil, fmt.Errorf("name outside native encoding/length")
	}
	return b, nil
}
func decodeName(b []byte) (string, error) {
	v, e := simplifiedchinese.GBK.NewDecoder().Bytes(b)
	if e != nil {
		return "", e
	}
	back, e := simplifiedchinese.GBK.NewEncoder().Bytes(v)
	if e != nil || !bytes.Equal(back, b) {
		return "", fmt.Errorf("invalid native name encoding")
	}
	return string(v), nil
}
