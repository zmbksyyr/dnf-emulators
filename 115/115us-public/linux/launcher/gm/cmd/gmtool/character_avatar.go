// 角色立绘：全部资源位置来自客户端 PVF，像素直接从 ImagePacks2 的 NPK 解出。
//
// 权威链路（本机中文 PVF 实测，不是按命名惯例猜的）：
//
//	list/character.lst                 职业 ID → character/<X>/<X>.chr
//	<职业>.chr [growtype 转职槽+1]      [awakening N] 的技能号
//	etc/ultimateskillcutscene.etc      [SKILL INDEX] 职业 转职槽 技能号 → [ANI FILE] (+[CUTSCENE INDEX])
//	etc/UltimateSkillAni/<X>.ani       [IMAGE PATH] 贴图 + [IMAGE EX] 子图与帧号 + [RGBA] 淡出
//	sprite/character/defaultfaces.img  头像，帧号 = 职业 ID（17 帧）
//
// 两处坑：
//
//	三觉技能号在 .chr 与 .etc 里不一致（弓手 Muse 是 66 对 68），所以三觉按 _neo 命名兜底；
//	立绘 IMG 在包里带 "(NN)" 分包前缀，由 npkicon 的 packedEntry 兜住，否则会全量扫描一万四千多个包。
package main

import (
	"context"
	"crypto/sha256"
	"dfolauncher/gm/internal/npkicon"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

// defaultFacesSprite 是职业头像贴图；帧号就是职业 ID。
const defaultFacesSprite = "sprite/character/defaultfaces.img"

// cutsceneKey 是 etc/ultimateskillcutscene.etc 的分组键（职业 + 转职槽）。
type cutsceneKey struct {
	profession  int
	advancement int
}

// cutsceneEntry 是一条觉醒过场动画记录。
type cutsceneEntry struct {
	Skill    int
	ANI      string // 已转小写的 PVF 路径
	Cutscene int    // [CUTSCENE INDEX]，缺省 1；一个技能多段过场时用于挑选
}

// awakeningSets 是 growtype → 觉醒阶段 → 技能号集合。
type awakeningSets map[int]map[int][]int

// characterArtData 是角色页展示用的职业头像与觉醒立绘。
type characterArtData struct {
	// Face 是职业头像的 data URL，资源缺失时为空串。
	Face string `json:"face"`
	// Portrait 是觉醒立绘的 data URL，未觉醒或资源缺失时为空串。
	Portrait string `json:"portrait"`
	// Source 是命中立绘的 PVF 动画路径，便于反馈时核对资源。
	Source string `json:"portrait_source"`
	// Awakening 是本次取图用的觉醒阶段（0=未觉醒）；角色列表接口不带该字段，前端只能从这里读。
	Awakening int `json:"awakening"`
}

// characterArt 按存档里的职业、转职与觉醒阶段取头像与立绘。
// 任何一步取不到都只是降级为占位，不能影响装备列表。
func (s *server) characterArt(ctx context.Context, account, character int64) characterArtData {
	role, err := s.gmRole(ctx, account, character)
	if err != nil {
		return characterArtData{}
	}
	var fields struct {
		Advancement byte `json:"advancement"`
		Awakening   byte `json:"awakening"`
	}
	if err = json.Unmarshal(role.State, &fields); err != nil {
		return characterArtData{}
	}
	return s.characterArtFor(int(role.Profession), int(fields.Advancement), int(fields.Awakening))
}

// characterArtFor 按职业、转职槽与觉醒阶段取头像与立绘（供接口与诊断共用）。
func (s *server) characterArtFor(profession, advancement, stage int) characterArtData {
	out := characterArtData{Awakening: stage}
	if profession < 0 {
		return out
	}
	if png := s.portraitPNG(defaultFacesSprite, profession); len(png) > 0 {
		out.Face = "data:image/png;base64," + base64.StdEncoding.EncodeToString(png)
	}
	ref, ok := s.resolvePortrait(cutsceneKey{profession: profession, advancement: advancement}, stage)
	if !ok {
		return out
	}
	if png := s.portraitPNG(ref.Sprite, ref.Frame); len(png) > 0 {
		out.Portrait = "data:image/png;base64," + base64.StdEncoding.EncodeToString(png)
		out.Source = ref.ANI
	}
	return out
}

// portraitRef 是一次立绘解析的结果：贴图、帧号与命中的过场动画。
type portraitRef struct {
	Sprite string
	Frame  int
	ANI    string
}

// resolvePortrait 走 PVF 链路定位觉醒立绘帧；未觉醒与解析失败都只返回 false。
func (s *server) resolvePortrait(key cutsceneKey, stage int) (portraitRef, bool) {
	if stage < 1 || stage > 3 || !s.artReady() {
		return portraitRef{}, false
	}
	arch, err := openGMArchive(s.paths.clientPVF)
	if err != nil {
		return portraitRef{}, false
	}
	ani, ok := s.cutsceneANI(arch, key, stage)
	if !ok {
		return portraitRef{}, false
	}
	sprite, frame, ok := s.cutsceneFrame(ani)
	if !ok {
		return portraitRef{}, false
	}
	return portraitRef{Sprite: sprite, Frame: frame, ANI: ani}, true
}

// artReady 判断当前客户端资源可用（PVF 与 ImagePacks2 都取自同一个客户端目录）。
func (s *server) artReady() bool {
	s.ensureIconStore()
	return s.icons != nil && s.icons.cache != nil && s.paths.clientPVF != ""
}

// portraitPNG 取一帧贴图的 PNG：先读落盘缓存，再解 NPK，最后回写缓存。
// 缓存目录按客户端资源指纹分目录，换客户端自动失效。
func (s *server) portraitPNG(sprite string, frame int) []byte {
	if !s.artReady() {
		return nil
	}
	cacheFile := filepath.Join(iconCacheDir(s.paths), portraitCacheName(sprite, frame))
	if raw, err := os.ReadFile(cacheFile); err == nil && len(raw) > 0 {
		return raw
	}
	raw, err := s.icons.cache.PNG(sprite, frame)
	if err != nil {
		return nil
	}
	if err := os.MkdirAll(filepath.Dir(cacheFile), 0o755); err == nil {
		_ = os.WriteFile(cacheFile, raw, 0o644)
	}
	return raw
}

// portraitCacheName 用贴图路径与帧号命名，避免与按物品 ID 命名的图标缓存撞名。
func portraitCacheName(sprite string, frame int) string {
	sum := sha256.Sum256([]byte(npkicon.Normalize(sprite)))
	return "portrait-" + hex.EncodeToString(sum[:8]) + "-" + strconv.Itoa(frame) + ".png"
}

// cutsceneANI 选出某职业某转职在指定觉醒阶段的过场动画路径。
func (s *server) cutsceneANI(a *pvf.Archive, key cutsceneKey, stage int) (string, bool) {
	index := s.cutsceneTable(a)
	entries := index[key]
	if len(entries) == 0 && key.advancement > 0 {
		// 单一转职的职业（黑暗武士、缔造者）在表里按转职槽 0 登记。
		entries = index[cutsceneKey{profession: key.profession, advancement: 0}]
	}
	if len(entries) == 0 {
		return "", false
	}

	wantNeo := stage >= 3
	pool := make([]cutsceneEntry, 0, len(entries))
	for _, e := range entries {
		if strings.Contains(filepath.Base(e.ANI), "neo") == wantNeo {
			pool = append(pool, e)
		}
	}
	if len(pool) == 0 {
		pool = entries
	}
	// 一、二觉以 .chr 的 [awakening N] 技能号为准；三觉两处编号不一致，只保留命名判断。
	if skills := s.awakeningSkillTable(a)[key.profession][key.advancement+1][stage]; len(skills) > 0 {
		matched := make([]cutsceneEntry, 0, len(pool))
		for _, e := range pool {
			for _, id := range skills {
				if e.Skill == id {
					matched = append(matched, e)
					break
				}
			}
		}
		if len(matched) > 0 {
			pool = matched
		}
	}

	best := 0
	for i, e := range pool {
		if e.Cutscene < pool[best].Cutscene {
			best = i
		}
	}
	return pool[best].ANI, true
}

// cutsceneFrame 解析 .ani，挑出完全不透明且构图最大的一帧作为立绘。
// 过场末尾的帧带 [RGBA] 淡出，直接取最后一帧会得到半透明的图。
func (s *server) cutsceneFrame(aniPath string) (string, int, bool) {
	arch, err := openGMArchive(s.paths.clientPVF)
	if err != nil {
		return "", 0, false
	}
	text, err := arch.ReadText(aniPath)
	if err != nil {
		return "", 0, false
	}
	clip, err := parseANI(text)
	if err != nil || len(clip.Templates) == 0 {
		return "", 0, false
	}
	metas := map[string][]npkicon.FrameMeta{}
	bestSprite, bestFrame, bestArea := "", -1, 0
	for _, f := range clip.Frames {
		if f.Sub < 0 || f.Sub >= len(clip.Templates) || f.Index < 0 {
			continue
		}
		if f.Color != nil && f.Color[3] < 255 {
			continue
		}
		sprite := npkicon.Normalize(clip.Templates[f.Sub])
		list, loaded := metas[sprite]
		if !loaded {
			got, metaErr := s.icons.cache.Frames(sprite)
			if metaErr != nil {
				continue
			}
			list, metas[sprite] = got, got
		}
		if f.Index >= len(list) {
			continue
		}
		area := list[f.Index].Width * list[f.Index].Height
		if area <= bestArea {
			continue
		}
		bestSprite, bestFrame, bestArea = sprite, f.Index, area
	}
	if bestFrame < 0 || bestArea <= 1 {
		return "", 0, false
	}
	return bestSprite, bestFrame, true
}

// cutsceneTable 读取并缓存 etc/ultimateskillcutscene.etc 的技能 → 过场动画表。
func (s *server) cutsceneTable(a *pvf.Archive) map[cutsceneKey][]cutsceneEntry {
	s.artMu.Lock()
	defer s.artMu.Unlock()
	if s.cutscenes == nil {
		table := map[cutsceneKey][]cutsceneEntry{}
		if text, err := a.ReadText("etc/ultimateskillcutscene.etc"); err == nil {
			table = parseUltimateCutscenes(text)
		}
		s.cutscenes = table
	}
	return s.cutscenes
}

// awakeningSkillTable 读取并缓存各职业 .chr 里的觉醒技能号。
func (s *server) awakeningSkillTable(a *pvf.Archive) map[int]awakeningSets {
	s.artMu.Lock()
	defer s.artMu.Unlock()
	if s.awakenings == nil {
		table := map[int]awakeningSets{}
		for profession, path := range s.professionFiles(a) {
			text, err := a.ReadText(path)
			if err != nil {
				continue
			}
			table[profession] = parseAwakeningSkills(text)
		}
		s.awakenings = table
	}
	return s.awakenings
}

// professionFiles 读取并缓存 list/character.lst 的职业 → .chr 路径。
func (s *server) professionFiles(a *pvf.Archive) map[int]string {
	if s.professionChr != nil {
		return s.professionChr
	}
	files := map[int]string{}
	if tokens, err := a.Tokens("list/character.lst"); err == nil {
		for i := 0; i+1 < len(tokens); i += 2 {
			if tokens[i].Type != 0 || tokens[i+1].Type != 6 {
				continue
			}
			files[int(tokens[i].Value)] = npkicon.Normalize(tokens[i+1].Text)
		}
	}
	s.professionChr = files
	return files
}

// parseUltimateCutscenes 解析 etc/ultimateskillcutscene.etc 的 [SKILL INDEX] 块。
func parseUltimateCutscenes(text string) map[cutsceneKey][]cutsceneEntry {
	out := map[cutsceneKey][]cutsceneEntry{}
	lines := strings.Split(text, "\n")
	for i := 0; i < len(lines); i++ {
		if strings.TrimSpace(lines[i]) != "[SKILL INDEX]" {
			continue
		}
		f := intsIn(nextScriptValue(lines, i+1))
		if len(f) < 3 {
			continue
		}
		entry := cutsceneEntry{Skill: f[2], Cutscene: 1}
	blocks:
		for j := i + 1; j < len(lines); j++ {
			switch strings.TrimSpace(lines[j]) {
			case "[SKILL INDEX]":
				break blocks
			case "[ANI FILE]":
				if path := scriptQuoted(nextScriptValue(lines, j+1)); path != "" {
					entry.ANI = npkicon.Normalize(path)
				}
			case "[CUTSCENE INDEX]":
				if n := intsIn(nextScriptValue(lines, j+1)); len(n) > 0 {
					entry.Cutscene = n[0]
				}
			}
		}
		if entry.ANI == "" {
			continue
		}
		key := cutsceneKey{profession: f[0], advancement: f[1]}
		out[key] = append(out[key], entry)
	}
	return out
}

// parseAwakeningSkills 解析 .chr 里每个 growtype 的 [awakening N] 技能号。
//
//	[growtype 2]
//	[awakening 1]
//	[awakening skill]
//		56 1 57 1        ← 技能号与标志成对出现
//	[/awakening skill]
func parseAwakeningSkills(text string) awakeningSets {
	out := awakeningSets{}
	lines := strings.Split(text, "\n")
	grow, stage := 0, 0
	for i := 0; i < len(lines); i++ {
		line := strings.TrimSpace(lines[i])
		if !strings.HasPrefix(line, "[") || !strings.HasSuffix(line, "]") {
			continue
		}
		name := line[1 : len(line)-1]
		switch {
		case strings.HasPrefix(name, "growtype "):
			n, err := strconv.Atoi(strings.TrimSpace(name[len("growtype "):]))
			if err != nil {
				n = 0
			}
			grow, stage = n, 0
		case name == "awakening skill" && grow > 0 && stage > 0:
			pairs := intsIn(nextScriptValue(lines, i+1))
			sets := out[grow]
			if sets == nil {
				sets = map[int][]int{}
				out[grow] = sets
			}
			for k := 0; k+1 < len(pairs); k += 2 {
				sets[stage] = append(sets[stage], pairs[k])
			}
		default:
			if strings.HasPrefix(name, "awakening ") {
				n, err := strconv.Atoi(strings.TrimSpace(name[len("awakening "):]))
				stage = 0
				if err == nil {
					stage = n
				}
			}
		}
	}
	return out
}

// nextScriptValue 取段落标题之后第一行非空、且不是标签的内容。
func nextScriptValue(lines []string, from int) string {
	for i := from; i < len(lines); i++ {
		line := strings.TrimSpace(lines[i])
		if line == "" || strings.HasPrefix(line, "[") {
			continue
		}
		return line
	}
	return ""
}

// scriptQuoted 取反引号包裹的资源路径。
func scriptQuoted(line string) string {
	a := strings.IndexByte(line, '`')
	if a < 0 {
		return ""
	}
	b := strings.IndexByte(line[a+1:], '`')
	if b < 0 {
		return ""
	}
	return strings.TrimSpace(line[a+1 : a+1+b])
}

// probePortraits 诊断：逐职业打印头像与各级觉醒立绘的解析结果并落盘，用于人工核对资源链路。
func probePortraits(p paths, clientPVF, outDir string) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	s := &server{paths: p}
	s.paths.clientPVF = clientPVF
	if !s.artReady() {
		return fmt.Errorf("客户端资源不可用：%s", clientPVF)
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	if outDir != "" {
		if err = os.MkdirAll(outDir, 0o755); err != nil {
			return err
		}
	}
	files := s.professionFiles(arch)
	for profession := range files {
		fmt.Printf("== 职业 %d（%s）==\n", profession, files[profession])
		face := s.portraitPNG(defaultFacesSprite, profession)
		fmt.Printf("  头像：%d 字节\n", len(face))
		if outDir != "" && len(face) > 0 {
			_ = os.WriteFile(filepath.Join(outDir, fmt.Sprintf("face_%02d.png", profession)), face, 0o644)
		}
		for advancement := 0; advancement < 6; advancement++ {
			for stage := 1; stage <= 3; stage++ {
				key := cutsceneKey{profession: profession, advancement: advancement}
				ref, ok := s.resolvePortrait(key, stage)
				if !ok {
					fmt.Printf("  转职槽 %d 阶段 %d：未找到立绘\n", advancement, stage)
					continue
				}
				png := s.portraitPNG(ref.Sprite, ref.Frame)
				fmt.Printf("  转职槽 %d 阶段 %d：%s 第 %d 帧 → %s（%d 字节）\n",
					advancement, stage, ref.ANI, ref.Frame, ref.Sprite, len(png))
				if outDir != "" && len(png) > 0 {
					name := fmt.Sprintf("portrait_%02d_%d_%d.png", profession, advancement, stage)
					_ = os.WriteFile(filepath.Join(outDir, name), png, 0o644)
				}
			}
		}
	}
	return nil
}
