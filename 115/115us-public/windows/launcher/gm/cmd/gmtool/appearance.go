// 本文件把"一件时装"变成"该画哪张图、哪一帧、画在哪个坐标"。
//
// 实测链路（全部有实证，见 docs 与 -npk-probe/-npk-search 的核对记录）：
//
//	物品 .equ
//	  [animation job] `[swordman]`        ← 这一段属于哪个职业
//	  [variation]     204 3               ← 贴图编号（组号 + 变体序号）
//	  [layer variation] 2000 `hair_a`     ← 层 z 序 + 层名（决定用哪个 .ani 目录）
//	        ↓
//	.ani（equipment/character/<职业>/[at_]avatar/<部位>/<层名>/stay.ani）
//	  [IMAGE PATH] `Character/Swordman/Equipment/Avatar/hair/sm_hair%02d%02da.img`
//	  [FRAME000] [IMAGE EX] 0 90  [IMAGE POS] -248 -379  [DELAY] 120
//	        ↓
//	把 variation 的两个数套进模板 → sm_hair20403a.img → 从 NPK 解出第 90 帧 → 画在 (-248,-379)
package main

import (
	"bytes"
	"context"
	"dfolauncher/gm/internal/npkicon"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"image"
	"image/color"
	"image/draw"
	"image/png"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
)

// equLayer 是物品定义里的一条 [layer variation]。
type equLayer struct {
	Z      int
	Layer  string
	Effect string
}

// equInfo 是物品定义里与外观有关的部分。
type equInfo struct {
	AnimationPath string
	Part          string // 部位，取自 [equipment type] 的 [hair avatar] → hair
	Job           string // 命中的 [animation job]
	A, B          int    // [variation] 的两个数
	Layers        []equLayer
	Expanded      []equExpansion
	HiddenParts   []string
	HiddenLayers  []int
	Transparent   bool
	NoAppearance  bool
	AuraEffects   []auraEffect
	AuraPositions []auraPosition
	EffectSet     int
	Motions       []auraMotion
}

type auraEffect struct {
	Front int
	Path  string
}

type auraPosition struct {
	Layer int
	Job   string
	X, Y  int
}

type auraSet struct {
	Kind    int
	X, Y    int
	Effects []auraEffect
}

type auraMotion struct {
	Job      string
	GrowType int
	Action   string
	Path     string
}

func appearanceFields(text string) map[string]string {
	fields := map[string]string{}
	section := ""
	for _, raw := range strings.Split(text, "\n") {
		line := strings.TrimSpace(raw)
		if strings.HasPrefix(line, "[") && strings.HasSuffix(line, "]") {
			section = line
			continue
		}
		if section != "" {
			fields[section] += line + " "
		}
	}
	return fields
}

func (c *animCache) loadAuraSet(source string, index int) (auraSet, error) {
	if set, ok := c.auraSets[index]; ok {
		return set, nil
	}
	a, err := openGMArchive(source)
	if err != nil {
		return auraSet{}, err
	}
	table, err := a.ReadText("etc/equipmenteffectset.etc")
	if err != nil {
		return auraSet{}, err
	}
	partPath := ""
	for _, block := range strings.Split(table, "[effect equipment part set]")[1:] {
		values := strings.Split(block, "`")
		if n := intsIn(values[0]); len(n) > 0 && n[0] == index && len(values) > 1 {
			partPath = "equipment/" + strings.TrimPrefix(values[1], "equipment/")
			break
		}
	}
	if partPath == "" {
		return auraSet{}, fmt.Errorf("特效组 %d 没有部件定义", index)
	}
	part, err := a.ReadText(partPath)
	if err != nil {
		return auraSet{}, err
	}
	partFields := appearanceFields(part)
	ids := intsIn(partFields["[additional effect index]"])
	if len(ids) != 1 {
		return auraSet{}, fmt.Errorf("特效组 %d 的附加特效定义无效", index)
	}
	table, err = a.ReadText("etc/additionaleffectlist.etc")
	if err != nil {
		return auraSet{}, err
	}
	for _, block := range strings.Split(table, "[effect]")[1:] {
		fields := appearanceFields(block)
		n := intsIn(fields["[index]"])
		if len(n) == 0 || n[0] != ids[0] {
			continue
		}
		set := auraSet{}
		if n = intsIn(fields["[type]"]); len(n) > 0 {
			set.Kind = n[0]
		}
		if n = intsIn(fields["[fix position x]"]); len(n) > 0 {
			set.X = n[0]
		}
		if n = intsIn(fields["[fix position y]"]); len(n) > 0 {
			set.Y = n[0]
		}
		values := strings.Split(fields["[animation]"], "`")
		for i := 1; i+1 < len(values); i += 2 {
			if values[i] == "" {
				continue
			}
			set.Effects = append(set.Effects, auraEffect{Path: values[i]})
		}
		if len(set.Effects) == 0 {
			return set, fmt.Errorf("附加特效 %d 没有动画", ids[0])
		}
		if c.auraSets == nil {
			c.auraSets = map[int]auraSet{}
		}
		c.auraSets[index] = set
		return set, nil
	}
	return auraSet{}, fmt.Errorf("找不到附加特效 %d", ids[0])
}

// 扩展动画有独立编号和资源目录，不得覆盖本体的 variation。
type equExpansion struct {
	Path     string
	Type     string
	A, B     int
	Layers   []equLayer
	GrowType int
}

// parseEquType 从 “ `[hair avatar]` 0 “ 这样的行里取部位名。
//
// 只能取反引号里的内容：用 strings.Trim(line, "`[] ") 会把尾部的 "0" 留下来
// （Trim 按字符集裁剪，遇到 0 就停），得到 "hair avatar]` 0" 这种脏值。
func parseEquType(line string) string {
	t := line
	if i := strings.Index(line, "`"); i >= 0 {
		if j := strings.Index(line[i+1:], "`"); j >= 0 {
			t = line[i+1 : i+1+j]
		}
	}
	t = strings.Trim(t, "[] ")
	return strings.TrimSpace(strings.TrimSuffix(t, " avatar"))
}

// normalizeJob 归一化职业 key。
//
// at_avatar 的 [animation job] 写作 `[at fighter]`，目录仍为 fighter。
// 此处仅归一化目录名；运行时另用 Family 保留两套职业资源的区别。
func normalizeJob(s string) string {
	s = strings.ToLower(strings.TrimSpace(strings.Trim(s, "`[] ")))
	s = strings.TrimSpace(strings.TrimPrefix(s, "at "))
	switch s {
	case "demonic lancer":
		return "demoniclancer"
	case "gun blader":
		return "gunblader"
	}
	return s
}

// parseEquAppearance 解析物品定义，取指定职业那一段的外观信息。
//
// .equ 里会按职业重复若干段（先 [animation job]，再它的 [variation]/[layer variation]），
// 所以要按 job 选段，不能把不同职业的层混在一起。
func parseEquAppearance(text, job string, itemID uint32) (equInfo, error) {
	want := normalizeJob(job)
	info := equInfo{}
	var curJob string
	var layers []equLayer
	var a, b int
	var layerZ int
	var layerName string
	matched := false
	growType := 0
	var expanded *equExpansion
	flush := func() {
		if curJob != "" && normalizeJob(curJob) == want {
			info.Job = want
			info.A, info.B = a, b
			info.Layers = append(info.Layers, layers...)
			matched = true
		}
		layers = nil
	}
	section := ""
	for _, raw := range strings.Split(text, "\n") {
		line := strings.TrimSpace(strings.TrimRight(raw, "\r"))
		if line == "" {
			continue
		}
		if strings.HasPrefix(line, "[") && strings.HasSuffix(line, "]") {
			if line == "[expand ani]" {
				expanded = &equExpansion{GrowType: growType}
				section = ""
				continue
			}
			if line == "[/expand ani]" {
				if expanded != nil && (curJob == "" || normalizeJob(curJob) == want) {
					info.Expanded = append(info.Expanded, *expanded)
				}
				expanded = nil
				section = ""
				continue
			}
			switch {
			case line == "[animation job]":
				// 新的一段开始：先把上一段收掉
				flush()
				section = line
			case line == "[variation]":
				section = line
			case line == "[layer variation]":
				section = line
			case line == "[equipment type]":
				section = line
			case line == "[expand path]", line == "[ani equiped type]", line == "[item category]", line == "[hide equipment]", line == "[hide layer]", line == "[aurora graphic effects]", line == "[aura pos datas]", line == "[effect part set index]", line == "[animation growtype]", line == "[aurora virtual motion]":
				section = line
			default:
				section = ""
			}
			continue
		}
		switch section {
		case "[animation job]":
			curJob = strings.Trim(strings.TrimSpace(line), "`[]")
			a, b = 0, 0
			growType = 0
		case "[animation growtype]":
			if n := intsIn(line); len(n) > 0 {
				growType = n[0]
			}
		case "[aurora graphic effects]":
			values := strings.Split(line, "`")
			for i := 1; i < len(values); i += 2 {
				n := intsIn(values[i-1])
				if len(n) > 0 && values[i] != "" {
					info.AuraEffects = append(info.AuraEffects, auraEffect{Front: n[len(n)-1], Path: values[i]})
				}
			}
		case "[aura pos datas]":
			values := strings.Split(line, "`")
			for i := 1; i+1 < len(values); i += 2 {
				before, after := intsIn(values[i-1]), intsIn(values[i+1])
				if len(before) > 0 && len(after) >= 2 {
					info.AuraPositions = append(info.AuraPositions, auraPosition{Layer: before[len(before)-1], Job: strings.Trim(values[i], "[] "), X: after[0], Y: after[1]})
				}
			}
		case "[aurora virtual motion]":
			values := strings.Split(line, "`")
			for i := 1; i+5 < len(values); i += 6 {
				n := intsIn(values[i+1])
				if len(n) > 0 {
					info.Motions = append(info.Motions, auraMotion{Job: strings.Trim(values[i], "[] "), GrowType: n[0], Action: strings.TrimSuffix(strings.Trim(values[i+2], "[] "), " motion"), Path: values[i+4]})
				}
			}
		case "[effect part set index]":
			if n := intsIn(line); len(n) > 0 {
				info.EffectSet = n[0]
			}
		case "[variation]":
			if n := intsIn(line); len(n) >= 1 {
				if expanded != nil {
					expanded.A = n[0]
					if len(n) > 1 {
						expanded.B = n[1]
					}
					continue
				}
				a = n[0]
				if len(n) >= 2 {
					b = n[1]
				}
			}
		case "[layer variation]":
			if n := intsIn(line); len(n) >= 1 {
				layerZ = n[0]
				layerName = ""
				if i := strings.Index(line, "`"); i >= 0 {
					values := strings.Split(line[i:], "`")
					layerName = values[len(values)-2]
				}
				if layerName != "" {
					layer := equLayer{Z: layerZ, Layer: layerName}
					values := strings.Split(line, "`")
					if len(values) >= 5 {
						layer.Effect = strings.ToUpper(values[1])
					}
					if expanded != nil {
						expanded.Layers = append(expanded.Layers, layer)
					} else {
						layers = append(layers, layer)
					}
				}
			}
		case "[expand path]":
			if expanded != nil {
				expanded.Path = strings.Trim(line, "` \t")
			}
		case "[ani equiped type]":
			if expanded != nil {
				expanded.Type = strings.Trim(line, "` \t")
			}
		case "[item category]":
			category := strings.Trim(line, "` \t")
			info.Transparent = info.Transparent || category == "random clear avatar" || category == "clear avatar"
		case "[hide equipment]":
			// PVF 导出可能把多个带反引号的部位放在同一行。
			values := strings.Split(line, "`")
			for i := 1; i < len(values); i += 2 {
				info.HiddenParts = append(info.HiddenParts, parseEquType(values[i]))
			}
		case "[hide layer]":
			info.HiddenLayers = append(info.HiddenLayers, intsIn(line)...)
		case "[equipment type]":
			if info.Part == "" {
				info.Part = parseEquType(line)
			}
		}
	}
	flush()
	// 武器扩展和光环特效通常没有 animation job，不能按普通服装过滤掉。
	if info.Part == "weapon" || info.Part == "aurora" {
		info.NoAppearance = !info.Transparent && len(info.Expanded) == 0 && len(info.Layers) == 0 && len(info.AuraEffects) == 0 && info.EffectSet == 0 && len(info.Motions) == 0
		return info, nil
	}
	// 透明克隆皮肤没有独立外观段；不得因缺少动画职业而从图鉴中丢弃。
	if !matched && curJob == "" && info.Part == "skin" {
		// 112580255 是旧版透明皮肤。当前 PVF 的英文名称和韩文说明均明确
		// 表示它没有外观，但未填写新版的 random clear avatar 分类。
		// 仅在它确实没有外观段时兼容，不将其它缺定义物品冒充透明皮肤。
		if itemID == 112580255 && len(info.Expanded) == 0 && len(info.Layers) == 0 {
			info.Transparent = true
		}
		info.NoAppearance = !info.Transparent
		return info, nil
	}
	if !matched {
		return info, fmt.Errorf("定义里没有 %s 的外观段", job)
	}
	return info, nil
}

// fillTemplate 把 [variation] 的数字套进 .ani 的贴图模板。
//
// 模板形如 `.../sm_hair%02d%02da.img`：两个 %02d 分别是组号与变体序号，
// 末尾的 a/d 是层后缀（层不同模板本身就不一样，不需要我们再拼）。
// %02d 是最小宽度，204 会原样打印成 "204"，所以 sm_hair20403a.img 才对。
func fillTemplate(tmpl string, a, b int) (string, error) {
	placeholders := strings.Count(tmpl, "%")
	switch {
	case placeholders == 0:
		return tmpl, nil
	case placeholders == 1:
		return fmt.Sprintf(tmpl, a), nil
	case placeholders >= 2:
		return fmt.Sprintf(tmpl, a, b), nil
	}
	return "", fmt.Errorf("模板占位符异常：%s", tmpl)
}

// resolveLayerClips 取一个物品在本职业下的所有层动画，按 z 序升序（先画的在下）。
func (c *animCache) resolveLayerClips(sourcePVF, job, family string, info equInfo, action string, bodies ...appearanceLayer) ([]appearanceLayer, []string, error) {
	out := []appearanceLayer{}
	skipped := []string{}
	seen := map[string]bool{}
	for _, l := range info.Layers {
		if seen[l.Layer] {
			continue
		}
		seen[l.Layer] = true
		if info.Part == "skin" {
			if len(bodies) == 0 {
				return nil, skipped, fmt.Errorf("皮肤图层 %s 缺少本体动作", l.Layer)
			}
			// 皮肤编号取 variation 的第二项，包括扩展段里的 body_h。
			// 此类图层没有独立 .ani，沿用身体动作；特殊手臂用同编号的附属贴图。
			clip := bodies[0].Clip
			switch l.Layer {
			case "body_h":
			case "pinkghosthand":
				clip.Template = strings.Replace(clip.Template, "_body", "_body_pinkghosthand", 1)
			default:
				return nil, skipped, fmt.Errorf("无法识别皮肤图层：%s", l.Layer)
			}
			sprite, err := fillTemplate(clip.Template, info.B, 0)
			if err != nil {
				return nil, skipped, err
			}
			paletteSprite, err := fillTemplate(clip.Template, 0, 0)
			if err != nil {
				return nil, skipped, err
			}
			out = append(out, appearanceLayer{Part: info.Part, Layer: l.Layer, Z: l.Z, Sprite: sprite, Clip: clip, PaletteSprite: paletteSprite, Palette: info.B})
			continue
		}
		pvfPath := animPath(job, family, info.Part, l.Layer, action)
		cacheFamily := family
		if info.AnimationPath != "" {
			pvfPath = strings.TrimRight(info.AnimationPath, "/") + "/" + l.Layer + "/" + action + ".ani"
			cacheFamily += ":" + info.AnimationPath
		}
		clip, err := c.ensureClip(sourcePVF, job, cacheFamily, info.Part, l.Layer, action, pvfPath)
		if errors.Is(err, errAnimationAbsent) && len(bodies) > 0 {
			if strings.Contains(strings.ToLower(info.AnimationPath), "/weapon/") {
				clip, err = c.weaponBodyClip(sourcePVF, bodies[0].Clip, l.Layer, info.A, info.B)
			} else if job == "swordman" && family == "avatar" && info.Part == "hsword" && (l.Layer == "lswdb" || l.Layer == "lswdc") {
				// 桐人整身皮肤的双剑沿用本体帧；源资源为 weapon/lswd/lswd9000{b,c}.img，
				// 没有 hsword/lswd{b,c}/*.ani，也不是普通服装的下划线图层命名。
				clip = bodies[0].Clip
				prefix, _, ok := strings.Cut(strings.ToLower(strings.ReplaceAll(clip.Template, "\\", "/")), "/avatar/skin/")
				if !ok {
					return nil, skipped, fmt.Errorf("无法解析武器扩展的本体模板：%s", clip.Template)
				}
				clip.Template = prefix + "/weapon/lswd/lswd%02d%02d" + strings.TrimPrefix(l.Layer, "lswd") + ".img"
				err = nil
			} else {
				// 新职业的时装直接沿用本体动作，不一定另存每个部位的 .ani。
				clip, err = sharedBodyClip(bodies[0].Clip, info.Part, l.Layer)
			}
		}
		if err != nil {
			// 该层没有这个动作是正常的（不同部位动作集不同），但要把原因留下来。
			if errors.Is(err, errAnimationAbsent) {
				continue
			}
			skipped = append(skipped, fmt.Sprintf("%s/%s：%v", info.Part, l.Layer, err))
			continue
		}
		if len(bodies) > 0 {
			// 当前客户端时装与本体共用帧序；旧分层 .ani 只用于取贴图模板。
			// 男鬼默认裤子及道服裤站街为 94～97，旧文件的 176～179 已不适用。
			clip.Frames = bodies[0].Clip.Frames
		}
		if l.Effect != "" {
			clip.Frames = append([]animFrame(nil), clip.Frames...)
			for i := range clip.Frames {
				clip.Frames[i].Effect = l.Effect
			}
		}
		sprite, err := fillTemplate(clip.Template, info.A, info.B)
		if err != nil {
			skipped = append(skipped, fmt.Sprintf("%s/%s 贴图名：%v", info.Part, l.Layer, err))
			continue
		}
		paletteSprite := ""
		if info.B > 0 && strings.Count(clip.Template, "%") == 2 {
			paletteSprite, err = fillTemplate(clip.Template, info.A, 0)
			if err != nil {
				return nil, skipped, err
			}
		}
		out = append(out, appearanceLayer{
			Part:          info.Part,
			Layer:         l.Layer,
			Z:             l.Z,
			Sprite:        sprite,
			Clip:          clip,
			PaletteSprite: paletteSprite,
			Palette:       info.B,
		})
	}
	sort.SliceStable(out, func(i, j int) bool { return out[i].Z < out[j].Z })
	return out, skipped, nil
}

func sharedBodyClip(body animClip, part, layer string) (animClip, error) {
	stem, suffix, ok := strings.Cut(layer, "_")
	if !ok || stem == "" || suffix == "" {
		return animClip{}, fmt.Errorf("无法解析时装层名：%s", layer)
	}
	path := strings.ReplaceAll(body.Template, "\\", "/")
	parent := strings.LastIndex(path, "/skin/")
	marker := strings.LastIndex(path, "_body")
	if parent < 0 || marker <= parent {
		return animClip{}, fmt.Errorf("无法解析本体贴图模板：%s", path)
	}
	prefix := path[parent+len("/skin/") : marker]
	template := path[:parent] + "/" + animPartDir(part) + "/" + prefix + "_" + stem + "%02d%02d" + suffix + ".img"
	return animClip{Template: template, Frames: body.Frames}, nil
}

// 武器图层与本体共用帧序；模板从当前职业的 NPK 实际条目反查，
// 避免把 PVF 的 at_ 图层名误当成 IMG 的 sg_/fg_/mf_ 等职业前缀。
func (c *animCache) weaponBodyClip(sourcePVF string, body animClip, layer string, a, b int) (animClip, error) {
	path := strings.ToLower(strings.ReplaceAll(body.Template, "\\", "/"))
	root, _, ok := strings.Cut(path, "/avatar/skin/")
	if !ok {
		return animClip{}, fmt.Errorf("武器无法定位角色资源：%s", path)
	}
	root += "/weapon/"
	if c.weaponTemplates == nil {
		c.weaponTemplates = map[string]map[string]string{}
	}
	templates, loaded := c.weaponTemplates[root]
	if !loaded {
		templates = map[string]string{}
		packs := filepath.Join(filepath.Dir(sourcePVF), "ImagePacks2")
		prefix := "sprite_" + strings.ReplaceAll(strings.TrimSuffix(root, "/"), "/", "_")
		files, err := os.ReadDir(packs)
		if err != nil {
			return animClip{}, err
		}
		pattern := regexp.MustCompile(`^(.*?)([0-9]+)([a-z][0-9]*)\.img$`)
		for _, file := range files {
			if file.IsDir() || !strings.HasPrefix(strings.ToLower(file.Name()), prefix) || !strings.EqualFold(filepath.Ext(file.Name()), ".npk") {
				continue
			}
			a, err := npkicon.OpenArchive(filepath.Join(packs, file.Name()))
			if err != nil {
				return animClip{}, err
			}
			for _, name := range a.Names() {
				name = strings.TrimPrefix(name, "sprite/")
				if !strings.HasPrefix(name, root) {
					continue
				}
				base := filepath.Base(name)
				// 同包的 (tn) 前缀是另一套分级资源，不与普通武器争用模板。
				if strings.HasPrefix(base, "(") {
					continue
				}
				match := pattern.FindStringSubmatch(base)
				if len(match) != 4 || len(match[2]) < 4 {
					continue
				}
				stem := match[1]
				if at := strings.LastIndex(stem, "_"); at >= 0 {
					stem = stem[at+1:]
				}
				key := stem + match[3] + "|" + match[2]
				template := strings.TrimSuffix(name, base) + match[1] + "%02d%02d" + match[3] + ".img"
				if old, found := templates[key]; found && old != template {
					// lswd 同名条目也存在于 lgswd 包；优先采用图层自身的资源目录。
					direct := root + stem + "/"
					if strings.HasPrefix(template, direct) {
						templates[key] = template
					} else if !strings.HasPrefix(old, direct) {
						templates[key] = ""
					}
				} else if !found {
					templates[key] = template
				}
			}
		}
		c.weaponTemplates[root] = templates
	}
	key := strings.ToLower(layer)
	if at := strings.LastIndex(key, "_"); at >= 0 {
		key = key[at+1:]
	}
	// PVF 使用 twinsword 图层名，实际 IMG 使用 twinswd。
	key = strings.Replace(key, "twinsword", "twinswd", 1)
	template := templates[key+fmt.Sprintf("|%02d%02d", a, b)]
	if template == "" && b > 0 {
		template = templates[key+fmt.Sprintf("|%02d00", a)]
	}
	if template == "" {
		return animClip{}, fmt.Errorf("当前职业武器图层 %s（编号 %d/%d，目录 %s）没有唯一贴图模板", layer, a, b, root)
	}
	return animClip{Template: template, Frames: body.Frames}, nil
}

// appearanceLayer 是一层待绘制的动画。
type appearanceLayer struct {
	Part          string   `json:"part"`
	Layer         string   `json:"layer"`
	Z             int      `json:"z"`
	Sprite        string   `json:"sprite"` // NPK 内部路径
	Clip          animClip `json:"clip"`
	PaletteSprite string   `json:"palette_sprite,omitempty"`
	Palette       int      `json:"palette,omitempty"`
	StartMS       int      `json:"start_ms,omitempty"`
	CycleMS       int      `json:"cycle_ms,omitempty"`
}

// partOrder 决定同一 z 值时的绘制次序（数组越靠前越先画）。
var partOrder = []string{"skin", "body", "shoes", "pants", "coat", "belt", "neck", "face", "hair", "cap", "aura"}

func partRank(part string) int {
	for i, p := range partOrder {
		if p == part {
			return i
		}
	}
	return len(partOrder)
}

// sortLayers 按 z 序、再按部位次序排序，保证叠放正确。
func sortLayers(layers []appearanceLayer) {
	sort.SliceStable(layers, func(i, j int) bool {
		if layers[i].Z != layers[j].Z {
			return layers[i].Z < layers[j].Z
		}
		return partRank(layers[i].Part) < partRank(layers[j].Part)
	})
}

// 本体（身体）动画：实测站立是 character/<职业>/animation/stay.ani。
// 注意 01a_body.ani 那种是"身体层 01a 的某个动作"（技能），不是站立 —— 一开始用错，
// 结果 8 个职业里只有剑士能出图，而且姿势是战斗架势。
const (
	bodyAction = "stay"
	bodyAnim   = "stay"
)

// resolveBodyLayer 取本体（身体）动画。没有皮肤时装时 [variation] 记 0，对应 *_body0000.img。
//
// 同目录下的两套职业本体不同，必须与角色资源族一致：
//
//	avatar：character/<职业>/animation/stay.ani → Equipment/.../ft_body%04d.img
//	at_avatar：character/<职业>/atanimation/stay.ani → ATEquipment/.../fm_body%04d.img
//
// 两套资源的锚点不同，不能混用。
func (c *animCache) resolveBodyLayer(sourcePVF, job string, skinNumber int, family, action string, motionDirs ...string) (appearanceLayer, error) {
	if family != "at_avatar" {
		family = "avatar"
	}
	if action == "" {
		action = bodyAction
	}
	pvfPath := bodyAnimPathFor(job, action, family)
	cacheFamily := family
	if len(motionDirs) > 0 && motionDirs[0] != "" {
		pvfPath = "character/" + job + "/" + motionDirs[0] + "/" + action + ".ani"
		cacheFamily += ":" + motionDirs[0]
	}
	if len(motionDirs) > 1 && motionDirs[1] != "" {
		pvfPath = motionDirs[1]
		cacheFamily += ":" + pvfPath
	}
	clip, err := c.ensureClip(sourcePVF, job, "body", cacheFamily, action, action, pvfPath)
	if err != nil {
		return appearanceLayer{}, err
	}
	sprite, err := fillTemplate(clip.Template, skinNumber, 0)
	if err != nil {
		return appearanceLayer{}, err
	}
	paletteSprite, err := fillTemplate(clip.Template, 0, 0)
	if err != nil {
		return appearanceLayer{}, err
	}
	// 新版 NPK 将部分肤色收在 body0000 的 V6 调色板中；独立皮肤文件仍优先。
	return appearanceLayer{Part: "body", Layer: action, Z: 1100, Sprite: sprite, Clip: clip, PaletteSprite: paletteSprite, Palette: skinNumber}, nil
}

// frameAt 取某层在"第 t 个时间步"应画的帧（各层帧数不同，按各自长度循环）。
func frameAt(clip animClip, t int) animFrame {
	if len(clip.Frames) == 0 {
		return animFrame{}
	}
	return clip.Frames[t%len(clip.Frames)]
}

// totalSteps 取所有层帧数的最大值，作为一次性生成的合成帧数。
func totalSteps(layers []appearanceLayer) int {
	n := 1
	for _, l := range layers {
		if len(l.Clip.Frames) > n {
			n = len(l.Clip.Frames)
		}
	}
	return n
}

// atoiSafe 容错转整数（配置文件里可能有空值）。
func atoiSafe(s string) int {
	v, err := strconv.Atoi(strings.TrimSpace(s))
	if err != nil {
		return 0
	}
	return v
}

// avatarMapEntry 是一件时装的外观映射（离线预生成，运行时不再读内层 PVF）。
type avatarMapEntry struct {
	Part          string         `json:"p"`
	Job           string         `json:"j"` // 物品路径里的职业（基础职业，子职业共用）
	Family        string         `json:"f"` // avatar / at_avatar，区分同目录下的两套职业资源。
	A             int            `json:"a"`
	B             int            `json:"b"`
	Layers        [][2]any       `json:"l"` // [z, 层名]
	Expanded      []equExpansion `json:"expanded,omitempty"`
	HiddenParts   []string       `json:"hidden_parts,omitempty"`
	HiddenLayers  []int          `json:"hidden_layers,omitempty"`
	Transparent   bool           `json:"transparent,omitempty"`
	NoAppearance  bool           `json:"no_appearance,omitempty"`
	AuraEffects   []auraEffect   `json:"aura_effects,omitempty"`
	AuraPositions []auraPosition `json:"aura_positions,omitempty"`
	EffectSet     int            `json:"effect_set,omitempty"`
	Universal     bool           `json:"universal,omitempty"`
	Motions       []auraMotion   `json:"motions,omitempty"`
}

type avatarMapFile struct {
	Version int                       `json:"version,omitempty"`
	Source  string                    `json:"source"`
	Built   string                    `json:"built_at"`
	Items   map[string]avatarMapEntry `json:"items"`
}

// buildAvatarMapFiles 扫描全部时装物品，导出"物品 → 部位/贴图编号/层"映射。
//
// 外观映射保存在当前客户端指纹的展示缓存中；定义和动画仍使用共享只读 PVF。
// 职业取物品自己路径里的职业（equipment/character/<职业>/...），
// 与角色职业一致（子职业的角色其物品路径也是基础职业）。
func buildAvatarMapFiles(p paths, clientPVF, out string) error {
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return err
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	file := avatarMapFile{Version: 7, Source: idx.Source() + " + 当前 PVF 的装备定义", Items: map[string]avatarMapEntry{}}
	scanned, withPath, parsed, noJob := 0, 0, 0, 0
	for _, it := range idx.items {
		if it.Kind != "avatar" || it.Path == "" {
			continue
		}
		scanned++
		withPath++
		// 从路径取职业：equipment/character/<职业>/<家族>/<部位>/...
		segs := strings.Split(strings.ReplaceAll(it.Path, "\\", "/"), "/")
		if len(segs) < 4 || segs[0] != "equipment" || segs[1] != "character" {
			noJob++
			continue
		}
		job := segs[2]
		text, err := arch.ReadText(it.Path)
		if err != nil {
			continue
		}
		info, err := parseEquAppearance(text, job, it.ID)
		if err != nil && job == "mage" {
			info, err = parseEquAppearance(text, "creator mage", it.ID)
		}
		if err != nil || info.Part == "" {
			continue
		}
		layers := make([][2]any, 0, len(info.Layers))
		for _, l := range info.Layers {
			layers = append(layers, [2]any{l.Z, l.Layer})
		}
		family := "avatar"
		if strings.Contains(strings.ToLower(it.Path), "/at_avatar/") {
			family = "at_avatar"
		}
		file.Items[strconv.FormatUint(uint64(it.ID), 10)] = avatarMapEntry{
			Part: info.Part, Job: job, Family: family, A: info.A, B: info.B, Layers: layers,
			Expanded: info.Expanded, HiddenParts: info.HiddenParts, HiddenLayers: info.HiddenLayers,
			Transparent: info.Transparent, NoAppearance: info.NoAppearance,
			AuraEffects: info.AuraEffects, AuraPositions: info.AuraPositions, EffectSet: info.EffectSet,
			Motions:   info.Motions,
			Universal: (info.Part == "aurora" || info.Transparent && info.Part == "weapon") && (len(it.Jobs) == 0 || containsJob(it.Jobs, "[all]")),
		}
		parsed++
	}
	file.Built = time.Now().Format("2006-01-02T15:04:05-07:00")
	if err := os.MkdirAll(filepath.Dir(out), 0o755); err != nil {
		return err
	}
	b, err := json.Marshal(file)
	if err != nil {
		return err
	}
	if err := os.WriteFile(out, b, 0o644); err != nil {
		return err
	}
	st, _ := os.Stat(out)
	fmt.Fprintf(os.Stderr, "时装外观映射已写出：%s\n", out)
	fmt.Fprintf(os.Stderr, "  时装 %d 件（有路径 %d）→ 解析成功 %d 件；路径不含职业 %d 件；文件 %.2f MB\n",
		scanned, withPath, parsed, noJob, float64(st.Size())/(1024*1024))
	return nil
}

// loadAvatarMap 读取离线映射表。
func loadAvatarMap(path string) *avatarMapFile {
	b, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	var f avatarMapFile
	if err := json.Unmarshal(b, &f); err != nil {
		fmt.Fprintf(os.Stderr, "警告：时装外观映射 %s 损坏：%v\n", path, err)
		return nil
	}
	return &f
}

// 只升级时装映射，不使现有名称、图标及详情缓存失效。
func loadCurrentAvatarMap(p paths) (*avatarMapFile, error) {
	dir := filepath.Dir(p.itemIndex)
	for _, name := range []string{"avatar.appearance-v7.json", "avatar.appearance.json"} {
		if m := loadAvatarMap(filepath.Join(dir, name)); m != nil && m.Version >= 7 {
			return m, nil
		}
	}
	path := filepath.Join(dir, "avatar.appearance-v7.json")
	fmt.Fprintln(os.Stderr, "GM_PROGRESS: 正在更新全职业时装映射…")
	if err := buildAvatarMapFiles(p, p.clientPVF, path); err != nil {
		return nil, err
	}
	m := loadAvatarMap(path)
	if m == nil {
		return nil, fmt.Errorf("更新后的时装映射读取失败")
	}
	return m, nil
}

// lookup 取某件时装的外观信息。
func (f *avatarMapFile) lookup(id uint32) (avatarMapEntry, bool) {
	if f == nil {
		return avatarMapEntry{}, false
	}
	e, ok := f.Items[strconv.FormatUint(uint64(id), 10)]
	return e, ok
}

func containsJob(jobs []string, want string) bool {
	for _, job := range jobs {
		if job == want {
			return true
		}
	}
	return false
}

func (e avatarMapEntry) matchesProfile(profile appearanceProfile) bool {
	return e.Universal || e.Job == profile.Job && e.Family == profile.Family
}

func (e avatarMapEntry) motionPath(profile appearanceProfile, action string) string {
	for _, motion := range e.Motions {
		if motion.Job == profile.AnimationJob && motion.GrowType == profile.GrowType && motion.Action == action {
			return motion.Path
		}
	}
	return ""
}

func (c *animCache) resolveAuraLayers(source string, entry avatarMapEntry, profile appearanceProfile, action string) ([]appearanceLayer, error) {
	effects := append([]auraEffect(nil), entry.AuraEffects...)
	offsetX, offsetY := 0, 0
	if entry.EffectSet != 0 {
		set, err := c.loadAuraSet(source, entry.EffectSet)
		if err != nil {
			return nil, err
		}
		extra := set.Effects
		switch set.Kind {
		case 0:
			if action != "move" {
				extra = nil
			}
		case 2:
			if len(extra) != 4 {
				return nil, fmt.Errorf("特效组 %d 的站立/移动动画数量异常", entry.EffectSet)
			}
			if action == "move" {
				extra = extra[2:]
			} else {
				extra = extra[:2]
			}
		default:
			return nil, fmt.Errorf("特效组 %d 的动作类型 %d 未识别", entry.EffectSet, set.Kind)
		}
		effects = append(effects, extra...)
		offsetX, offsetY = set.X, set.Y
	}
	var layers []appearanceLayer
	for i, effect := range effects {
		x, y := 0, 0
		if i >= len(entry.AuraEffects) {
			x, y = offsetX, offsetY
		}
		for _, pos := range entry.AuraPositions {
			if pos.Layer != i || pos.Job != profile.AnimationJob {
				continue
			}
			x += pos.X
			y += pos.Y
		}
		z := -30000
		if effect.Front != 0 {
			z = 30000
		}
		extra, err := c.auraAnimationLayers(source, effect.Path, z, x, y, map[string]bool{})
		if err != nil {
			return nil, err
		}
		layers = append(layers, extra...)
	}
	if path := entry.motionPath(profile, action); path != "" {
		extra, err := c.auraAnimationLayers(source, path, 0, 0, 0, map[string]bool{})
		if err != nil {
			return nil, err
		}
		// 主层已经作为角色本体参与服装与武器同步，这里只加入附属特效。
		if len(extra) > 1 {
			layers = append(layers, extra[1:]...)
		}
	}
	if len(layers) == 0 && entry.EffectSet == 0 && len(entry.Motions) == 0 {
		return nil, fmt.Errorf("没有可显示的光环动画")
	}
	return layers, nil
}

// ALS 是动画的附属图层声明；Base.ani 可以只有时间轴，本身完全透明。
func (c *animCache) auraAnimationLayers(source, path string, z, x, y int, visiting map[string]bool) ([]appearanceLayer, error) {
	clip, err := c.ensureClip(source, "common", "aura", path, "effect", "loop", path)
	if err != nil {
		return nil, err
	}
	if clip.SourcePath != "" {
		path = clip.SourcePath
	}
	key := strings.ToLower(strings.ReplaceAll(path, "\\", "/"))
	if visiting[key] || len(visiting) > 16 {
		return nil, fmt.Errorf("光环动画循环引用：%s", path)
	}
	visiting[key] = true
	defer delete(visiting, key)
	frames := append([]animFrame(nil), clip.Frames...)
	for i := range frames {
		frames[i].X += x
		frames[i].Y += y
	}
	clip.Frames = frames
	var layers []appearanceLayer
	if clip.Template != "" {
		layers = append(layers, appearanceLayer{Part: "aurora", Layer: path, Z: z, Sprite: clip.Template, Clip: clip})
	}
	a, err := openGMArchive(source)
	if err != nil {
		return nil, err
	}
	text, err := a.ReadText(path + ".als")
	if errors.Is(err, pvf.ErrFileNotFound) {
		return layers, nil
	}
	if err != nil {
		return nil, err
	}
	aliases := map[string]string{}
	for _, raw := range strings.Split(text, "\n") {
		section := strings.TrimSpace(raw)
		if strings.HasPrefix(section, "[") && strings.HasSuffix(section, "]") && section != "[use animation]" && section != "[none effect add]" && section != "[add]" {
			return nil, fmt.Errorf("光环附属动画 %s 的 %s 尚未解析", path, section)
		}
	}
	for _, block := range strings.Split(text, "[use animation]")[1:] {
		v := strings.Split(block, "`")
		if len(v) >= 4 {
			aliases[v[3]] = v[1]
		}
	}
	for _, block := range strings.Split(strings.ReplaceAll(text, "[add]", "[none effect add]"), "[none effect add]")[1:] {
		v := strings.Split(block, "`")
		n := intsIn(v[0])
		if len(n) < 2 || len(v) < 2 || aliases[v[1]] == "" {
			return nil, fmt.Errorf("光环附属动画定义无效：%s", path)
		}
		child := strings.ReplaceAll(aliases[v[1]], "\\", "/")
		if !strings.HasPrefix(strings.ToLower(child), "character/") {
			child = filepath.ToSlash(filepath.Join(filepath.Dir(path), child))
		}
		extra, err := c.auraAnimationLayers(source, child, z+n[1], x, y, visiting)
		if err != nil {
			return nil, err
		}
		start, cycle := 0, 0
		for i, f := range frames {
			delay := max(1, f.Delay)
			cycle += delay
			if i < n[0] {
				start += delay
			}
		}
		for i := range extra {
			extra[i].StartMS += start
			extra[i].CycleMS = cycle
		}
		layers = append(layers, extra...)
	}
	return layers, nil
}

func appearanceSprite(l appearanceLayer, f animFrame) (string, error) {
	if f.Sub < 0 {
		return "", nil
	}
	if len(l.Clip.Templates) <= 1 && f.Sub == 0 {
		return l.Sprite, nil
	}
	if f.Sub >= len(l.Clip.Templates) {
		return "", fmt.Errorf("动画子图 %d 超出 %d 个贴图定义", f.Sub, len(l.Clip.Templates))
	}
	return l.Clip.Templates[f.Sub], nil
}

// equInfoFromMap 把离线映射条目还原成 equInfo，复用同一套层解析逻辑。
func equInfoFromMap(e avatarMapEntry) equInfo {
	info := equInfo{Part: e.Part, A: e.A, B: e.B, Expanded: e.Expanded, HiddenParts: e.HiddenParts, HiddenLayers: e.HiddenLayers}
	for _, l := range e.Layers {
		var z int
		switch value := l[0].(type) {
		case float64:
			z = int(value)
		case int:
			z = value
		}
		name, _ := l[1].(string)
		if name == "" {
			continue
		}
		info.Layers = append(info.Layers, equLayer{Z: z, Layer: name})
	}
	return info
}

// resolveAppearanceLayers 共用试穿和资源检查的图层选择，包含隐藏规则与扩展动画。
func resolveAppearanceLayers(m *avatarMapFile, anims *animCache, sourcePVF string, profile appearanceProfile, itemIDs []uint32, action string) ([]appearanceLayer, []string, error) {
	job, bodyFamily := profile.Job, profile.Family
	if m == nil {
		return nil, nil, fmt.Errorf("时装外观映射表不可用，请先运行 -build-avatar-map 生成")
	}
	if action == "" {
		action = "stay"
	}
	var skippedLayers []string
	layers := []appearanceLayer{}

	// 职业与男女资源族由角色确定，不能被试穿物品反向改写。
	for _, id := range itemIDs {
		e, ok := m.lookup(id)
		if !ok || !e.matchesProfile(profile) {
			return nil, nil, fmt.Errorf("时装 %d 不属于当前角色的外观资源", id)
		}
	}

	// 同部位只保留最后一件：前端的"试穿"是不断往列表里加，靠这里实现替换语义。
	partOrderSeen := []string{}
	lastByPart := map[string]uint32{}
	for _, id := range itemIDs {
		e, ok := m.lookup(id)
		if !ok {
			skippedLayers = append(skippedLayers, fmt.Sprintf("物品 %d：映射表里没有（可能不是外观类时装）", id))
			continue
		}
		if e.Part == "" {
			continue
		}
		if e.NoAppearance {
			return nil, nil, fmt.Errorf("物品 %d 的源定义没有独立外观，无法试穿", id)
		}
		if e.Transparent {
			// 克隆皮肤不替换外观；保留前面的实际皮肤或职业默认皮肤。
			continue
		}
		if _, seen := lastByPart[e.Part]; !seen {
			partOrderSeen = append(partOrderSeen, e.Part)
		}
		lastByPart[e.Part] = id
	}
	// 皮肤 variation 的第二项才是身体编号，不能把所有皮肤都画成编号 0。
	// 声明了 body_h 的皮肤由独立图层绘制，基础身体仍参与隐藏规则。
	skin, hasSkin := m.lookup(lastByPart["skin"])
	skinNumber := 0
	separateSkin := len(skin.Layers) > 0
	for _, expansion := range skin.Expanded {
		if strings.HasSuffix(strings.TrimRight(expansion.Path, "/\\"), "/skin") && len(expansion.Layers) > 0 {
			separateSkin = true
		}
	}
	if hasSkin && !separateSkin {
		skinNumber = skin.B
	}
	aura, _ := m.lookup(lastByPart["aurora"])
	body, err := anims.resolveBodyLayer(sourcePVF, job, skinNumber, bodyFamily, action, profile.MotionDir, aura.motionPath(profile, action))
	if err != nil {
		return nil, nil, fmt.Errorf("当前角色本体动画不可用：%w", err)
	}
	layers = append(layers, body)
	hiddenParts, hiddenLayers := map[string]bool{}, map[int]bool{}
	for _, id := range lastByPart {
		e, _ := m.lookup(id)
		for _, part := range e.HiddenParts {
			hiddenParts[part] = true
		}
		for _, z := range e.HiddenLayers {
			hiddenLayers[z] = true
		}
	}
	for _, part := range partOrderSeen {
		if hiddenParts[part] {
			continue
		}
		id := lastByPart[part]
		e, _ := m.lookup(id)
		if e.Part == "aurora" {
			extra, err := anims.resolveAuraLayers(sourcePVF, e, profile, action)
			if err != nil {
				return nil, nil, fmt.Errorf("光环 %d：%w", id, err)
			}
			layers = append(layers, extra...)
			continue
		}
		family := e.Family
		if family == "" {
			family = "avatar"
		}
		partLayers, skipped, err := anims.resolveLayerClips(sourcePVF, job, family, equInfoFromMap(e), action, body)
		if err != nil {
			skippedLayers = append(skippedLayers, fmt.Sprintf("物品 %d：%v", id, err))
			continue
		}
		skippedLayers = append(skippedLayers, skipped...)
		if len(partLayers) == 0 && len(e.Layers) > 0 {
			skippedLayers = append(skippedLayers, fmt.Sprintf("物品 %d 没有 %s 动作图层", id, action))
		}
		layers = append(layers, partLayers...)
	}
	visible := layers[:0]
	for _, layer := range layers {
		// 整身皮肤自身替换后的身体不是被隐藏的基础装扮。
		// B=0、外观完全来自扩展衣服的皮肤仍隐藏基础身体。
		ownSkin := layer.Part == "body" && skinNumber != 0 && !hiddenParts["skin"]
		if !hiddenLayers[layer.Z] || ownSkin {
			visible = append(visible, layer)
		}
	}
	layers = visible
	// 变身皮肤隐藏基础时装后，仍须绘制它自己声明的扩展动画。
	for _, part := range partOrderSeen {
		e, _ := m.lookup(lastByPart[part])
		if hiddenParts[part] {
			continue
		}
		selectedGrow := 0
		for _, expansion := range e.Expanded {
			if expansion.GrowType > 0 && expansion.GrowType == profile.GrowType {
				selectedGrow = expansion.GrowType
			}
		}
		for _, expansion := range e.Expanded {
			if expansion.GrowType != selectedGrow {
				continue
			}
			// 空扩展段只声明装备类型/声音规则，没有任何需要绘制的图层。
			if len(expansion.Layers) == 0 {
				continue
			}
			path := strings.TrimRight(strings.ReplaceAll(expansion.Path, "\\", "/"), "/")
			info := equInfo{Part: filepath.Base(path), AnimationPath: path, A: expansion.A, B: expansion.B, Layers: expansion.Layers}
			if path == "" && e.Part == "skin" && expansion.Type == "skill coat" {
				// 当前皮肤的无目录扩展为同族身体附属层，编号来自扩展段。
				info.Part = "skin"
			} else if path == "" {
				return nil, nil, fmt.Errorf("物品 %d 的扩展动画缺少资源目录", lastByPart[part])
			}
			extra, skipped, err := anims.resolveLayerClips(sourcePVF, job, e.Family, info, action, body)
			if err != nil {
				return nil, nil, err
			}
			if len(skipped) > 0 {
				return nil, nil, fmt.Errorf("扩展动画：%s", strings.Join(skipped, "; "))
			}
			if len(extra) == 0 {
				return nil, nil, fmt.Errorf("物品 %d 的扩展没有 %s 动作图层", lastByPart[part], action)
			}
			if e.Part == "weapon" {
				for i := range extra {
					extra[i].Part = "weapon"
				}
			}
			layers = append(layers, extra...)
		}
	}
	sortLayers(layers)
	if len(layers) == 0 {
		// 区分动画缺失和客户端资源不完整。
		if !m.hasJob(job) {
			return nil, nil, fmt.Errorf("当前客户端里没有 %s 的时装动画数据（该职业不在这版客户端内）", job)
		}
		return nil, nil, fmt.Errorf("没有取到动画，请检查客户端资源是否完整（%s）", sourcePVF)
	}

	return layers, skippedLayers, nil
}

// buildAppearanceFromMap 是运行时用的拼合入口，图层选择与外观检查保持一致。
func buildAppearanceFromMap(m *avatarMapFile, icons *npkicon.Cache, anims *animCache, sourcePVF string, profile appearanceProfile, itemIDs []uint32, action string) (*appearanceResult, error) {
	layers, skipped, err := resolveAppearanceLayers(m, anims, sourcePVF, profile, itemIDs, action)
	if err != nil {
		return nil, err
	}
	res := &appearanceResult{Job: profile.Job, Skipped: skipped}

	minX, minY, maxX, maxY := 0, 0, 0, 0
	first := true
	for _, l := range layers {
		sprite, palette, err := icons.ResolveVariant(l.Sprite, l.PaletteSprite, l.Palette)
		if err != nil {
			return nil, fmt.Errorf("%s/%s 贴图不可用（%s）：%w", l.Part, l.Layer, l.Sprite, err)
		}
		out := appearanceLayerOut{Part: l.Part, Layer: l.Layer, Sprite: sprite, Palette: palette, Z: l.Z, StartMS: l.StartMS, CycleMS: l.CycleMS}
		fmt.Fprintf(os.Stderr, "GM_PREVIEW: 解码 %s/%s，共%d帧\n", l.Part, l.Layer, len(l.Clip.Frames))
		for _, f := range l.Clip.Frames {
			frameSprite, err := appearanceSprite(l, f)
			if err != nil {
				return nil, err
			}
			if frameSprite == "" || f.Index < 0 {
				out.Frames = append(out.Frames, appearanceFrame{Delay: f.Delay})
				continue
			}
			if frameSprite == l.Sprite {
				frameSprite = sprite
			}
			png64, w, h, dx, dy, err := frameToPNG(icons, frameSprite, f.Index, palette, f.Color)
			if err != nil {
				return nil, fmt.Errorf("%s/%s 第 %d 帧：%w", l.Part, l.Layer, f.Index, err)
			}
			f.X += dx
			f.Y += dy
			out.Frames = append(out.Frames, appearanceFrame{X: f.X, Y: f.Y, Delay: f.Delay, PNG: png64, W: w, H: h, Effect: f.Effect})
			if w == 0 || h == 0 {
				continue // 透明占位帧保留时序，但不扩大角色画布。
			}
			if first {
				minX, minY, maxX, maxY = f.X, f.Y, f.X+w, f.Y+h
				first = false
				continue
			}
			if f.X < minX {
				minX = f.X
			}
			if f.Y < minY {
				minY = f.Y
			}
			if f.X+w > maxX {
				maxX = f.X + w
			}
			if f.Y+h > maxY {
				maxY = f.Y + h
			}
		}
		if len(out.Frames) > 0 {
			res.Layers = append(res.Layers, out)
		}
	}
	res.OriginX = -minX
	res.OriginY = -minY
	res.Width = maxX - minX
	res.Height = maxY - minY
	if res.Width <= 0 || res.Height <= 0 {
		return nil, fmt.Errorf("没有解出任何帧（贴图缺失？）")
	}
	return res, nil
}

// bridgeAppearancePreview 处理 appearance.preview 请求。
//
// 入参：{"job":"swordman","items":[501562717,...],"action":"stay"}
// 返回：各层每帧的 PNG（base64）+ 坐标 + 延时，由前端负责播放与缩放。
func (s *server) bridgeAppearancePreview(body json.RawMessage) (map[string]any, error) {
	started := time.Now()
	defer func() {
		fmt.Fprintf(os.Stderr, "GM_PREVIEW: 本次预览处理结束，耗时%s\n", time.Since(started).Round(time.Millisecond))
	}()
	fmt.Fprintln(os.Stderr, "GM_PREVIEW: 读取时装映射与默认装扮")
	var req struct {
		Job       string   `json:"job"`
		Account   int64    `json:"account"`
		Character int64    `json:"character"`
		Items     []uint32 `json:"items"`
		Action    string   `json:"action"`
	}
	if len(body) > 0 {
		if err := json.Unmarshal(body, &req); err != nil {
			return nil, fmt.Errorf("外观请求解析失败：%w", err)
		}
	}
	if req.Action == "" {
		req.Action = "rest"
	}
	if req.Action != "rest" && req.Action != "stay" && req.Action != "move" {
		return nil, fmt.Errorf("预览动作仅支持站街、进图或移动")
	}
	// 默认跟随收件角色；显式选择的预览职业只影响外观，不修改角色存档。
	profile := appearanceProfile{Job: normalizeJob(req.Job), Family: "avatar"}
	if strings.HasPrefix(strings.Trim(req.Job, "[] "), "at ") {
		profile.Family = "at_avatar"
	}
	if req.Character > 0 || s.resourcesOnly {
		p, err := s.resolveRoleAppearance(context.Background(), req.Account, req.Character, req.Job)
		if err != nil {
			return nil, err
		}
		profile = p
	}
	if profile.Job == "" {
		return nil, fmt.Errorf("外观请求缺少职业（也没能按角色解析出来）")
	}
	if s.avatarMap == nil {
		var err error
		s.avatarMap, err = loadCurrentAvatarMap(s.paths)
		if err != nil {
			return nil, err
		}
	}
	animPath := filepath.Join(filepath.Dir(s.paths.itemText), "appearance.anim.json")
	if s.anims == nil {
		s.anims = loadAnimCache(animPath)
	}
	if s.icons == nil {
		dir := filepath.Join(filepath.Dir(s.paths.clientPVF), "ImagePacks2")
		s.icons = &iconStore{cache: npkicon.NewCache(dir)}
	}
	sourcePVF := s.paths.clientPVF
	// 默认装扮先入列，试穿只替换对应部位；清空试穿恢复同职业默认造型。
	defaults := s.defaultAppearanceItems(profile)
	if len(defaults) == 0 {
		return nil, fmt.Errorf("当前职业尚未找到默认装扮定义，无法生成完整默认外观")
	}
	items := append(defaults, req.Items...)
	m, err := appearanceMapForProfile(s.avatarMap, s.index, sourcePVF, profile, items)
	if err != nil {
		return nil, err
	}
	res, err := buildAppearanceFromMap(m, s.icons.cache, s.anims, sourcePVF, profile, items, req.Action)
	if err != nil {
		return nil, err
	}
	// 已读取的动画写入缓存，后续预览直接复用。
	if err := s.anims.save(animPath); err != nil {
		fmt.Fprintf(os.Stderr, "警告：动画缓存写入失败：%v\n", err)
	}
	b, err := json.Marshal(res)
	if err != nil {
		return nil, err
	}
	var out map[string]any
	if err := json.Unmarshal(b, &out); err != nil {
		return nil, err
	}
	return out, nil
}

// 检查缓存只存成功/失败结果，不保存解码图片，避免批量翻页累积像素内存。
func validateAppearanceLayers(icons *npkicon.Cache, layers []appearanceLayer, checked map[string]error) error {
	for _, l := range layers {
		groups := map[string][]int{}
		for _, f := range l.Clip.Frames {
			sprite, err := appearanceSprite(l, f)
			if err != nil {
				return err
			}
			if sprite != "" && f.Index >= 0 {
				groups[sprite] = append(groups[sprite], f.Index)
			}
		}
		if len(l.Clip.Frames) == 0 {
			return fmt.Errorf("%s 没有动作帧", l.Sprite)
		}
		for frameSprite, indices := range groups {
			key := fmt.Sprintf("%s|%s|%d|%v", frameSprite, l.PaletteSprite, l.Palette, indices)
			if err, ok := checked[key]; ok {
				if err != nil {
					return err
				}
				continue
			}
			sprite, palette, err := icons.ResolveVariant(frameSprite, l.PaletteSprite, l.Palette)
			if err == nil {
				err = icons.ValidateFrames(sprite, palette, indices)
			}
			if len(checked) >= 4096 {
				clear(checked)
			}
			checked[key] = err
			if err != nil {
				return fmt.Errorf("%s：%w", frameSprite, err)
			}
		}
	}
	return nil
}

// 图鉴只预检当前页，复用动画及有界解码检查缓存，不阻塞启动去扫描整个客户端。
func (s *server) appearanceIssues(profile appearanceProfile, items []ItemEntry) (map[string]string, error) {
	if s.anims == nil {
		s.anims = loadAnimCache(filepath.Join(filepath.Dir(s.paths.itemText), "appearance.anim.json"))
	}
	if s.icons == nil {
		s.icons = &iconStore{cache: npkicon.NewCache(filepath.Join(filepath.Dir(s.paths.clientPVF), "ImagePacks2"))}
	}
	if s.appearanceChecks == nil {
		s.appearanceChecks = map[string]error{}
	}
	defaults := s.defaultAppearanceItems(profile)
	if len(defaults) == 0 {
		return nil, fmt.Errorf("当前职业缺少默认装扮定义，无法检查试穿资源")
	}
	issues := map[string]string{}
	for _, item := range items {
		ids := append(append([]uint32(nil), defaults...), item.ID)
		m, err := appearanceMapForProfile(s.avatarMap, s.index, s.paths.clientPVF, profile, ids)
		if err != nil {
			return nil, err
		}
		for _, action := range []string{"rest", "stay"} {
			layers, skipped, err := resolveAppearanceLayers(m, s.anims, s.paths.clientPVF, profile, ids, action)
			if err == nil && len(skipped) > 0 {
				err = fmt.Errorf("%s", strings.Join(skipped, "; "))
			}
			if err == nil {
				err = validateAppearanceLayers(s.icons.cache, layers, s.appearanceChecks)
			}
			if err != nil {
				issues[idKey(item.ID)] = "当前客户端缺少或无法解析这件时装的外观资源，暂时无法试穿。"
				break
			}
		}
	}
	return issues, nil
}

// auditAppearance 同时核对实际图层选择和像素解码，不能用帧数检查替代解图。
func auditAppearance(p paths, sourcePVF, part string) error {
	m, err := loadCurrentAvatarMap(p)
	if err != nil {
		return err
	}
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return err
	}
	var characters catalog.Characters
	if p.resources != nil {
		characters = p.resources.professions
	} else if p.dataSource == "pvf" {
		a, e := openGMArchive(sourcePVF)
		if e != nil {
			return e
		}
		characters, err = catalog.ImportCharacters(a)
	} else {
		characters, err = catalog.LoadCharacters(filepath.Join(p.configs, "characters.skycastle-release.json"))
	}
	if err != nil {
		return err
	}
	s := &server{index: idx, avatarMap: m}
	type auditProfile struct {
		profile  appearanceProfile
		defaults []uint32
	}
	profiles := []auditProfile{}
	for _, prof := range characters.Professions {
		profile, err := profileFromProfession(prof)
		if err != nil {
			return err
		}
		profiles = append(profiles, auditProfile{profile, s.defaultAppearanceItems(profile)})
	}
	sort.Slice(profiles, func(i, j int) bool { return profiles[i].profile.AnimationJob < profiles[j].profile.AnimationJob })
	anims := &animCache{Clips: map[string]animClip{}}
	icons := npkicon.NewCache(filepath.Join(filepath.Dir(sourcePVF), "ImagePacks2"))
	refs := map[string]error{}
	failures, processed := 0, 0
	kinds := map[string]int{}
	ids := make([]string, 0, len(m.Items))
	for id := range m.Items {
		if part != "" && m.Items[id].Part != part {
			continue
		}
		ids = append(ids, id)
	}
	sort.Strings(ids)
	if len(ids) == 0 {
		return fmt.Errorf("部位 %q 没有可检查的外观定义", part)
	}
	combinations := 0
	for _, id := range ids {
		e := m.Items[id]
		numericID, itemErr := strconv.ParseUint(id, 10, 32)
		if itemErr != nil {
			return fmt.Errorf("时装映射物品编号无效：%s", id)
		}
		item, ok := idx.Get(uint32(numericID))
		if !ok {
			return fmt.Errorf("物品 %s 不在物品目录", id)
		}
		for _, candidate := range profiles {
			profile := candidate.profile
			if !e.matchesProfile(profile) {
				continue
			}
			allowed := len(item.Jobs) == 0
			for _, job := range item.Jobs {
				allowed = allowed || job == "[all]" || strings.Trim(job, "[] ") == profile.AnimationJob
			}
			if !allowed {
				continue
			}
			combinations++
			outfit := append(append([]uint32(nil), candidate.defaults...), uint32(numericID))
			mapped, err := appearanceMapForProfile(m, idx, sourcePVF, profile, outfit)
			if err != nil {
				itemErr = err
				break
			}
			actions := []string{"rest", "stay"}
			if e.Part == "weapon" || e.Part == "aurora" {
				actions = append(actions, "move")
			}
			growTypes := []int{0}
			seenGrow := map[int]bool{0: true}
			for _, expansion := range e.Expanded {
				if !seenGrow[expansion.GrowType] {
					seenGrow[expansion.GrowType] = true
					growTypes = append(growTypes, expansion.GrowType)
				}
			}
			for _, growType := range growTypes {
				profile.GrowType = growType
				for _, action := range actions {
					layers, skipped, err := resolveAppearanceLayers(mapped, anims, sourcePVF, profile, outfit, action)
					if err == nil && len(skipped) > 0 {
						err = fmt.Errorf("%s", strings.Join(skipped, "; "))
					}
					if err == nil {
						err = validateAppearanceLayers(icons, layers, refs)
					}
					if err != nil {
						itemErr = fmt.Errorf("职业 %s，动作 %s：%w", profile.AnimationJob, action, err)
						break
					}
				}
				if itemErr != nil {
					break
				}
			}
			if itemErr != nil {
				break
			}
		}
		if itemErr != nil {
			failures++
			kind := "其它"
			for _, pattern := range []string{"超出", "里没有", "找不到", "子图", "动作图层", "调色板"} {
				if strings.Contains(itemErr.Error(), pattern) {
					kind = pattern
					break
				}
			}
			kinds[kind]++
			if part != "" || kinds[kind] <= 3 {
				fmt.Printf("物品 %s：%v\n", id, itemErr)
			}
		}
		processed++
		if processed%1000 == 0 {
			fmt.Printf("已核对 %d/%d 件，失败 %d 件\n", processed, len(ids), failures)
		}
	}
	fmt.Printf("外观解码核对完成：%d 件，%d 个缓存检查结果，%d 个动作层，失败 %d 件\n", len(ids), len(refs), len(anims.Clips), failures)
	fmt.Printf("问题分类：%v\n", kinds)
	fmt.Printf("已覆盖 %d 个职业、%d 个物品职业组合及各自默认装扮\n", len(profiles), combinations)
	if failures > 0 {
		return fmt.Errorf("%d 件时装的外观引用未通过", failures)
	}
	return nil
}

// warmAnimCache 预抓全部"站立"动画并写进缓存。
//
// 直接从客户端读取各职业、家族、部位与图层的动画，供后续预览复用。
func warmAnimCache(p paths, sourcePVF string) error {
	cachePath := filepath.Join(filepath.Dir(p.itemText), "appearance.anim.json")
	m := loadAvatarMap(filepath.Join(filepath.Dir(p.itemIndex), "avatar.appearance.json"))
	if m == nil {
		return fmt.Errorf("时装外观映射表不可用，请先运行 -build-avatar-map")
	}
	anims := loadAnimCache(cachePath)
	jobs := map[string]bool{}
	type combo struct{ job, family, part, layer string }
	combos := map[string]combo{}
	for _, e := range m.Items {
		if e.Job == "" || e.Part == "" {
			continue
		}
		jobs[e.Job] = true
		for _, l := range e.Layers {
			name, _ := l[1].(string)
			if name == "" {
				continue
			}
			c := combo{e.Job, e.Family, e.Part, name}
			combos[strings.Join([]string{c.job, c.family, c.part, c.layer}, "|")] = c
		}
	}
	keys := make([]string, 0, len(combos))
	for k := range combos {
		keys = append(keys, k)
	}
	sort.Strings(keys)

	okBody, failBody := 0, 0
	for job := range jobs {
		// 同目录下的两套职业本体都要抓，at_avatar 对应 atanimation。
		for _, fam := range []string{"avatar", "at_avatar"} {
			if _, err := anims.ensureClip(sourcePVF, job, "body", fam, bodyAnim, bodyAction, bodyAnimPathFor(job, bodyAnim, fam)); err != nil {
				failBody++
			} else {
				okBody++
			}
		}
	}
	ok, fail := 0, 0
	fails := []string{}
	for i, k := range keys {
		c := combos[k]
		if _, err := anims.ensureClip(sourcePVF, c.job, c.family, c.part, c.layer, "stay", animPath(c.job, c.family, c.part, c.layer, "stay")); err != nil {
			fail++
			if len(fails) < 8 {
				fails = append(fails, c.job+"/"+c.family+"/"+c.part+"/"+c.layer)
			}
		} else {
			ok++
		}
		if (i+1)%200 == 0 {
			fmt.Printf("  已抓 %d/%d …\n", i+1, len(keys))
		}
	}
	if err := anims.save(cachePath); err != nil {
		return err
	}
	st, _ := os.Stat(cachePath)
	fmt.Printf("动画缓存已写出：%s（%.1f MB）\n", cachePath, float64(st.Size())/(1024*1024))
	fmt.Printf("  本体动画 %d 个职业（失败 %d）；站立动画 %d 段（无此动作或失败 %d）\n", okBody, failBody, ok, fail)
	if len(fails) > 0 {
		fmt.Printf("  失败样例：%s\n", strings.Join(fails, "、"))
	}
	return nil
}

// hasJob 判断映射表里有没有这个职业的时装（用来区分"客户端缺数据"与"工具没开"）。
func (f *avatarMapFile) hasJob(job string) bool {
	if f == nil {
		return false
	}
	for _, e := range f.Items {
		if e.Job == job {
			return true
		}
	}
	return false
}

// appearanceProfile 保留职业目录、资源族和客户端声明的默认装扮。
// at 代表同目录下的另一职业，不代表新旧时装，也不恒等于女性。
type appearanceProfile struct {
	Job          string
	Family       string
	Defaults     []int32
	AnimationJob string
	MotionDir    string
	GrowType     int
}

func (s *server) resolveRoleAppearance(ctx context.Context, account, characterID int64, previewJob string) (appearanceProfile, error) {
	if s.resourcesOnly {
		if s.resourceProfile == nil || s.resourceProfile.Job == "" {
			return appearanceProfile{}, fmt.Errorf("缺少本机预览职业信息，请重新选择预览职业")
		}
		return *s.resourceProfile, nil
	}
	if s.store == nil || account <= 0 || characterID <= 0 {
		return appearanceProfile{}, fmt.Errorf("请先选择账号和角色")
	}
	role, err := s.gmRole(ctx, account, characterID)
	if err != nil {
		return appearanceProfile{}, fmt.Errorf("读取角色失败：%w", err)
	}
	data, err := s.characterCatalog(role)
	if err != nil {
		return appearanceProfile{}, err
	}
	if previewJob == "" {
		profile, err := profileFromProfession(data.Professions[role.Profession])
		var state struct {
			Advancement int `json:"advancement"`
		}
		if err == nil {
			err = json.Unmarshal(role.State, &state)
			profile.GrowType = state.Advancement
		}
		return profile, err
	}
	job := strings.Trim(strings.ToLower(previewJob), "[] ")
	for _, prof := range data.Professions {
		if strings.Trim(strings.ToLower(prof.Job), "[] ") == job {
			profile, err := profileFromProfession(prof)
			if prof.ID == role.Profession {
				var state struct {
					Advancement int `json:"advancement"`
				}
				if err == nil {
					err = json.Unmarshal(role.State, &state)
					profile.GrowType = state.Advancement
				}
			}
			return profile, err
		}
	}
	return appearanceProfile{}, fmt.Errorf("未找到预览职业：%s", previewJob)
}

func profileFromProfession(prof catalog.Profession) (appearanceProfile, error) {
	parts := strings.Split(strings.ToLower(strings.ReplaceAll(prof.Path, "\\", "/")), "/")
	if len(parts) != 3 || parts[0] != "character" || parts[1] == "" {
		return appearanceProfile{}, fmt.Errorf("职业目录路径无效：%s", prof.Path)
	}
	family := "avatar"
	if strings.HasPrefix(parts[2], "at") {
		family = "at_avatar"
	}
	defaults := append([]int32(nil), prof.DefaultAppearance...)
	defaults = append(defaults, nativeAppearanceDefaults[prof.ID]...)
	profile := appearanceProfile{Job: parts[1], Family: family, Defaults: defaults, AnimationJob: strings.Trim(prof.Job, "[] ")}
	if parts[2] == "dsswordman.chr" {
		profile.MotionDir = "dsanimation"
	}
	return profile, nil
}

// 黑暗武士和缔造者共用基础职业的资源目录，但物品定义里有独立外观段。
// 仅为本次搭配建立小映射，避免覆盖普通男鬼剑士、女魔法师的缓存。
func appearanceMapForProfile(m *avatarMapFile, idx *ItemIndex, sourcePVF string, profile appearanceProfile, ids []uint32) (*avatarMapFile, error) {
	if profile.AnimationJob != "demonic swordman" && profile.AnimationJob != "creator mage" {
		return m, nil
	}
	arch, err := openGMArchive(sourcePVF)
	if err != nil {
		return nil, err
	}
	out := &avatarMapFile{Version: m.Version, Items: make(map[string]avatarMapEntry, len(ids))}
	for _, id := range ids {
		e, ok := m.lookup(id)
		if !ok {
			return nil, fmt.Errorf("时装 %d 缺少外观定义", id)
		}
		item, ok := idx.Get(id)
		if !ok {
			return nil, fmt.Errorf("时装 %d 不在物品目录中", id)
		}
		text, err := arch.ReadText(item.Path)
		if err != nil {
			return nil, err
		}
		if info, err := parseEquAppearance(text, profile.AnimationJob, id); err == nil {
			e.A, e.B = info.A, info.B
			e.Transparent, e.NoAppearance = info.Transparent, info.NoAppearance
			e.AuraEffects, e.AuraPositions, e.EffectSet, e.Motions = info.AuraEffects, info.AuraPositions, info.EffectSet, info.Motions
			e.Expanded, e.HiddenParts, e.HiddenLayers = info.Expanded, info.HiddenParts, info.HiddenLayers
			e.Layers = nil
			for _, layer := range info.Layers {
				e.Layers = append(e.Layers, [2]any{float64(layer.Z), layer.Layer})
			}
		}
		out.Items[idKey(id)] = e
	}
	return out, nil
}

// 当前 115 客户端 sub_145CDB1D0 的基础装扮分支（已逐字节核对 DFO.exe）。
// characterinfo.etc 仅列出职业 0～10；后续职业的基础时装由客户端直接指定。
// 这里只保留时装，不包含武器或守护者盾牌；实际部位及图层仍从 PVF 读取。
var nativeAppearanceDefaults = map[byte][]int32{
	11: {112560000, 112500000, 112510000, 112540000, 112520000, 112580001},
	12: {113560000, 113500000, 113510000, 113540000, 113520000, 113580000},
	13: {114560000, 114500000, 114510000, 114540000, 114580091},
	14: {115560000, 115500000, 115510000, 115540000, 115580000},
	15: {116560000, 116500000, 116510000, 116540000, 116530000, 116570000, 116580000},
	16: {117560000, 117500000, 117510000, 117540000, 117550000, 117580000},
}

func isDefaultAppearanceItem(idx *ItemIndex, id uint32) bool {
	if item, ok := idx.Get(id); ok && strings.HasSuffix(strings.ToLower(item.Path), "_default.equ") {
		return true
	}
	for _, ids := range nativeAppearanceDefaults {
		for _, nativeID := range ids {
			if uint32(nativeID) == id {
				return true
			}
		}
	}
	return false
}

func (s *server) defaultAppearanceItems(profile appearanceProfile) []uint32 {
	byPart := map[string]uint32{}
	// 有默认索引时遵守其中的空部位，不能再按文件名补出未声明的帽子等。
	if len(profile.Defaults) == 0 {
		for _, item := range s.index.items {
			if !strings.HasSuffix(strings.ToLower(item.Path), "_default.equ") {
				continue
			}
			e, ok := s.avatarMap.lookup(item.ID)
			if !ok || e.Job != profile.Job || e.Family != profile.Family {
				continue
			}
			if old := byPart[e.Part]; old == 0 || item.ID < old {
				byPart[e.Part] = item.ID
			}
		}
	}
	// 旧职业读取 characterinfo.etc，新职业补齐当前客户端的原生默认索引。
	for _, id := range profile.Defaults {
		if id <= 0 {
			continue
		}
		e, ok := s.avatarMap.lookup(uint32(id))
		if ok && e.Job == profile.Job && e.Family == profile.Family {
			byPart[e.Part] = uint32(id)
		}
	}
	ids := make([]uint32, 0, len(byPart))
	for _, id := range byPart {
		ids = append(ids, id)
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	return ids
}

// frameToPNG 从 NPK 解出某一帧，返回 base64 PNG 与尺寸。
// 尺寸从解出来的图里读：IMG 索引表里没有可靠的宽高（各版本字段排布不同）。
func frameToPNG(c *npkicon.Cache, sprite string, frameIndex, palette int, colors ...*[4]int) (string, int, int, int, int, error) {
	b, dx, dy, err := c.PNGWithPalette(sprite, frameIndex, palette)
	if err != nil {
		return "", 0, 0, 0, 0, err
	}
	im, err := png.Decode(bytes.NewReader(b))
	if err != nil {
		return "", 0, 0, 0, 0, err
	}
	bd := im.Bounds()
	if len(colors) > 0 && colors[0] != nil {
		v := *colors[0]
		tinted := image.NewNRGBA(bd)
		for y := bd.Min.Y; y < bd.Max.Y; y++ {
			for x := bd.Min.X; x < bd.Max.X; x++ {
				pixel := color.NRGBAModel.Convert(im.At(x, y)).(color.NRGBA)
				pixel.R = uint8(int(pixel.R) * max(0, min(255, v[0])) / 255)
				pixel.G = uint8(int(pixel.G) * max(0, min(255, v[1])) / 255)
				pixel.B = uint8(int(pixel.B) * max(0, min(255, v[2])) / 255)
				pixel.A = uint8(int(pixel.A) * max(0, min(255, v[3])) / 255)
				tinted.SetNRGBA(x, y, pixel)
			}
		}
		im = tinted
		var output bytes.Buffer
		if err := png.Encode(&output, im); err != nil {
			return "", 0, 0, 0, 0, err
		}
		b = output.Bytes()
	}
	visible := false
	for y := bd.Min.Y; y < bd.Max.Y && !visible; y++ {
		for x := bd.Min.X; x < bd.Max.X; x++ {
			if _, _, _, alpha := im.At(x, y).RGBA(); alpha != 0 {
				visible = true
				break
			}
		}
	}
	if !visible {
		return base64.StdEncoding.EncodeToString(b), 0, 0, dx, dy, nil
	}
	return base64.StdEncoding.EncodeToString(b), bd.Dx(), bd.Dy(), dx, dy, nil
}

// compositeStep 把第 t 个时间步的所有层合成到一张图上（诊断/后端出图都用它）。
func compositeStep(res *appearanceResult, t int) image.Image {
	img := image.NewNRGBA(image.Rect(0, 0, res.Width, res.Height))
	for _, l := range res.Layers {
		if len(l.Frames) == 0 {
			continue
		}
		f := l.Frames[t%len(l.Frames)]
		raw, err := base64.StdEncoding.DecodeString(f.PNG)
		if err != nil {
			continue
		}
		src, err := png.Decode(bytes.NewReader(raw))
		if err != nil {
			continue
		}
		dst := image.Rect(f.X+res.OriginX, f.Y+res.OriginY, f.X+res.OriginX+f.W, f.Y+res.OriginY+f.H)
		if strings.Contains(f.Effect, "LINEARDODGE") {
			for y := dst.Min.Y; y < dst.Max.Y; y++ {
				for x := dst.Min.X; x < dst.Max.X; x++ {
					if !image.Pt(x, y).In(img.Bounds()) {
						continue
					}
					r, g, b, a := src.At(x-dst.Min.X+src.Bounds().Min.X, y-dst.Min.Y+src.Bounds().Min.Y).RGBA()
					dr, dg, db, da := img.At(x, y).RGBA()
					img.Set(x, y, color.RGBA64{R: uint16(min(65535, r+dr)), G: uint16(min(65535, g+dg)), B: uint16(min(65535, b+db)), A: uint16(min(65535, a+da))})
				}
			}
		} else {
			draw.Draw(img, dst, src, src.Bounds().Min, draw.Over)
		}
	}
	return img
}

// probeAppearance 组织一次外观、合成出图并写盘（诊断用，不连数据库）。
// 用途：端到端验证"物品 → 贴图 → 层序 → 坐标 → 合成"这条链。
func probeAppearance(p paths, clientPVF, sourcePVF, job, itemList, outDir, action string) error {
	icons := npkicon.NewCache(filepath.Join(filepath.Dir(p.clientPVF), "ImagePacks2"))
	cachePath := filepath.Join(filepath.Dir(p.itemText), "appearance.anim.json")
	anims := loadAnimCache(cachePath)

	ids := []uint32{}
	for _, part := range strings.Split(itemList, ",") {
		part = strings.TrimSpace(part)
		if part == "" {
			continue
		}
		v, err := strconv.ParseUint(part, 10, 32)
		if err != nil {
			return fmt.Errorf("物品 ID 不是数字：%s", part)
		}
		ids = append(ids, uint32(v))
	}
	var res *appearanceResult
	var err error
	// 默认复用工作室实际使用的离线映射与合成入口，避免诊断和运行逻辑分叉。
	m, mapErr := loadCurrentAvatarMap(p)
	if mapErr != nil {
		return mapErr
	}
	if m != nil {
		idx, _, loadErr := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
		if loadErr != nil {
			return loadErr
		}
		family := "avatar"
		if strings.HasPrefix(strings.Trim(job, "[] "), "at ") {
			family = "at_avatar"
		}
		profile := appearanceProfile{Job: normalizeJob(job), Family: family, AnimationJob: strings.Trim(job, "[] ")}
		switch profile.AnimationJob {
		case "demonic swordman":
			profile.Job, profile.MotionDir = "swordman", "dsanimation"
		case "creator mage":
			profile.Job = "mage"
		}
		m, err = appearanceMapForProfile(m, idx, sourcePVF, profile, ids)
		if err != nil {
			return err
		}
		res, err = buildAppearanceFromMap(m, icons, anims, sourcePVF, profile, ids, action)
	} else {
		if clientPVF == "" {
			clientPVF = p.clientPVF
		}
		idx, _, loadErr := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
		if loadErr != nil {
			return loadErr
		}
		arch, loadErr := openGMArchive(clientPVF)
		if loadErr != nil {
			return loadErr
		}
		res, err = buildAppearance(arch, idx, icons, anims, sourcePVF, job, ids, action)
	}
	if err != nil {
		return err
	}
	if err := anims.save(cachePath); err != nil {
		fmt.Fprintf(os.Stderr, "警告：动画缓存写入失败：%v\n", err)
	}
	if err := os.MkdirAll(outDir, 0o755); err != nil {
		return err
	}
	steps := totalSteps2(res)
	fmt.Printf("职业 %s，动作 %s：%d 层，%d 个时间步，画布 %dx%d（原点 %d,%d）\n",
		res.Job, action, len(res.Layers), steps, res.Width, res.Height, res.OriginX, res.OriginY)
	for _, l := range res.Layers {
		fmt.Printf("  层 %-8s z=%-6d 帧=%-3d 调色板=%d 贴图 %s\n", l.Part, l.Z, len(l.Frames), l.Palette, l.Sprite)
	}
	if res.Note != "" {
		fmt.Printf("  备注：%s\n", res.Note)
	}
	for _, s := range res.Skipped {
		fmt.Printf("  跳过：%s\n", s)
	}
	for t := 0; t < steps; t++ {
		img := compositeStep(res, t)
		f, err := os.Create(filepath.Join(outDir, fmt.Sprintf("appear_%02d.png", t)))
		if err != nil {
			return err
		}
		if err := png.Encode(f, img); err != nil {
			f.Close()
			return err
		}
		f.Close()
	}
	b, _ := json.MarshalIndent(res, "", "  ")
	jsonPath := filepath.Join(outDir, "appearance.json")
	if err := os.WriteFile(jsonPath, b, 0o644); err != nil {
		return err
	}
	fmt.Printf("  合成 %d 张图 + 图层数据 → %s\n", steps, outDir)
	return nil
}

// totalSteps2 取所有层的最大帧数（各层帧数不同，按各自长度循环）。
func totalSteps2(res *appearanceResult) int {
	n := 1
	for _, l := range res.Layers {
		if len(l.Frames) > n {
			n = len(l.Frames)
		}
	}
	return n
}

type appearanceFrame struct {
	X      int    `json:"x"`
	Y      int    `json:"y"`
	Delay  int    `json:"delay"`
	PNG    string `json:"png"` // base64；前端按 frame 顺序播放
	W      int    `json:"w"`
	H      int    `json:"h"`
	Effect string `json:"effect,omitempty"`
}

// appearanceLayerOut 是输出给前端的一层。
type appearanceLayerOut struct {
	Part    string            `json:"part"`
	Layer   string            `json:"layer"`
	Sprite  string            `json:"sprite"`
	Z       int               `json:"z"`
	Frames  []appearanceFrame `json:"frames"`
	Palette int               `json:"palette,omitempty"`
	StartMS int               `json:"start_ms,omitempty"`
	CycleMS int               `json:"cycle_ms,omitempty"`
}

// appearanceResult 是一次外观拼合的结果。
type appearanceResult struct {
	Job     string               `json:"job"`
	Layers  []appearanceLayerOut `json:"layers"`
	Width   int                  `json:"width"` // 画布尺寸（已把负坐标平移成正）
	Height  int                  `json:"height"`
	OriginX int                  `json:"origin_x"` // 角色原点在画布里的位置
	OriginY int                  `json:"origin_y"`
	Note    string               `json:"note,omitempty"`
	Skipped []string             `json:"skipped,omitempty"` // 被跳过的层及原因，便于排查
}

// buildAppearance 将直接读取的定义交给同一个合成入口，避免诊断路径遗漏特殊皮肤。
func buildAppearance(arch interface {
	ReadText(string) (string, error)
}, idx *ItemIndex, icons *npkicon.Cache, anims *animCache, sourcePVF, job string, itemIDs []uint32, action string) (*appearanceResult, error) {
	profile := appearanceProfile{Job: normalizeJob(job), Family: "avatar", AnimationJob: strings.Trim(job, "[] ")}
	if strings.HasPrefix(strings.Trim(job, "[] "), "at ") {
		profile.Family = "at_avatar"
	}
	switch strings.Trim(job, "[] ") {
	case "demonic swordman":
		profile.Job, profile.MotionDir = "swordman", "dsanimation"
	case "creator mage":
		profile.Job = "mage"
	}
	m := &avatarMapFile{Version: 7, Items: make(map[string]avatarMapEntry, len(itemIDs))}
	for _, id := range itemIDs {
		item, ok := idx.Get(id)
		if !ok || item.Path == "" {
			return nil, fmt.Errorf("物品 %d 缺少外观定义路径", id)
		}
		text, err := arch.ReadText(item.Path)
		if err != nil {
			return nil, err
		}
		info, err := parseEquAppearance(text, job, id)
		if err != nil {
			return nil, err
		}
		family := "avatar"
		if strings.Contains(strings.ToLower(item.Path), "/at_avatar/") {
			family = "at_avatar"
		}
		e := avatarMapEntry{
			Part: info.Part, Job: profile.Job, Family: family, A: info.A, B: info.B,
			Expanded: info.Expanded, HiddenParts: info.HiddenParts, HiddenLayers: info.HiddenLayers,
			Transparent: info.Transparent, NoAppearance: info.NoAppearance,
			AuraEffects: info.AuraEffects, AuraPositions: info.AuraPositions, EffectSet: info.EffectSet, Motions: info.Motions,
			Universal: (info.Part == "aurora" || info.Part == "weapon" && info.Transparent) && (len(item.Jobs) == 0 || containsJob(item.Jobs, "[all]")),
		}
		for _, layer := range info.Layers {
			e.Layers = append(e.Layers, [2]any{layer.Z, layer.Layer})
		}
		m.Items[idKey(id)] = e
	}
	return buildAppearanceFromMap(m, icons, anims, sourcePVF, profile, itemIDs, action)
}
