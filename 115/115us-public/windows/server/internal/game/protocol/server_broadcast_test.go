// [115US-NEW:server-broadcast] 二开新增（上游基线无此文件）
package protocol

import (
	"bytes"
	"testing"
)

// 2026-10-21：NOTI86 SERVER_BROADCAST type 1 的字段顺序由客户端 sub_1452E31D0
// 的读取序固定为 success/actor/template/level/mode/instance。任何字段顺序或宽度
// 变动都会让客户端把角色名/等级读错位。
func TestServerBroadcastEnhancementLayout(t *testing.T) {
	got := ServerBroadcastEnhancement(true, 0x1234, 0x01020304, 13, EnhancementBroadcastAmplify, 0)
	want := []byte{
		1,    // type
		1,    // success
		0x34, 0x12, // actor
		0x04, 0x03, 0x02, 0x01, // template
		13, // level
		1,  // mode = amplify
		0, 0, 0, 0, // instance
	}
	if !bytes.Equal(got, want) {
		t.Fatalf("broadcast body = % x, want % x", got, want)
	}
	if body := ServerBroadcastEnhancement(false, 0x1234, 0x01020304, 12, EnhancementBroadcastReinforce, 0); body[1] != 0 || body[9] != 0 {
		t.Fatalf("failure body = % x", body)
	}
}
