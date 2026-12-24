package update

import (
	"os"
	"path/filepath"
	"testing"
)

// 曾故障同源：状态文件若由外部工具（带 BOM 地）写出，裸 json.Unmarshal 会读空，
// 于是"跟随上游"的基线被当成不存在，重装/重放全部文件。
func TestLoadStateToleratesBOM(t *testing.T) {
	root := t.TempDir()
	p := StatePath(root)
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	body := []byte(`{"endpoint":"https://example.invalid","branch":"main","baseline_sha":"abcdef1234567890"}`)
	if err := os.WriteFile(p, append([]byte{0xEF, 0xBB, 0xBF}, body...), 0o644); err != nil {
		t.Fatal(err)
	}

	st, err := LoadState(root)
	if err != nil {
		t.Fatal(err)
	}
	if st.Endpoint != "https://example.invalid" || st.BaselineSHA != "abcdef1234567890" {
		t.Fatalf("带 BOM 的状态文件应被读到，实际 %+v", st)
	}
}

// 没有 BOM 的常规文件行为不变（避免为了容错而改变原有路径）。
func TestLoadStateWithoutBOM(t *testing.T) {
	root := t.TempDir()
	if err := SaveState(root, FollowState{Endpoint: "https://example.invalid", Branch: "dev"}); err != nil {
		t.Fatal(err)
	}
	st, err := LoadState(root)
	if err != nil {
		t.Fatal(err)
	}
	if st.Endpoint != "https://example.invalid" || st.Branch != "dev" {
		t.Fatalf("常规状态文件读取异常：%+v", st)
	}
}
