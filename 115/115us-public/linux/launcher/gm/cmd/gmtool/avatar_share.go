package main

// avatar_share.go —— 时装搭配的**分享码**：把当前这一套时装的模板 ID 压成一个短字符串，
// 玩家之间互相抄一串码就能还原出整套搭配（界面上的「生成 / 复制 / 载入搭配」）。
//
// # 格式（AV1）
//
//	AV1-<base64url 无填充(payload)>
//	payload = varint(件数) + 逐件 varint(差分) + crc32低16位(2 字节，大端)
//
// 三个决定与理由：
//
//  1. **只装 ID，不装部位/名字**：部位由本机时装目录（avatar.appearance.json）按 ID 反查，
//     名字同理。把名字编进码里会让码又长又脆（改名/换汉化就对不上），而 ID 是稳定的。
//  2. **差分 + varint**：同一套时装多半同族（模板号相邻），差分后每件常常只占 1~2 字节；
//     一套 8 件的搭配实测落在 20~30 个字符（见 avatar_share_test.go 的长度断言）。
//  3. **带 16 位校验**：抄错/漏抄一个字符时给出"码不完整或抄错了"，而不是静默还原成
//     另一套完全不同的时装 —— 后者玩家根本不知道自己错了。
//
// 解出来的 ID 只是**候选**：本机目录里没有的那些交回界面点名（skipped），不改动用户当前搭配。

import (
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"hash/crc32"
	"sort"
	"strings"
)

const (
	// avatarSharePrefix 是码的版本前缀。将来格式变了就换它，老码给"这是旧版分享码"的明确报错。
	avatarSharePrefix = "AV1"
	// avatarShareMaxPieces 是一套搭配的件数上限（时装部位一共 11 个：见 avatarParts）。
	avatarShareMaxPieces = 11
)

// encodeAvatarShare 把一组时装模板 ID 编成分享码。
//
// 输入要求（都在这里判，不指望调用方）：
//   - 1 ~ 11 件（0 件没什么可分享的，超过部位的件数一定是调用方搞错了）；
//   - 每件 ID > 0，且不重复。
//
// 输出对同一组 ID 是**稳定**的：内部先升序排序，所以"选择顺序不同"不影响码。
func encodeAvatarShare(ids []uint32) (string, error) {
	if len(ids) == 0 {
		return "", fmt.Errorf("还没有搭配任何时装，没有可分享的内容")
	}
	if len(ids) > avatarShareMaxPieces {
		return "", fmt.Errorf("一套搭配最多 %d 件（收到 %d 件）", avatarShareMaxPieces, len(ids))
	}
	sorted := make([]uint32, 0, len(ids))
	seen := make(map[uint32]bool, len(ids))
	for _, id := range ids {
		if id == 0 {
			return "", fmt.Errorf("时装编号不能为 0")
		}
		if seen[id] {
			return "", fmt.Errorf("同一件时装出现了两次：#%d", id)
		}
		seen[id] = true
		sorted = append(sorted, id)
	}
	sort.Slice(sorted, func(i, j int) bool { return sorted[i] < sorted[j] })

	payload := make([]byte, 0, 4*len(sorted)+4)
	payload = appendUvarint(payload, uint64(len(sorted)))
	prev := uint64(0)
	for i, id := range sorted {
		value := uint64(id)
		delta := value
		if i > 0 {
			delta = value - prev
		}
		payload = appendUvarint(payload, delta)
		prev = value
	}
	sum := crc32.ChecksumIEEE(payload) & 0xFFFF
	payload = binary.BigEndian.AppendUint16(payload, uint16(sum))
	return avatarSharePrefix + "-" + base64.RawURLEncoding.EncodeToString(payload), nil
}

// decodeAvatarShare 把分享码还原成升序的时装模板 ID 列表。
//
// 报错都写成"人能照着做"的话：缺前缀、字符非法、长度不对、校验不过、件数超限 ——
// 每一种都可能是玩家抄错，含糊的报错会让他反复重试同一串坏码。
func decodeAvatarShare(code string) ([]uint32, error) {
	raw := strings.TrimSpace(code)
	if raw == "" {
		return nil, fmt.Errorf("请先粘贴分享码")
	}
	// 前缀按大小写不敏感比（人念/人抄容易变大小写），内容**必须**原样 ——
	// base64url 区分大小写，把整串统一大小写会把码改坏。
	body := raw
	if len(body) >= len(avatarSharePrefix) && strings.EqualFold(body[:len(avatarSharePrefix)], avatarSharePrefix) {
		body = body[len(avatarSharePrefix):]
		body = strings.TrimPrefix(body, "-")
	} else {
		return nil, fmt.Errorf("分享码应以 %s- 开头（这串看起来不是时装搭配的分享码）", avatarSharePrefix)
	}
	body = strings.TrimRight(strings.TrimSpace(body), "=")
	if body == "" {
		return nil, fmt.Errorf("分享码只有前缀，内容被截断了")
	}
	payload, err := base64.RawURLEncoding.DecodeString(body)
	if err != nil {
		return nil, fmt.Errorf("分享码里有不能识别的字符（可能抄漏或抄错了）：%w", err)
	}
	if len(payload) < 2 {
		return nil, fmt.Errorf("分享码太短，内容不完整")
	}
	content, want := payload[:len(payload)-2], binary.BigEndian.Uint16(payload[len(payload)-2:])
	if got := uint16(crc32.ChecksumIEEE(content) & 0xFFFF); got != want {
		return nil, fmt.Errorf("分享码校验不过（可能少抄或多抄了字符）：请让对方重新复制一次")
	}
	count, read := binary.Uvarint(content)
	if read <= 0 {
		return nil, fmt.Errorf("分享码内容不完整")
	}
	if count == 0 {
		return nil, fmt.Errorf("这串分享码里没有任何时装")
	}
	if count > avatarShareMaxPieces {
		return nil, fmt.Errorf("分享码里的件数（%d）超过一套搭配的上限（%d 件）", count, avatarShareMaxPieces)
	}
	ids := make([]uint32, 0, count)
	offset := read
	prev := uint64(0)
	for i := uint64(0); i < count; i++ {
		delta, n := binary.Uvarint(content[offset:])
		if n <= 0 {
			return nil, fmt.Errorf("分享码内容不完整（第 %d 件读不出来）", i+1)
		}
		offset += n
		value := delta
		if i > 0 {
			value = prev + delta
		}
		if value == 0 || value > 0xFFFFFFFF {
			return nil, fmt.Errorf("分享码里的时装编号越界（第 %d 件）", i+1)
		}
		ids = append(ids, uint32(value))
		prev = value
	}
	if offset != len(content) {
		return nil, fmt.Errorf("分享码后面还有多余内容（可能把两串码粘在一起了）")
	}
	return ids, nil
}

// appendUvarint 追加一个 LEB128 无符号整数（与 binary.Uvarint 对称）。
//
// 不用 binary.PutUvarint 是因为它要求调用方自己管理切片长度；这里的 payload 只有几十字节，
// 直接 append 更好读。
func appendUvarint(dst []byte, value uint64) []byte {
	for value >= 0x80 {
		dst = append(dst, byte(value)|0x80)
		value >>= 7
	}
	return append(dst, byte(value))
}

// avatarShareRequest 是 generate 的入参：界面把当前搭配的模板 ID 原样传进来。
type avatarShareRequest struct {
	IDs []uint32 `json:"ids"`
	// Items 是兼容形态（界面也可以直接把试穿列表 {id,name,part} 递进来），只取其中的 id。
	Items []struct {
		ID uint32 `json:"id"`
	} `json:"items"`
}

// ids 返回请求里声明的全部模板 ID（两种入参形态都收）。
func (r avatarShareRequest) ids() []uint32 {
	out := append([]uint32(nil), r.IDs...)
	for _, item := range r.Items {
		out = append(out, item.ID)
	}
	return out
}

// bridgeAvatarShare 生成分享码（bridge 方法 appearance.share）。
//
// 纯计算：不读存档、不改现场、不依赖时装目录 —— 编出来的码与"本机有没有这件时装"无关，
// 解码方按自己的目录去认（认不出的逐件点名，见 bridgeAvatarShareApply）。
func (s *server) bridgeAvatarShare(body json.RawMessage) (any, error) {
	var req avatarShareRequest
	if len(body) > 0 {
		if err := json.Unmarshal(body, &req); err != nil {
			return nil, fmt.Errorf("分享码生成参数错误")
		}
	}
	ids := req.ids()
	code, err := encodeAvatarShare(ids)
	if err != nil {
		return nil, err
	}
	return map[string]any{"code": code, "count": len(ids), "ids": ids}, nil
}

// avatarShareApplyResult 是载入分享码的结果：能认出来的件 + 认不出来的件（逐件点名）。
type avatarShareApplyResult struct {
	Items []map[string]any `json:"items"`
	IDs   []uint32         `json:"ids"`
	// Skipped 是本机时装目录里没有（或查不出部位）的那些编号 —— 界面据此如实告诉玩家
	// "有几件没载入"，而不是悄悄少穿一件。
	Skipped []map[string]any `json:"skipped"`
}

// bridgeAvatarShareApply 载入分享码（bridge 方法 appearance.share.apply）。
//
// 只解析、不改任何存档：返回的 items 交给界面放进试穿列表（与单件试穿同一条路径），
// 是否邮件发送仍由玩家自己点。
func (s *server) bridgeAvatarShareApply(body json.RawMessage) (any, error) {
	var req struct {
		Code string `json:"code"`
	}
	if len(body) > 0 {
		if err := json.Unmarshal(body, &req); err != nil {
			return nil, fmt.Errorf("分享码参数错误")
		}
	}
	ids, err := decodeAvatarShare(req.Code)
	if err != nil {
		return nil, err
	}
	if s.index == nil || s.avatarMap == nil {
		return nil, fmt.Errorf("时装目录还没载入：请先在「时装」页签里选一次角色，再载入分享码")
	}
	out := avatarShareApplyResult{Items: []map[string]any{}, IDs: ids, Skipped: []map[string]any{}}
	for _, id := range ids {
		item, ok := s.index.Get(id)
		entry, mapped := s.avatarMap.lookup(id)
		if !ok || !mapped {
			reason := "本机时装目录里没有这件"
			out.Skipped = append(out.Skipped, map[string]any{"id": id, "reason": reason})
			continue
		}
		out.Items = append(out.Items, map[string]any{
			"id":   id,
			"name": item.Name,
			"part": entry.Part,
			// 与单件试穿的 type 同源（列表里名字缺失时用它拼「上衣 #123」这种标签）。
			"type": avatarPartLabels["["+entry.Part+" avatar]"],
		})
	}
	return out, nil
}
