package modkit

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 生成文件必须与 mods/ 下**真实存在的** mod 目录一致 —— 编译前重算这条判据的守门用例。
//
// 现场（2026-10-06）：`giveaway.random-equipment` 的目录被删了，生成文件里却留着它的 import，
// `go build` 于是报 `package … is not in std`（模块里找不到就按标准库去 GOROOT 找）。
// 反方向同样致命：本机装了别人没有的 mod、又把 import 推上去，别人一编就断。
func TestSyncServerModsGenFollowsInstalledDirs(t *testing.T) {
	module := t.TempDir()
	modsDir := filepath.Join(module, ServerModsDir)
	if err := os.MkdirAll(modsDir, 0o755); err != nil {
		t.Fatal(err)
	}
	genPath := filepath.Join(modsDir, serverModsGenFile)

	// 空目录（一个 mod 都没装）：写"没有任何 mod"的合法文件，而且**重复调用零写入**。
	changed, err := SyncServerModsGen(module)
	if err != nil || !changed {
		t.Fatalf("空 mods/ 应当写出干净形态：changed=%v err=%v", changed, err)
	}
	clean, err := os.ReadFile(genPath)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(clean), "func RegisterMods() {}") || strings.Contains(string(clean), "import (") {
		t.Fatalf("干净形态应当没有 import：\n%s", clean)
	}
	if changed, err = SyncServerModsGen(module); err != nil || changed {
		t.Fatalf("幂等：内容没变就不该写盘：changed=%v err=%v", changed, err)
	}

	// 装一个 mod（只要目录里有组织文件就算已装）：加载器立刻跟着变。
	writeInstalledMod(t, modsDir, "a.mod")
	changed, err = SyncServerModsGen(module)
	if err != nil || !changed {
		t.Fatalf("新增已装 mod 后应当重写：changed=%v err=%v", changed, err)
	}
	withA, err := os.ReadFile(genPath)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(withA), `"dfolan/mods/a.mod"`) {
		t.Fatalf("加载器里应当有 a.mod：\n%s", withA)
	}
	if strings.Contains(string(withA), "giveaway.random-equipment") {
		t.Fatalf("加载器不许留着不存在的 mod：\n%s", withA)
	}

	// 把那个 mod 的目录删掉（等价于现场那次删除）：下一次重算必须把 import 摘掉。
	if err := os.RemoveAll(filepath.Join(modsDir, "a.mod")); err != nil {
		t.Fatal(err)
	}
	if changed, err = SyncServerModsGen(module); err != nil || !changed {
		t.Fatalf("删掉 mod 目录后应当重算：changed=%v err=%v", changed, err)
	}
	after, err := os.ReadFile(genPath)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Contains(string(after), "a.mod") {
		t.Fatalf("目录都没了，import 不许留在加载器里：\n%s", after)
	}
	if !strings.Contains(string(after), "func RegisterMods() {}") {
		t.Fatalf("回到干净形态才对：\n%s", after)
	}
}

// mods/ 目录不存在时什么都不做（不建目录、不写文件）：那不是这套布局的树。
func TestSyncServerModsGenNoModsDirIsNoop(t *testing.T) {
	module := t.TempDir()
	changed, err := SyncServerModsGen(module)
	if err != nil || changed {
		t.Fatalf("没有 mods/ 时应当什么都不做：changed=%v err=%v", changed, err)
	}
	if _, statErr := os.Stat(filepath.Join(module, ServerModsDir)); !os.IsNotExist(statErr) {
		t.Fatal("不许顺手把 mods/ 建出来")
	}
}

// writeInstalledMod 造一个"看起来已装"的 mod 目录（引擎认的判据是组织文件或来源标记）。
func writeInstalledMod(t *testing.T, modsDir, id string) {
	t.Helper()
	dir := filepath.Join(modsDir, id)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	manifest := `{"schema":2,"id":"` + id + `","name":"` + id + `","version":"1.0.0","layers":{"server":{}}}`
	if err := os.WriteFile(filepath.Join(dir, ManifestFile), []byte(manifest), 0o644); err != nil {
		t.Fatal(err)
	}
}
