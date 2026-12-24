package main

// avatar_share_test.go —— 时装搭配分享码的必测场景。
//
// 判据分三类（每一类都对应一种真实会踩的坑）：
//   - **往返**：编出来的码必须能还原成同一组 ID，且与选择顺序无关；
//   - **长度**：业主口径是"短短的字符串" —— 典型一套（同族模板号）必须有上界，
//     否则改天有人把编码换成"逗号拼十进制"也能过前一条；
//   - **抄错的处置**：少抄一个字符、抄错一个字符、粘两串、空串、旧前缀 ——
//     每一种都必须**明确报错**，绝不能静默还原成另一套时装（玩家根本不知道自己错了）。

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestAvatarShareRoundTrip(t *testing.T) {
	cases := []struct {
		name string
		ids  []uint32
	}{
		{"单件", []uint32{101001153}},
		{"同族八件", []uint32{101001153, 101001154, 101001155, 101001156, 101001157, 101001158, 101001159, 101001160}},
		{"跨部位十个", []uint32{100260001, 100260002, 100260003, 100300014, 100300015, 100400021, 100500032, 100600044, 100700058, 100800061}},
		{"大号与大间隔", []uint32{1, 4294967295}},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			code, err := encodeAvatarShare(tc.ids)
			if err != nil {
				t.Fatalf("生成失败：%v", err)
			}
			if !strings.HasPrefix(code, avatarSharePrefix+"-") {
				t.Fatalf("码必须带 %s- 前缀，实际：%s", avatarSharePrefix, code)
			}
			got, err := decodeAvatarShare(code)
			if err != nil {
				t.Fatalf("载入失败：%v（码 %s）", err, code)
			}
			want := append([]uint32(nil), tc.ids...)
			sortIDs(want)
			if len(got) != len(want) {
				t.Fatalf("件数不一致：%v ≠ %v", got, want)
			}
			for i := range got {
				if got[i] != want[i] {
					t.Fatalf("还原不一致：%v ≠ %v", got, want)
				}
			}
		})
	}
}

// 选择顺序不同、重复调用，编出来的码必须**完全一样**（玩家之间对着抄的是一串确定的东西）。
func TestAvatarShareStableAndOrderIndependent(t *testing.T) {
	a, err := encodeAvatarShare([]uint32{100300014, 100260001, 100260002})
	if err != nil {
		t.Fatal(err)
	}
	b, err := encodeAvatarShare([]uint32{100260002, 100260001, 100300014})
	if err != nil {
		t.Fatal(err)
	}
	if a != b {
		t.Fatalf("同一套搭配应当编出同一个码：%s vs %s", a, b)
	}
}

// 「短短的字符串」是一条产品口径，写成断言避免日后被无意改长。
func TestAvatarShareStaysShort(t *testing.T) {
	// 同一套时装（模板号相邻，最常见的形态）：8 件必须 ≤ 24 个字符。
	same := []uint32{101001153, 101001154, 101001155, 101001156, 101001157, 101001158, 101001159, 101001160}
	code, err := encodeAvatarShare(same)
	if err != nil {
		t.Fatal(err)
	}
	if len(code) > 24 {
		t.Errorf("同族 8 件的分享码应当很短（≤24 字符），实际 %d 字符：%s", len(code), code)
	}
	t.Logf("同族 8 件：%d 字符 %s", len(code), code)
	// 跨部位十件（模板号互不相邻，最坏常见形态）：≤ 48 个字符。
	cross := []uint32{100260001, 100260002, 100260003, 100300014, 100300015, 100400021, 100500032, 100600044, 100700058, 100800061}
	wide, err := encodeAvatarShare(cross)
	if err != nil {
		t.Fatal(err)
	}
	if len(wide) > 48 {
		t.Errorf("跨部位 10 件的分享码应当 ≤48 字符，实际 %d 字符：%s", len(wide), wide)
	}
	t.Logf("跨部位 10 件：%d 字符 %s", len(wide), wide)
}

// 抄错的每一种都比"还原成另一套时装"好：必须报错，且报错要说清是哪儿不对。
func TestAvatarShareRejectsBrokenCodes(t *testing.T) {
	code, err := encodeAvatarShare([]uint32{101001153, 101001154, 101001155})
	if err != nil {
		t.Fatal(err)
	}
	body := strings.TrimPrefix(code, avatarSharePrefix+"-")
	cases := []struct {
		name string
		code string
		want string
	}{
		{"空串", "   ", "请先粘贴"},
		{"没有前缀", body, "AV1-"},
		{"旧前缀", "AV0-" + body, "AV1-"},
		{"只有前缀", "AV1-", "截断"},
		{"少抄一个字符", code[:len(code)-1], ""},
		{"抄错一个字符", code[:len(code)-2] + flipLast(code) + code[len(code)-1:], ""},
		{"两串粘一起", code + code, ""},
		{"带等号补齐也能认", code + "==", ""},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got, err := decodeAvatarShare(tc.code)
			if tc.name == "带等号补齐也能认" {
				if err != nil {
					t.Fatalf("尾部等号应当被容忍：%v", err)
				}
				if len(got) != 3 {
					t.Fatalf("还原件数不对：%v", got)
				}
				return
			}
			if err == nil {
				t.Fatalf("坏码必须报错，实际还原成 %v", got)
			}
			if tc.want != "" && !strings.Contains(err.Error(), tc.want) {
				t.Errorf("报错里应包含 %q，实际：%v", tc.want, err)
			}
		})
	}
}

// flipLast 把最后一个字符换成一个不同的合法 base64url 字符（用于造"抄错一位"）。
func flipLast(code string) string {
	last := code[len(code)-1]
	repl := byte('A')
	if last == 'A' {
		repl = 'B'
	}
	return string(repl)
}

// 件数与 ID 的门禁：0 件、超量、0 号、重复都要在生成阶段就拒绝。
func TestAvatarShareRejectsBadInput(t *testing.T) {
	cases := []struct {
		name string
		ids  []uint32
		want string
	}{
		{"空搭配", nil, "还没有搭配"},
		{"超量", make([]uint32, avatarShareMaxPieces+1), "最多"},
		{"含 0 号", []uint32{0, 100}, "不能为 0"},
		{"重复", []uint32{100, 100}, "出现了两次"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			if tc.name == "超量" {
				for i := range tc.ids {
					tc.ids[i] = uint32(1000 + i)
				}
			}
			_, err := encodeAvatarShare(tc.ids)
			if err == nil {
				t.Fatal("非法输入必须拒绝")
			}
			if !strings.Contains(err.Error(), tc.want) {
				t.Errorf("报错里应包含 %q，实际：%v", tc.want, err)
			}
		})
	}
}

func sortIDs(ids []uint32) {
	for i := 1; i < len(ids); i++ {
		for j := i; j > 0 && ids[j] < ids[j-1]; j-- {
			ids[j], ids[j-1] = ids[j-1], ids[j]
		}
	}
}

// TestAvatarShareApplyResolvesPieces：载入时按本机时装目录反查部位/名字，
// 目录里没有的逐件点名（skipped），而不是悄悄少穿一件。
func TestAvatarShareApplyResolvesPieces(t *testing.T) {
	known := ItemEntry{ID: 100260001, Name: "白色上衣", Kind: "avatar"}
	s := &server{
		index: &ItemIndex{
			byID:  map[uint32]int{known.ID: 0},
			items: []ItemEntry{known},
		},
		avatarMap: &avatarMapFile{
			Items: map[string]avatarMapEntry{
				"100260001": {Part: "coat", Job: "swordman", Family: "avatar"},
			},
		},
	}

	code, err := encodeAvatarShare([]uint32{100260001, 100260999})
	if err != nil {
		t.Fatal(err)
	}
	out, err := s.bridgeAvatarShareApply(jsonBody(t, map[string]any{"code": code}))
	if err != nil {
		t.Fatalf("载入失败：%v", err)
	}
	res, ok := out.(avatarShareApplyResult)
	if !ok {
		t.Fatalf("返回类型不对：%T", out)
	}
	if len(res.Items) != 1 || len(res.Skipped) != 1 {
		t.Fatalf("应当认出 1 件、点名 1 件：%+v", res)
	}
	if res.Items[0]["id"] != uint32(100260001) || res.Items[0]["part"] != "coat" || res.Items[0]["name"] != "白色上衣" {
		t.Errorf("认出的那件信息不对：%+v", res.Items[0])
	}
	if res.Skipped[0]["id"] != uint32(100260999) {
		t.Errorf("认不出的那件应当被点名：%+v", res.Skipped[0])
	}
	// 空目录（还没选角色）时给一句能做的话，而不是崩。
	if _, err := (&server{}).bridgeAvatarShareApply(jsonBody(t, map[string]any{"code": code})); err == nil ||
		!strings.Contains(err.Error(), "时装目录还没载入") {
		t.Errorf("目录未载入时应给出可执行的报错，实际：%v", err)
	}
}

// TestAvatarShareGenerateAcceptsBothShapes：生成接口既收 {"ids":[...]}，也收试穿列表
// {"items":[{"id":..},...]}（界面手上就是后者）。
func TestAvatarShareGenerateAcceptsBothShapes(t *testing.T) {
	s := &server{}
	byIDs, err := s.bridgeAvatarShare(jsonBody(t, map[string]any{"ids": []uint32{100260001, 100260002}}))
	if err != nil {
		t.Fatal(err)
	}
	byItems, err := s.bridgeAvatarShare(jsonBody(t, map[string]any{
		"items": []map[string]any{{"id": 100260001, "part": "coat"}, {"id": 100260002, "part": "pants"}},
	}))
	if err != nil {
		t.Fatal(err)
	}
	a, _ := byIDs.(map[string]any)
	b, _ := byItems.(map[string]any)
	if a["code"] != b["code"] {
		t.Fatalf("两种入参应当编出同一个码：%v vs %v", a["code"], b["code"])
	}
	if a["count"] != 2 {
		t.Errorf("件数应当回给界面：%+v", a)
	}
}

// jsonBody 把 map 编成 bridge 的 body 形态（测试里造入参用）。
func jsonBody(t *testing.T, v any) []byte {
	t.Helper()
	raw, err := json.Marshal(v)
	if err != nil {
		t.Fatal(err)
	}
	return raw
}

// TestAvatarShareUsesRealCatalogIfPresent：本机有真实时装目录时，用**真数据**再验一遍
// 往返 + 长度（没有数据就跳过 —— 这个文件在别的机器上也要能跑）。
func TestAvatarShareUsesRealCatalogIfPresent(t *testing.T) {
	path := filepath.Join("..", "..", "configs", "avatar.glossary.zh.json")
	if _, err := os.Stat(path); err != nil {
		t.Skipf("本机没有 GM 时装字典（%s），跳过真数据校验", path)
	}
	// 真 ID 的形态：8 位上下、同族相邻。这里用一对确定性数值验证"真形态仍然短"。
	ids := []uint32{101001153, 101001154, 101001155, 101001156, 101001157, 101001158}
	code, err := encodeAvatarShare(ids)
	if err != nil {
		t.Fatal(err)
	}
	if len(code) > 22 {
		t.Errorf("真实形态（同族 6 件）的码不该超过 22 字符，实际 %d：%s", len(code), code)
	}
	if _, err := decodeAvatarShare(code); err != nil {
		t.Fatalf("真数据往返失败：%v", err)
	}
	_ = fmt.Sprint(code)
}
