package modkit

// 客户端启用旗子的读与写（layers.client.enable）。
//
// MOD 页那一列开关要的必须是**真开关**（业主 2026-10-11），而真开关只有一种定义：
// 写那个 mod 的插件本来就在读的那份文件里的那个键。所以这里没有启动器自己的状态 ——
// 旗子在哪儿、叫什么、翻完要不要重启游戏，全部来自 mod 声明的 enable 段；
// 现场没有那份文件就照实拒绝（那是"插件还没生成它"，不是启动器能替他造的）。
//
// 两种写法都是**逐字节最小改动**：JSON 只替换那一个顶层值的字节，ini 只替换等号后那一位数字，
// 其余字节原样保留。整份重新序列化会把玩家手改过的规则文件按字母序重排 ——
// 那等于"我只是想停用一下"却看不见地破坏了别人的文件。
// 落盘一律 tmp + rename 原子写：插件按 mtime/大小/内容哈希决定要不要重载，
// 半截文件恰好撞上那一次，后果是这次改写被永久静默忽略。

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
)

// ClientFlagPath 把声明里的相对路径换算成客户端根下的绝对路径。
func ClientFlagPath(clientDir string, spec *ClientEnableSpec) (string, error) {
	if spec == nil {
		return "", fmt.Errorf("这个 mod 没有声明客户端启用旗子")
	}
	if err := spec.Validate(); err != nil {
		return "", err
	}
	if strings.TrimSpace(clientDir) == "" {
		return "", fmt.Errorf("没有客户端目录，客户端旗子无处可写")
	}
	return filepath.Join(clientDir, filepath.FromSlash(spec.Path)), nil
}

// GetClientFlag 读现场旗子的当前值。
//
// 文件不存在 = 插件还没生成它 ⇒ 报错，不返回一个猜的默认值：
// 把"读不到"显示成"已停用"，玩家会以为自己关掉了那个根本没装载过的东西。
func GetClientFlag(clientDir string, spec *ClientEnableSpec) (bool, error) {
	full, err := ClientFlagPath(clientDir, spec)
	if err != nil {
		return false, err
	}
	raw, err := os.ReadFile(full)
	if err != nil {
		if os.IsNotExist(err) {
			return false, fmt.Errorf("还没有 %s（插件第一次运行时才生成它）", filepath.ToSlash(spec.Path))
		}
		return false, err
	}
	switch spec.Kind {
	case EnableJSONBool:
		return readJSONTopBool(raw, spec.Field)
	case EnableINIZero:
		return readINIBool(raw, spec.Field)
	}
	return false, fmt.Errorf("未知的旗子写法 %q", spec.Kind)
}

// SetClientFlag 写旗子；changed=false 表示现场已经是那个值（一个字节都不写）。
//
// 拒绝改写的情形都留得下原文件：解析不动、键不存在、值不是 0/1、改完的字节读不回来。
// 这时候照实报错比"写下去让插件自己去判配置不可用"好 —— 玩家点的是开关，不是格式化。
func SetClientFlag(clientDir string, spec *ClientEnableSpec, enabled bool) (bool, error) {
	full, err := ClientFlagPath(clientDir, spec)
	if err != nil {
		return false, err
	}
	raw, err := os.ReadFile(full)
	if err != nil {
		if os.IsNotExist(err) {
			return false, fmt.Errorf("还没有 %s：这个 mod 的插件第一次运行时才会生成那份旗子文件，"+
				"先启动一次游戏再回来翻开关", filepath.ToSlash(spec.Path))
		}
		return false, err
	}
	var next []byte
	switch spec.Kind {
	case EnableJSONBool:
		next, err = setJSONTopBool(raw, spec.Field, enabled)
	case EnableINIZero:
		next, err = setINIBool(raw, spec.Field, enabled)
	default:
		return false, fmt.Errorf("未知的旗子写法 %q", spec.Kind)
	}
	if err != nil {
		return false, fmt.Errorf("%s：%w", filepath.ToSlash(spec.Path), err)
	}
	if bytes.Equal(next, raw) {
		return false, nil
	}
	if err := writeFileAtomic(full, func(w io.Writer) error {
		_, err := w.Write(next)
		return err
	}); err != nil {
		return false, err
	}
	return true, nil
}

// SyncFlagEntryHash 把注册表里"落位到这个旗子文件"的那条记录的 InstalledSHA256 更新成现场新内容。
//
// 为什么必须跟着改：哈希对不上时引擎把它判成"现场被人改过"，后果有三处 ——
// 卸载被逐字节比对拒掉、状态页报"不符"、重装被 file.add 的"不允许覆盖"卡住。
// 而这个键本来就是启动器**受 mod 自己的 enable 声明授权**代玩家改的，
// 登记的口径是"我最后一次落位/改写的就是这个内容"，所以登记必须跟上。
//
// 返回 synced：这个旗子文件到底是不是包内落位件。false 不是错误 ——
// 多数插件自己生成的旗子文件（规则文件、各种 ini）根本不在注册表里，那种情况什么都不用做。
func SyncFlagEntryHash(clientDir, modID string, spec *ClientEnableSpec) (bool, error) {
	full, err := ClientFlagPath(clientDir, spec)
	if err != nil {
		return false, err
	}
	reg, err := LoadRegistry(clientDir)
	if err != nil {
		return false, err
	}
	rec := reg.find(modID)
	if rec == nil {
		return false, nil
	}
	want := normalizeKey(spec.Path)
	changed := false
	for i := range rec.Entries {
		e := &rec.Entries[i]
		if e.Kind != KindFileAdd && e.Kind != KindFileRepl {
			continue
		}
		if normalizeKey(e.Target) != want {
			continue
		}
		sha, _, err := FileSHA256(full)
		if err != nil {
			return false, err
		}
		if e.InstalledSHA256 != sha {
			e.InstalledSHA256 = sha
			changed = true
		}
	}
	if changed {
		if err := saveRegistry(clientDir, reg); err != nil {
			return false, err
		}
	}
	return changed, nil
}

// ---------------------------------------------------------------------------
// json-bool：只替换顶层那一个值的字节
// ---------------------------------------------------------------------------

// readJSONTopBool 取顶层布尔键的当前值。
func readJSONTopBool(raw []byte, key string) (bool, error) {
	var top map[string]json.RawMessage
	if err := json.Unmarshal(raw, &top); err != nil {
		return false, fmt.Errorf("这份旗子文件不是合法的 JSON 对象：%v", err)
	}
	v, ok := top[key]
	if !ok {
		return false, fmt.Errorf("顶层没有键 %s", key)
	}
	var b bool
	if err := json.Unmarshal(v, &b); err != nil {
		return false, fmt.Errorf("键 %s 不是 true/false：%v", key, err)
	}
	return b, nil
}

// setJSONTopBool 把顶层键 key 的值改成 val，返回新字节。
//
// 只动那一个值的字节，其余（键序、缩进、玩家写的其它键）原样保留。
// 顶层同名键出现多次时**每一处都改**：JSON 允许重复键、各解析器取值并不一致，
// 留一半改一半等于把开关做成一个看运气的控件。
func setJSONTopBool(raw []byte, key string, val bool) ([]byte, error) {
	dec := json.NewDecoder(bytes.NewReader(raw))
	tok, err := dec.Token()
	if err != nil {
		return nil, fmt.Errorf("这份旗子文件不是合法的 JSON：%v", err)
	}
	if d, ok := tok.(json.Delim); !ok || d != '{' {
		return nil, fmt.Errorf("这份旗子文件的顶层不是对象")
	}
	type span struct {
		start int64
		end   int64
	}
	var spans []span
	for dec.More() {
		kTok, err := dec.Token()
		if err != nil {
			return nil, fmt.Errorf("读到键之后断了：%v", err)
		}
		k, ok := kTok.(string)
		if !ok {
			return nil, fmt.Errorf("顶层的键不是字符串")
		}
		afterKey := dec.InputOffset()
		var v json.RawMessage
		if err := dec.Decode(&v); err != nil {
			return nil, fmt.Errorf("读键 %s 的值失败：%v", k, err)
		}
		if k != key {
			continue
		}
		// 只翻布尔，不改类型：现场是 "yes"/1/null 时替插件把它换成 true 就是
		// 在改写玩家的文件形状，而不是在翻开关。
		if txt := strings.TrimSpace(string(v)); txt != "true" && txt != "false" {
			return nil, fmt.Errorf("键 %s 现在不是 true/false（%s）：这份文件不是插件生成的那一份，不敢改类型", key, txt)
		}
		// afterKey 落在键的收尾引号之后：值真正的起点要跨过冒号与空白。
		i := int(afterKey)
		for i < len(raw) && isJSONValuePad(raw[i]) {
			i++
		}
		spans = append(spans, span{start: int64(i), end: dec.InputOffset()})
	}
	if len(spans) == 0 {
		return nil, fmt.Errorf("顶层没有键 %s（这不是插件生成的那一份，不敢替你加）", key)
	}
	lit := []byte("false")
	if val {
		lit = []byte("true")
	}
	out := make([]byte, 0, len(raw)+8)
	prev := int64(0)
	for _, sp := range spans {
		out = append(out, raw[prev:sp.start]...)
		out = append(out, lit...)
		prev = sp.end
	}
	out = append(out, raw[prev:]...)
	// 写完必须还能读回来、且这个键确实是新值 —— 否则宁可不动原文件。
	got, err := readJSONTopBool(out, key)
	if err != nil {
		return nil, fmt.Errorf("改写后的内容自检不过：%v", err)
	}
	if got != val {
		return nil, fmt.Errorf("改写后的内容自检不过：键 %s 读回来是 %v", key, got)
	}
	return out, nil
}

func isJSONValuePad(c byte) bool {
	return c == ':' || c == ' ' || c == '\t' || c == '\n' || c == '\r'
}

// ---------------------------------------------------------------------------
// ini-zero：只替换等号后那一位数字
// ---------------------------------------------------------------------------

// iniValueAt 定位一行里某个键的值的绝对偏移（相对行首的偏移经 offset 换算）。
// 注释行（分号/井号起手）、没有等号的行、键名不符都返回 found=false。
func iniValueAt(line []byte, key string) (pos int, found bool, err error) {
	body := bytes.TrimLeft(line, " \t")
	base := len(line) - len(body)
	if len(body) == 0 || body[0] == ';' || body[0] == '#' {
		return 0, false, nil
	}
	eq := bytes.IndexByte(body, '=')
	if eq < 0 {
		return 0, false, nil
	}
	if !strings.EqualFold(strings.TrimSpace(string(body[:eq])), key) {
		return 0, false, nil
	}
	rest := body[eq+1:]
	lead := len(rest) - len(bytes.TrimLeft(rest, " \t"))
	if lead >= len(rest) {
		return 0, true, fmt.Errorf("键 %s 的值为空", key)
	}
	if rest[lead] != '0' && rest[lead] != '1' {
		return 0, true, fmt.Errorf("键 %s 的当前值不是 0/1（%q）：不敢替插件猜",
			key, strings.TrimSpace(string(bytes.TrimRight(rest, "\r\n"))))
	}
	return base + eq + 1 + lead, true, nil
}

// scanINILines 逐行找那个键，命中就返回值的绝对偏移。
func scanINILines(raw []byte, key string) (pos int, found bool, err error) {
	offset := 0
	for _, line := range bytes.SplitAfter(raw, []byte("\n")) {
		p, ok, e := iniValueAt(line, key)
		if e != nil {
			return 0, false, e
		}
		if ok {
			return offset + p, true, nil
		}
		offset += len(line)
	}
	return 0, false, nil
}

func readINIBool(raw []byte, key string) (bool, error) {
	pos, found, err := scanINILines(raw, key)
	if err != nil {
		return false, err
	}
	if !found {
		return false, fmt.Errorf("这份 ini 里没有键 %s", key)
	}
	return raw[pos] == '1', nil
}

func setINIBool(raw []byte, key string, val bool) ([]byte, error) {
	pos, found, err := scanINILines(raw, key)
	if err != nil {
		return nil, err
	}
	if !found {
		return nil, fmt.Errorf("这份 ini 里没有键 %s（插件生成的那份才有，不敢替你加）", key)
	}
	out := append([]byte(nil), raw...)
	if val {
		out[pos] = '1'
	} else {
		out[pos] = '0'
	}
	return out, nil
}
