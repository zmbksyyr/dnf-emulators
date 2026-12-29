package characters

import (
	"os"
	"path/filepath"
	"testing"
)

// cerashop_avatar_entry_delay 是 v91 新增的配置项:"进游戏"到"推装扮栏存货"之间的等待秒数。
// 它只接受 0..120,越界按配置错误拒绝 —— 与其它配置一样,不猜、不截断。
func TestWalletAvatarEntryDelayIsBoundedAndDefaultsToZero(t *testing.T) {
	write := func(t *testing.T, body string) string {
		t.Helper()
		path := filepath.Join(t.TempDir(), "wallet.json")
		if e := os.WriteFile(path, []byte(body), 0o600); e != nil {
			t.Fatal(e)
		}
		return path
	}

	// 缺省 = 0(与打开之前的行为一致:主循环第一圈就投递)。
	w, e := LoadWallet(write(t, `{"cera":1000}`))
	if e != nil || w.CeraShopAvatarEntryDelay != 0 {
		t.Fatalf("absent delay: got %d err %v", w.CeraShopAvatarEntryDelay, e)
	}

	// 配 3 秒:读出来就是 3。
	w, e = LoadWallet(write(t, `{"cera":1000,"cerashop_avatar_entry_probe":true,"cerashop_avatar_entry_delay":3}`))
	if e != nil {
		t.Fatal(e)
	}
	if !w.CeraShopAvatarEntryProbe || w.CeraShopAvatarEntryDelay != 3 {
		t.Fatalf("probe=%v delay=%d, want true/3", w.CeraShopAvatarEntryProbe, w.CeraShopAvatarEntryDelay)
	}

	for _, bad := range []string{
		`{"cerashop_avatar_entry_delay":-1}`,
		`{"cerashop_avatar_entry_delay":121}`,
	} {
		if _, e = LoadWallet(write(t, bad)); e == nil {
			t.Fatalf("config %s must be refused", bad)
		}
	}
}
