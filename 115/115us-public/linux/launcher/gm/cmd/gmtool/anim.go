// 本文件负责"时装工作室"的动画元数据：从中文客户端抓 .ani、解析、缓存。
//
// 动画直接从所选客户端 PVF 读取，按需缓存，不依赖外部工具或本地 HTTP 服务。
//
// .ani 实测格式（例如 equipment/character/swordman/avatar/hair/hair_a/stay.ani）：
//
//	#PVF_File
//	[FRAME MAX]
//		6
//	[IMAGE PATH]
//		`Character/Swordman/Equipment/Avatar/hair/sm_hair%02d%02da.img`
//	[/IMAGE PATH]
//	[FRAME000]
//	[IMAGE EX]
//		0	90          ← 子图 0、第 90 帧
//	[IMAGE POS]
//		-248	-379       ← 相对角色原点的绘制坐标
//	[DELAY]
//		120             ← 该帧停留毫秒
package main

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

// animFrame 是动画里的一帧。
type animFrame struct {
	Sub    int     `json:"s"` // 子图序号（[IMAGE EX] 第一个数）
	Index  int     `json:"i"` // 图内帧号（[IMAGE EX] 第二个数）
	X      int     `json:"x"`
	Y      int     `json:"y"`
	Delay  int     `json:"d"` // 毫秒
	Color  *[4]int `json:"color,omitempty"`
	Effect string  `json:"effect,omitempty"`
}

// animClip 是一段动画。
type animClip struct {
	Template   string      `json:"t"` // 贴图模板，含 %02d / %04d 占位
	Frames     []animFrame `json:"f"`
	Templates  []string    `json:"templates,omitempty"`
	SourcePath string      `json:"source_path,omitempty"`
}

// animCache 是磁盘上的动画缓存。
type animCache struct {
	Source          string              `json:"source"`
	Built           string              `json:"built_at"`
	Clips           map[string]animClip `json:"clips"`             // 键：<职业>/<家族>/<部位>/<层>/<动作>
	Missing         map[string]bool     `json:"missing,omitempty"` // 源文件明确不存在的可选动作层。
	Version         int                 `json:"version"`
	weaponTemplates map[string]map[string]string
	auraSets        map[int]auraSet
}

var errAnimationAbsent = errors.New("源文件没有该动作层")

func loadAnimCache(path string) *animCache {
	c := &animCache{Clips: map[string]animClip{}}
	b, err := os.ReadFile(path)
	if err != nil {
		c.Version = 3
		return c
	}
	if err := json.Unmarshal(b, c); err != nil {
		fmt.Fprintf(os.Stderr, "警告：动画缓存 %s 损坏（%v），将重新抓取\n", path, err)
		return &animCache{Version: 3, Clips: map[string]animClip{}}
	}
	if c.Clips == nil {
		c.Clips = map[string]animClip{}
	}
	if c.Version < 2 {
		c.Clips, c.Missing, c.Version = map[string]animClip{}, nil, 2
	}
	if c.Version < 3 {
		// 重新解析旧的缺失记录，保留已成功读取的动画。
		c.Missing, c.Version = nil, 3
	}
	return c
}

func (c *animCache) save(path string) error {
	c.Built = time.Now().Format("2006-01-02T15:04:05-07:00")
	b, err := json.Marshal(c)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	return os.WriteFile(path, b, 0o644)
}

// intsIn 取一行里的所有整数，按出现顺序。
func intsIn(line string) []int {
	out := []int{}
	field := ""
	flush := func() {
		if field == "" {
			return
		}
		if v, err := strconv.Atoi(field); err == nil {
			out = append(out, v)
		}
		field = ""
	}
	for _, r := range line {
		if (r >= '0' && r <= '9') || (r == '-' && field == "") {
			field += string(r)
			continue
		}
		flush()
	}
	flush()
	return out
}

// parseANI 解析 .ani 文本。
//
// 只在 [FRAME###] 段内取 [IMAGE EX]/[IMAGE POS]/[DELAY]，
// 因为文件里还夹着 [DAMAGE BOX]/[ATTACK BOX]/效果引用等与绘制无关的段。
func parseANI(text string) (*animClip, error) {
	clip := &animClip{}
	section := ""
	inFrame := false
	cur := animFrame{Sub: -1}
	flush := func() {
		if inFrame {
			clip.Frames = append(clip.Frames, cur)
		}
		cur = animFrame{Sub: -1}
	}
	for _, raw := range strings.Split(text, "\n") {
		line := strings.TrimSpace(strings.TrimRight(raw, "\r"))
		if line == "" {
			continue
		}
		if strings.HasPrefix(line, "[") && strings.HasSuffix(line, "]") {
			section = line
			if strings.HasPrefix(line, "[FRAME") && line != "[FRAME MAX]" {
				flush()
				inFrame = true
			}
			continue
		}
		switch section {
		case "[FRAME MAX]":
			// 帧数不单独存：帧表长度就是它
		case "[IMAGE PATH]":
			values := strings.Split(line, "`")
			for i := 1; i < len(values); i += 2 {
				clip.Templates = append(clip.Templates, values[i])
			}
			if len(clip.Templates) > 0 {
				clip.Template = clip.Templates[0]
			}
		case "[IMAGE EX]":
			if n := intsIn(line); len(n) >= 2 {
				cur.Sub, cur.Index = n[0], n[1]
			}
		case "[IMAGE]":
			values := strings.Split(line, "`")
			if len(values) >= 3 && values[1] != "" {
				cur.Sub = len(clip.Templates)
				clip.Templates = append(clip.Templates, values[1])
				if clip.Template == "" {
					clip.Template = values[1]
				}
				if n := intsIn(values[2]); len(n) > 0 {
					cur.Index = n[0]
				}
			} else {
				cur.Sub = -1
			}
		case "[IMAGE POS]":
			if n := intsIn(line); len(n) >= 2 {
				cur.X, cur.Y = n[0], n[1]
			}
		case "[DELAY]":
			if n := intsIn(line); len(n) >= 1 {
				cur.Delay = n[0]
			}
		case "[RGBA]":
			if n := intsIn(line); len(n) >= 4 {
				cur.Color = &[4]int{n[0], n[1], n[2], n[3]}
			}
		case "[GRAPHIC EFFECT]":
			cur.Effect = strings.ToUpper(strings.Trim(line, "` \t"))
		}
	}
	flush()
	if clip.Template == "" {
		for _, f := range clip.Frames {
			if f.Sub >= 0 {
				return nil, fmt.Errorf("没有 [IMAGE PATH]")
			}
		}
	}
	if len(clip.Frames) == 0 {
		return nil, fmt.Errorf("没有帧")
	}
	return clip, nil
}

// fetchANIFile 直接读取客户端归档中的动画文本。
func fetchANIFile(sourcePath, path string) (string, string, error) {
	arch, err := openGMArchive(sourcePath)
	if err != nil {
		return "", path, err
	}
	// 部分原始物品写作 normal，但同目录动画实际命名为 nomal。
	// 原路径优先，只接受确实存在的同名拼写变体，不跨目录匹配。
	if _, ok := arch.FindFile(path); !ok && strings.HasSuffix(strings.ToLower(path), "_normal.ani") {
		candidate := path[:len(path)-len("_normal.ani")] + "_nomal.ani"
		if _, exists := arch.FindFile(candidate); exists {
			path = candidate
		}
	}
	text, err := arch.ReadText(path)
	if errors.Is(err, pvf.ErrFileNotFound) {
		return "", path, fmt.Errorf("%s：%w", path, errAnimationAbsent)
	}
	if err != nil {
		return "", path, err
	}
	if strings.TrimSpace(text) == "" {
		return "", path, fmt.Errorf("动画资源为空：%s", path)
	}
	return text, path, nil
}

// animCacheKey 生成缓存键。
func animCacheKey(job, family, part, layer, action string) string {
	return strings.Join([]string{job, family, part, layer, action}, "/")
}

// animPartDir 把"物品分类名"翻译成"动画目录名"。
//
// 两套命名不一样（实测中文客户端 PVF 里存在的动画目录只有 cap/neck/belt/…）：
//
//	物品 [equipment type] ：hat / breast / waist / coat / pants / shoes / hair / face
//	动画目录             ：cap / neck   / belt  / coat / pants / shoes / hair / face
//
// 一开始直接用分类名拼路径，结果只有 coat/pants/shoes/hair/face 能取到动画，
// hat/breast/waist 那 10 万件时装全部取不到。层名不用翻译：
// item 的 [layer variation] 本来就写的是 neck_a / cap_a。
func animPartDir(part string) string {
	switch part {
	case "hat":
		return "cap"
	case "breast":
		return "neck"
	case "waist":
		return "belt"
	}
	return part
}

// animPath 拼出 .ani 在中文 PVF 里的路径。
// family 取 "avatar"（新时装）或 "at_avatar"（旧时装）。
func animPath(job, family, part, layer, action string) string {
	dir := "equipment/character/" + job + "/" + family + "/" + animPartDir(part) + "/" + layer
	return dir + "/" + action + ".ani"
}

// bodyAnimPathFor 按职业资源族拼本体动画路径：avatar 用 animation，at_avatar 用 atanimation。
// 这两套的本体贴图与锚点都不同，混用会让试穿结果上下错位。
func bodyAnimPathFor(job, name, family string) string {
	dir := "animation"
	if family == "at_avatar" {
		dir = "atanimation"
	}
	return "character/" + job + "/" + dir + "/" + name + ".ani"
}

// bodyAnimPath 是本体（身体）动画的路径，与时装分开。
// 实测：character/<职业>/animation/<NN><后缀>_body.ani
func bodyAnimPath(job, name string) string {
	return "character/" + job + "/animation/" + name + ".ani"
}

// ensureClip 取一段动画：缓存命中直接返回，否则抓取并解析。
func (c *animCache) ensureClip(sourcePVF, job, family, part, layer, action, pvfPath string) (animClip, error) {
	key := animCacheKey(job, family, part, layer, action)
	if clip, ok := c.Clips[key]; ok {
		return clip, nil
	}
	if c.Missing[key] {
		return animClip{}, fmt.Errorf("%s：%w", pvfPath, errAnimationAbsent)
	}
	text, resolvedPath, err := fetchANIFile(sourcePVF, pvfPath)
	if err != nil {
		if errors.Is(err, errAnimationAbsent) {
			if c.Missing == nil {
				c.Missing = map[string]bool{}
			}
			c.Missing[key] = true
		}
		return animClip{}, err
	}
	clip, err := parseANI(text)
	if err != nil {
		return animClip{}, fmt.Errorf("%s：%w", pvfPath, err)
	}
	clip.SourcePath = resolvedPath
	c.Clips[key] = *clip
	return *clip, nil
}
