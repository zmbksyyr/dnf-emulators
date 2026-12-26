package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"math"
)

// UserInfoBasic is the empty-equipment shape of current CN 145a934d0.
// The two opaque fixed blocks are 164 and 124 bytes in this exact build.
// Their empty state is parser-verified and is separate from gameplay rules.
//
// mode is the per-character Arad Odyssey selector of this client. Native
// reader 145a94bd5 consumes one byte and stores it at info+0x664, and that
// field is what every odyssey test in the client compares
// (14044e650 and ten sibling sites: cmp byte ptr [rax+0x664], 5). The
// retained native cursor oracle places the byte at 305+len(name) in this
// buffer for every name length tried (11 -> 316, 20 -> 325), so the offset
// is name-length relative, not fixed. Ordinary characters keep 0; this build's
// odyssey value is 5.
func UserInfoBasic(actor uint16, name string, profession, growth, level, mode byte) ([]byte, error) {
	raw, e := characters.EncodeName(name)
	if e != nil {
		return nil, e
	}
	name = string(raw)
	if actor == 0 || actor == 65535 || len(name) < 1 || len(name) > 31 || level == 0 {
		return nil, fmt.Errorf("invalid actor information")
	}
	b := make([]byte, 442+len(name))
	b[0] = 0
	b[1] = 1
	binary.LittleEndian.PutUint16(b[169:], actor)
	binary.LittleEndian.PutUint32(b[171:], uint32(len(name)))
	copy(b[175:], name)
	off := 175 + len(name)
	b[off] = profession
	b[off+1] = growth
	b[off+2] = level
	// off+130 == 305+len(name), the odyssey selector of 145a94bd5.
	b[off+130] = mode
	b[241+len(name)] = 1
	b[272+len(name)] = 1
	b[286+len(name)] = 255
	return b, nil
}

// UserInfoBasic565 is the structural 56.5.15.0 NOTI2 mode0 actor_basic body.
// It is deliberately separate from the legacy UserInfoBasic above: downstream
// tools that still patch the old 55.9 offsets must not receive this envelope.
//
// Layout established statically in work/pvf-ref-re/newclient-entry-reverse:
//
//	@0 mode=0; @1 u16 actorCount=1; @3 serverID; @4 channelID;
//	@5 178-byte blob (ZERO PLACEHOLDER, semantic mapping not yet recovered);
//	@183 u16 actorID; @185..456 272 zero-path bytes.
//
// The outer NOTI2 handler consumes five bytes before calling this nested
// reader. Live Frida run7 counted the nested reader's actual reads: 69 calls
// totalling 452 bytes (178-byte blob, actorID, then 272 zero-path bytes).
// The earlier static 216-byte tail made the nested stream end at 396 bytes;
// the final read_bytes(124) ran 56 bytes past the frame and the client exited
// while still inside this handler. Total wire body is therefore 5+452=457.
//
// Live run12 showed actorID lookup returning null for a zero-filled profile:
// after the actorID the nested stream carries u32 name length + native GBK
// name bytes, followed by per-character appearance bytes. The first three are
// profession, growth and level. The remaining opaque blob stays zero-filled.
//
// The nested profile area carries generous zero padding during live read
// measurement; actorBasic565Len is trimmed to the measured size afterwards.
func UserInfoBasic565(actor uint16, name string, profession, growth, level byte) ([]byte, error) {
	if actor == 0 || actor == 65535 {
		return nil, fmt.Errorf("invalid actor basic identity")
	}
	raw, e := characters.EncodeName(name)
	if e != nil || level == 0 {
		return nil, fmt.Errorf("invalid actor basic profile")
	}
	b := make([]byte, 0, actorBasic565Len)
	b = append(b, 0) // @0 mode actor_basic
	b = binary.LittleEndian.AppendUint16(b, 1)
	b = append(b, 1, 10) // default namespace; WithActorChannel565 stamps the listener values
	b = append(b, make([]byte, 178)...)
	b = binary.LittleEndian.AppendUint16(b, actor)
	tail := make([]byte, actorBasic565ProbeTailLen)
	binary.LittleEndian.PutUint32(tail[0:], uint32(len(raw))) // nested @180
	copy(tail[4:], raw)
	off := 4 + len(raw)
	tail[off] = profession
	tail[off+1] = growth
	tail[off+2] = level
	b = append(b, tail...)
	if len(b) != actorBasic565Len {
		return nil, fmt.Errorf("actor_basic565 length=%d, want %d", len(b), actorBasic565Len)
	}
	return b, nil
}

// UserInfoAddition565 is the 56.5.15.0 NOTI2 mode1 actor_detail body.
// Live inspection of NOTI2_handler.c shows that mode1 uses the same compact
// outer form as mode0: u8 mode=1, u16 actorCount=1, u8 server, u8 channel;
// the nested reader then starts at wire offset 5 with a 252-byte blob followed
// by u16 actorID. The former "header to offset 17 / actorID at 269" static
// model was wrong, so the client skipped this frame entirely.
//
// Run17 measured the all-zero nested path at 73 calls / 431 bytes. Run18's
// return-address trace matched the nonzero layout to the captured v5 template:
// state[252], actorID u16, experience u64, combat length u32, combat bytes.
// Zero input made combat length zero and skipped all 87 combat bytes, leaving
// HP/MP/attack/defense/speed at zero in the client's character panel.
//
// State is the real captured V5 game.bootstrap.townStatsStateHex template.
// Combat is generated from this role's actual PVF attributes by PackedStats;
// its first 87 bytes match captured townCombatHex (legacy 91 adds 4 reserved
// zero bytes). The post-equipment tail carries the current two learned-skill
// pages for every profession; remaining trailing bytes stay diagnostic zero
// padding within the accepted 1024-byte nested envelope.
func UserInfoAddition565(actor uint16, attributes map[string]float32, trees ...[2][]Skill) ([]byte, error) {
	if actor == 0 || actor == 65535 {
		return nil, fmt.Errorf("invalid actor detail identity")
	}
	if len(trees) > 1 {
		return nil, fmt.Errorf("invalid actor detail565 skill argument count")
	}
	state, e := hex.DecodeString(townStatsState565Hex)
	if e != nil || len(state) != 252 {
		return nil, fmt.Errorf("invalid captured town stats state")
	}
	stats, e := PackedStats(attributes)
	if e != nil || len(stats) != 91 {
		return nil, fmt.Errorf("invalid packed town combat stats: %w", e)
	}
	var skillTrees [2][]Skill
	if len(trees) > 0 {
		skillTrees = trees[0]
	}
	tail, e := actorDetail565SkillTail(skillTrees)
	if e != nil {
		return nil, e
	}
	b := make([]byte, 0, actorDetail565Len)
	b = append(b, 1)                           // @0 mode=1
	b = binary.LittleEndian.AppendUint16(b, 1) // @1 actorCount
	b = append(b, 1, 10)                       // @3/@4 namespace; stamped at send time
	nested := make([]byte, actorDetail565ProbeNestedLen)
	copy(nested, state)                                // [0..251] captured status template
	binary.LittleEndian.PutUint16(nested[252:], actor) // @257/@258 on the wire
	binary.LittleEndian.PutUint32(nested[262:], 87)    // combat block length
	copy(nested[266:353], stats[:87])                  // real HP/MP/attack/defense/speed
	copy(nested[369:], tail)                           // skill page index + two learned-skill pages
	b = append(b, nested...)
	if len(b) != actorDetail565Len {
		return nil, fmt.Errorf("actor_detail565 length=%d, want %d", len(b), actorDetail565Len)
	}
	return b, nil
}

const townStatsState565Hex = "000001000000000000000000000000000000ff000000000000ffffffff00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"

const (
	actorBasic565ProbeTailLen    = 700
	actorBasic565Len             = 5 + 178 + 2 + actorBasic565ProbeTailLen
	actorDetail565ProbeNestedLen = 1024
	actorDetail565Len            = 5 + actorDetail565ProbeNestedLen
)

// PackedStats uses the scalar layout read by the current native actor's
// attribute decoder. Input numbers remain source values; x10 is wire scale.
func PackedStats(v map[string]float32) ([]byte, error) {
	var b []byte
	var err error
	num := func(key string, max float64) uint32 {
		n := math.Round(float64(v[key]) * 10)
		if math.IsNaN(n) || math.IsInf(n, 0) || n < 0 || n > max {
			err = fmt.Errorf("invalid attribute %s", key)
			return 0
		}
		return uint32(n)
	}
	u32 := func(v uint32) { b = binary.LittleEndian.AppendUint32(b, v) }
	u16 := func(v uint16) { b = binary.LittleEndian.AppendUint16(b, v) }
	if v["[hp max]"] <= 0 || v["[mp max]"] <= 0 {
		return nil, fmt.Errorf("source HP/MP missing")
	}
	u32(num("[hp max]", math.MaxUint32))
	u32(num("[mp max]", math.MaxUint32))
	for _, k := range []string{"[physical attack]", "[physical defense]", "[magical attack]", "[magical defense]"} {
		u16(uint16(num(k, 65535)))
	}
	for _, k := range []string{"[fire resistance]", "[water resistance]", "[dark resistance]", "[light resistance]"} {
		n := math.Round(float64(v[k]) * 10)
		if math.IsNaN(n) || math.IsInf(n, 0) || n < -32768 || n > 32767 {
			return nil, fmt.Errorf("invalid signed resistance %s", k)
		}
		u16(uint16(int16(n)))
	}
	b = append(b, make([]byte, 38)...)
	u32(num("[inventory limit]", math.MaxInt32))
	for _, k := range []string{"[hp regen speed]", "[mp regen speed]"} {
		u16(uint16(num(k, 32767)))
	}
	u32(num("[move speed]", math.MaxUint32))
	for _, k := range []string{"[attack speed]", "[cast speed]", "[hit recovery]", "[jump power]"} {
		u16(uint16(num(k, 32767)))
	}
	u32(num("[weight]", math.MaxInt32))
	b = append(b, 100)
	u32(0)
	return b, err
}

// WornAvatar 是 actor_detail 里那段"装备信息"中的**一件已穿时装**。
//
// Part 是**时装部位号**(客户端自己那张类型表的编号,见
// cmd/channelprobe/avatarPartIndex):帽子 0、头发 1、脸 2、上衣 3、下装 4、鞋 5、
// 胸 6、腰 7、皮肤 8、光环 9、武器 10、光环皮肤 11。它同时就是客户端在 CMD19 里
// 拖拽时装时用的**空间 3 格号**——2026-09-17 实测:上衣 412500081 → to_slot 3、
// 皮肤 412580072 → to_slot 8、武器装扮 412600242 → to_slot 10,正好各等于部位号。
type WornAvatar struct {
	Part     byte
	Template uint32
	// Instance retains the existing v98 projection into the u32 immediately
	// after the template. Its business meaning is not yet established by
	// the native reader. The previous claim that zero values made later
	// rows collide was disproved: v98 still lost rows with distinct values.
	Instance   uint32
	Durability uint16
}

// wornAvatarRowSize 是"装备信息"里**一件时装**的固定行宽。
//
// 形状来自本机客户端自己的读取器(静态 + 原生游标复验,2026-09-17):
//
//	0x145a91e4b call 0x1457153e0   ← actor_detail 处理器调用装备段读取器
//	0x145715495 call 0x147244140   → u8 条数
//	条数 > 0 时每件读:
//	  [0]    u8  部位号            (0x14571550a)
//	  [1:5]  u32 物品模板          (0x145715514)
//	  [5:9]  u32                   (0x14571551d)
//	  [9]    u8                    (0x14571552c)
//	  [10:12] u16 耐久             (0x145715536)
//	  [12]   u8 / [13] u8          (0x1457155be / 0x1457155cd)
//	  [14:24] 10 × u8              (0x145715608,循环 10 次)
//	  [24:28] u32                  (0x14571561b)
//	  [28:32] u32                  (0x145715629)
//	  [32:36] u32                  (0x145715651)
//	  [36]   u8 / [37] u8 / [38:40] u16  (0x145715660 / 0x14571566f / 0x145715679)
//	  → 固定 40 字节,与参考实现记的"行 40 字节、第 0 字节部位、+1 模板、+10 耐久"同一件事
//	  两段长度前缀块(仅物品表类型 ≤ 11 读,空 = 各 4 字节 0)
//	   0x14571568f call 0x145e50b70(容器, 模板, 3) → 145f17180(模板) 为真才读
//	   0x1457156ab call 0x145e50bb0(容器, 模板, 3) → 同上
//	  尾部 94 字节(0x1457158f7…0x145715d1f):辅助对表 + period + 一个 u32 列表
//	   + 两个嵌套管理器字段 + 长度前缀块 + 若干标量,全 0 时正好 94 字节
//	   0x145715a49 call 0x145842d20 → 0x145842d35 读 u16 (行内 +54)
//	   0x145715a93 call 0x1455f41c0 → 0x1455f4205 读 u8 count (行内 +56)
//
// 40 + 8 + 94 = 142。2026-09-17 订正:旧 oracle 把上述两个管理器当作不读包的
// 调用桩,遗漏每行 3 字节,因此错误地接受 139。把真实函数加入后,旧 v98 的 1028
// 字节三件包在第二行把下一件头读成块长度 2970222592;补齐后 1037 字节完整消费,
// 三行原生起点是 364/506/648,不会再从后一行偏移 3 字节处读模板。
// WornAvatarRowSize 是对外的同一个常数(入口拼包时要按它算容量)。
const WornAvatarRowSize = 40 + 8 + 94

// AvatarEquipmentSection 组装 actor_detail 里那一段"装备信息":
// `u8 条数 + 条数 × 142 字节 + 14 字节尾部`。
//
// 尾部(空 = 14 字节)是读取器在处理完所有行之后**无条件**读的那截:
//
//	0x145716ba9 u32 / 0x145716bda u8 条数(+ 每条 u32) / 0x145716c43 8 字节
//	/ 0x145716f64 u8
//
// 没有条数时这一段就是原来那 15 字节里的后 14 字节,形状不变。
func AvatarEquipmentSection(rows []WornAvatar) []byte {
	b := []byte{byte(len(rows))}
	for _, row := range rows {
		record := make([]byte, WornAvatarRowSize)
		record[0] = row.Part
		binary.LittleEndian.PutUint32(record[1:], row.Template)
		binary.LittleEndian.PutUint32(record[5:], row.Instance)
		binary.LittleEndian.PutUint16(record[10:], row.Durability)
		b = append(b, record...)
	}
	return append(b, make([]byte, 14)...)
}

// UserInfoAddition follows current CN 145a91b80. Own-character learned
// skills also require NOTI19; arrays here do not replace that notification.
func UserInfoAddition(actor uint16, stats []byte, trees [2][]Skill) ([]byte, error) {
	return UserInfoAdditionWithWorn(actor, stats, trees, nil)
}

// UserInfoAdditionWithWorn 是带上"已穿时装"的同一份 actor_detail 正文。
//
// 为什么要带:这一段的条数曾经恒为 0,于是客户端进游戏时认为**身上一件装备都没有**——
// 2026-09-17 实测三个后果:
//
//	装扮栏 11 个身位格全空(左边人物模型却因为 NOTI14 空间 3 那包正常显示外观);
//	从装扮栏往身位格拖时客户端报 `to_id=0`(它以为那格是空的),被服务端以
//	`stale destination equipment` 拒掉 → "装备过的时装栏不显示 / 又不能装备了";
//	角色选择页不显示这套时装(那条走的是名单包,见 docs/BUG清单.md 的开放项)。
//
// 只初始化时装部位(参考实现同一取舍):普通装备的部位号是另一张表,拿错号会让
// 客户端按错误槽位建物品对象,这一轮不猜。
func UserInfoAdditionWithWorn(actor uint16, stats []byte, trees [2][]Skill, worn []WornAvatar) ([]byte, error) {
	if actor == 0 || actor == 65535 || len(stats) != 91 {
		return nil, fmt.Errorf("invalid detailed actor state")
	}
	if len(worn) > 255 {
		return nil, fmt.Errorf("too many worn avatars")
	}
	b := make([]byte, 257)
	b[0] = 1
	b[1] = 1
	b = binary.LittleEndian.AppendUint16(b, actor)
	b = append(b, make([]byte, 8)...)
	b = binary.LittleEndian.AppendUint32(b, uint32(len(stats)))
	b = append(b, stats...)
	b = append(b, 0)
	b = append(b, AvatarEquipmentSection(worn)...) // 装备信息: u8 条数 + 每件 142 + 14 字节尾部
	b = append(b, make([]byte, 3+8+8)...)          // switching inventory, auxiliary, two fields
	b = append(b, 255)
	for _, skills := range trees {
		if len(skills) > 255 {
			return nil, fmt.Errorf("too many initial skills")
		}
		b = append(b, byte(len(skills)))
		for _, s := range skills {
			b = binary.LittleEndian.AppendUint16(b, s.ID)
			b = append(b, s.Level)
		}
		b = append(b, make([]byte, 53)...)
	}
	b = append(b, make([]byte, 6+12+2)...)
	// CN 145a92556 calls 145a8d750 after the former cursor boundary.
	// Its reader 145a8d822 always consumes a u8 collection count. This is
	// part of the payload even when encryption supplies no trailing padding.
	b = append(b, 0)
	return b, nil
}
