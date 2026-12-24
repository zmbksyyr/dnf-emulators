package main

import (
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"dfolan/internal/inventory"
	"encoding/binary"
	"testing"

	"github.com/stretchr/testify/assert"
	"github.com/stretchr/testify/require"
)

// CMD81（品级箱/物品工具调整装备品级）和 205 是同一种事故：客户端发了包，服务端
// 既不分派也不回包，玩家看到「点使用没反应」（云服反馈 #8，2026-10-22 asd123）。
// 这条用例把分派钉住，并确认**失败一定有同 id 回包** —— 只记日志不回包，客户端窗口
// 会一直停在等待态，观感与「没实现」完全一样。
func TestQualityBoxDispatchIsWired(t *testing.T) {
	for _, verified := range []bool{false, true} {
		client, conn, events := newDispatchTestClient()
		body := make([]byte, 15)
		binary.LittleEndian.PutUint16(body[0:], 25)
		binary.LittleEndian.PutUint32(body[2:], 900000002)
		binary.LittleEndian.PutUint16(body[7:], 77)
		require.Equal(t, dispatchHandled, client.dispatch(&clientRequest{
			frame: wire.Frame{Type: 1, ID: protocol.ResetItemAttrOpcode}, plaintext: body, verified: verified}))
		if !verified {
			assert.Equal(t, "quality_box_rejected", (*events)[len(*events)-1]["kind"])
			assert.Zero(t, conn.Len(), "校验失败的包不能产生任何回包")
			continue
		}
		assert.Equal(t, "quality_box_dispatch_refused", (*events)[len(*events)-1]["kind"])
		raw := conn.Bytes()
		require.NoError(t, wire.ValidateServer(raw))
		assert.Equal(t, byte(1), raw[0])
		assert.Equal(t, protocol.ResetItemAttrOpcode, binary.LittleEndian.Uint16(raw[1:3]))
		payload, err := wire.DecryptPayload(client.keys, protocol.ResetItemAttrOpcode, raw[wire.ServerHeaderSize:])
		require.NoError(t, err)
		want := protocol.Refusal(protocol.ResetItemAttrErrNoItems)
		require.GreaterOrEqual(t, len(payload), len(want))
		assert.Equal(t, want, payload[:len(want)])
	}
}

// qualityBoxRefusalCode 决定客户端弹哪条 dstr，映射错位会让玩家看到「物品不足」这类
// 与真实原因无关的提示；逐类钉住。
func TestQualityBoxRefusalCodes(t *testing.T) {
	for _, tc := range []struct {
		kind inventory.RefusalKind
		want uint16
	}{
		{inventory.RefusalMaterials, protocol.ResetItemAttrErrNotEnoughMats},
		{inventory.RefusalEquipment, protocol.ResetItemAttrErrNotEquipment},
		{inventory.RefusalLimit, protocol.ResetItemAttrErrAlreadySealed},
		{inventory.RefusalUnsupported, protocol.ResetItemAttrErrBadTool},
		{inventory.RefusalItems, protocol.ResetItemAttrErrNoItems},
		{inventory.RefusalGeneric, protocol.ResetItemAttrErrNoItems},
	} {
		got := qualityBoxRefusalCode(inventory.Refuse(tc.kind, "x"))
		assert.Equal(t, tc.want, got, "拒绝类别 %d", tc.kind)
	}
}
