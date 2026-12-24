package modlib

import "testing"

// effective_test.go —— MOD 列表的「生效」列（业主 2026-10-07：**安装与生效分两列**）。
//
// 「安装状态」只回答装没装；「生效」回答玩家真正关心的"现在到底生不生效"：
//   - 含 Go 钩子、但服务端程序里没有它 ⇒ 未生效（需编译服务端）  ← 警示色
//   - 只带 Lua 规则脚本               ⇒ 重启服务端后生效（脚本不参与编译）
//   - 其余（纯客户端层）              ⇒ 生效
//   - 没装                            ⇒ 空串（界面显示 —）
//
// 复用 serverstale_test.go 的夹具（同一 package）。

func TestEffectiveColumnStates(t *testing.T) {
	f := newStaleFixture(t)
	// 一颗"不含任何 mod 的"服务端程序（业主现场那种预编译包）。
	writeServerBinary(t, f.root, []byte("DFO 115us server binary, no mods bundled here\n"))

	byID := f.list(t)

	if got := byID["odyssey.hardcore"]; got.EffectiveState != "未生效（需编译服务端）" ||
		!got.EffectiveWarn || got.EffectiveNote == "" {
		t.Fatalf("含 Go 钩子且服务端程序里没有它 ⇒ 应当「未生效（需编译服务端）」+警示色+带说明，实际 %+v", got)
	}
	if got := byID["plain.script"]; got.EffectiveState != "重启服务端后生效" || got.EffectiveWarn {
		t.Fatalf("纯 Lua 规则脚本 ⇒ 应当「重启服务端后生效」且不是警示色，实际 %+v", got)
	}
	if got := byID["never.installed"]; got.EffectiveState != "" {
		t.Fatalf("没装的 mod 不该有生效状态（界面显示 —），实际 %q", got.EffectiveState)
	}
}

// 服务端程序里确实带着这个 mod（已编进去）⇒ 生效。
func TestEffectiveColumnInEffectWhenBinaryHasModID(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("DFO 115us server binary with odyssey.hardcore compiled in\n"))

	got := f.list(t)["odyssey.hardcore"]
	if got.ServerStale {
		t.Fatalf("程序里搜得到 id（且装得比程序早）⇒ 不该 stale：%+v", got)
	}
	if got.EffectiveState != "生效" || got.EffectiveWarn {
		t.Fatalf("已编进服务端程序 ⇒ 应当「生效」，实际 %+v", got)
	}
}
