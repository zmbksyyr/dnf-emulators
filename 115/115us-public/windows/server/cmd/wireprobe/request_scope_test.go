package main

import (
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"testing"
)

func TestDungeonRequestsReachVerifiedHandlers(t *testing.T) {
	keys := make([]byte, wire.SessionKeyBytes)
	for i := range keys {
		keys[i] = byte(i%127 + 1)
	}
	for _, id := range []uint16{6, 15, 16, 28, 29, 37, 38, 39, 40, 42, 43, 45, 46, 69, 70, 71, 72, 117, 132, 191, 451, 637, 1950, 1951, 2377} {
		if !observedGameRequest(id) {
			t.Fatalf("implemented command%d never decrypted", id)
		}
	}
	if !dungeonRequest(40) {
		t.Fatal("ordinary player death never reaches dungeon handler")
	}
	if observedGameRequest(2127) {
		t.Fatal("retaining process scan")
	}
	p := make([]byte, 21)
	p[0] = 9
	p[1] = 16
	c, e := wire.EncryptPayload(keys, 43, p)
	if e != nil {
		t.Fatal(e)
	}
	decoded, e := wire.DecryptPayload(keys, 43, c)
	if e != nil {
		t.Fatal(e)
	}
	if _, e = protocol.DecodePickup(decoded); e != nil {
		t.Fatal("pickup decoder refuses actual cipher padding", len(decoded), e)
	}
}

// 反馈 #10「自动吃药设置后应用保存无效」目前只有命令名、没有包格式：
// 这一族必须**每次都留正文**，否则玩家偶尔点一次就落在采样上限外，取证永远闭环不了。
func TestOptionEvidenceRequestsKeepEveryBody(t *testing.T) {
	for _, id := range []uint16{197, 198, 439, 482, 2180, 2181} {
		if !optionEvidenceRequest(id) {
			t.Fatalf("command%d 没有登记为设置取证", id)
		}
		seen := map[uint16]int{id: BodySampleLimit}
		if !retainRequestBody(id, seen) {
			t.Fatalf("command%d 的正文被采样上限挡掉了", id)
		}
	}
	if optionEvidenceRequest(2127) || retainRequestBody(2127, map[uint16]int{2127: BodySampleLimit}) {
		t.Fatal("高频遥测命令不该整体放行取证")
	}
}
