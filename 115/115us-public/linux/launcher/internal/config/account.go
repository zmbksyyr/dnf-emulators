package config

import (
	"fmt"
	"regexp"
	"strings"
)

// ---------- 登录账号（开发账号名） ----------

// AccountDefault 是历史默认账号名。服务端把它当"这一局登录用的是哪一行 accounts"的缺省值，
// 两端必须是同一个字面量：启动器不写账号时，服务端读到的仍然是它自己那份默认。
const AccountDefault = "probe"

// AccountMaxLength 与下面的字符集都取自服务端的同一条判据（server 工作区的
// internal/accountname 包）。名字要同时进 SQL 与客户端连接 payload（以 ? 分段），所以只放行
// 安全字符。启动器提前按同一条规则拦，业主在界面上就能看到"这个名字不能用"，而不是等启动
// 期一条读不懂的数据库报错。
const AccountMaxLength = 32

var accountNamePattern = regexp.MustCompile(`^[A-Za-z0-9_-]{1,32}$`)

// accountKeyCurrent 与 accountKeyUsed 是 launcher.settings.json 的 "game" 段里那两个键：
// 前者是下次启动要用的账号名，后者是界面下拉列"用过的账号"的数据来源。
const (
	accountKeyCurrent = "account"
	accountKeyUsed    = "account_used"
	// accountUsedLimit 给"用过的账号"封顶：列表只服务下拉，无限增长没有意义。
	accountUsedLimit = 20
)

// NormalizeAccount 只清首尾空白，空值回落默认名。
//
// 不合法的名字**不**在这里静默改成默认名：账号名决定"这一局的存档归谁"，静默改写会把角色
// 存到另一个账号名下，那种错误在界面上完全看不出来。拒绝由 ValidateAccount 负责。
func NormalizeAccount(name string) string {
	trimmed := strings.TrimSpace(name)
	if trimmed == "" {
		return AccountDefault
	}
	return trimmed
}

// ValidateAccount 检查账号名，返回能直接念给业主听的中文理由。
func ValidateAccount(name string) error {
	if !accountNamePattern.MatchString(name) {
		return fmt.Errorf("账号名 %q 不合法：只能是 1..%d 位的英文字母、数字、下划线与减号（不能有空格、问号或中文）",
			name, AccountMaxLength)
	}
	return nil
}

// Account 读取下次启动要登录的账号名（缺省为默认账号）。
func Account(root string) string {
	d, err := LoadSettings(root)
	if err != nil {
		return AccountDefault
	}
	return NormalizeAccount(accountFromDoc(d))
}

// accountFromDoc 从文档里取当前账号名，取不到（文件不存在、段落缺失、值不是字符串）时
// 返回空串，由调用方决定回落哪一个。
func accountFromDoc(d *Doc) string {
	game, _ := d.GetAny("game").(map[string]any)
	if game == nil {
		return ""
	}
	v, _ := game[accountKeyCurrent].(string)
	return v
}

// usedAccountsFromDoc 取"用过的账号"列表。设置文件里这个键可能被别的版本写成非字符串
// 数组，逐项过滤而不是整体断言。
func usedAccountsFromDoc(d *Doc) []string {
	game, _ := d.GetAny("game").(map[string]any)
	if game == nil {
		return nil
	}
	raw, _ := game[accountKeyUsed].([]any)
	names := make([]string, 0, len(raw))
	for _, item := range raw {
		name, ok := item.(string)
		if !ok {
			continue
		}
		names = append(names, name)
	}
	return names
}

// SetAccount 保存账号名，并把它记进"用过的账号"列表（下拉里那些旧账号就是这么来的）。
// 名字不合法时一个字节都不写。
func SetAccount(root, name string) error {
	normalized := NormalizeAccount(name)
	if err := ValidateAccount(normalized); err != nil {
		return err
	}
	return UpdateSettings(root, func(d *Doc) error {
		game, _ := d.GetAny("game").(map[string]any)
		if game == nil {
			game = map[string]any{}
		}
		game[accountKeyCurrent] = normalized
		game[accountKeyUsed] = mergeAccountList(append([]string{normalized}, usedAccountsFromDoc(d)...))
		d.Set("game", game)
		return nil
	})
}

// RememberAccounts 把服务端报上来的账号名并进"用过的账号"列表，不改当前选中的那一个。
// GM 窗口读到概览里的账号列表后调它，首页的下拉才列得出服务端已有的旧账号（启动器自己不
// 建档，名字归谁只有服务端知道）。列表没变化时不回写，免得白占一次写锁。
func RememberAccounts(root string, names []string) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	stored := usedAccountsFromDoc(d)
	kept := make([]string, 0, len(names)+len(stored)+1)
	kept = append(kept, NormalizeAccount(accountFromDoc(d)))
	for _, name := range names {
		candidate := NormalizeAccount(name)
		if ValidateAccount(candidate) != nil {
			// 服务端里的正式账号或历史脏名字可能不符合这条判据；它们不能从首页登录，
			// 列进下拉只会让业主选到一个必然失败的档位。
			continue
		}
		kept = append(kept, existingAccountSpelling(stored, candidate))
	}
	kept = append(kept, stored...)
	merged := mergeAccountList(kept)
	if sameAccountList(stored, merged) {
		return nil
	}
	return UpdateSettings(root, func(d *Doc) error {
		game, _ := d.GetAny("game").(map[string]any)
		if game == nil {
			game = map[string]any{}
		}
		game[accountKeyUsed] = merged
		d.Set("game", game)
		return nil
	})
}

// KnownAccounts 返回下拉要列的账号：当前账号排最前，其后是最近用过的、默认账号，
// 全程去重。它只读，设置文件读不出来时至少还能选默认账号。
func KnownAccounts(root string) []string {
	d, err := LoadSettings(root)
	if err != nil {
		return []string{AccountDefault}
	}
	list := append([]string{NormalizeAccount(accountFromDoc(d))}, usedAccountsFromDoc(d)...)
	if !containsAccount(list, AccountDefault) {
		list = append(list, AccountDefault)
	}
	return mergeAccountList(list)
}

// mergeAccountList 去重（大小写不敏感，服务端按名字精确匹配但业主手打的差别只有大小写）、
// 丢掉不合法与空的名字，并封顶到 accountUsedLimit 条，顺序保持先出现者优先。
func mergeAccountList(names []string) []string {
	out := make([]string, 0, len(names))
	seen := make(map[string]bool, len(names))
	for _, raw := range names {
		name := NormalizeAccount(raw)
		if name == "" || seen[strings.ToLower(name)] || ValidateAccount(name) != nil {
			continue
		}
		seen[strings.ToLower(name)] = true
		out = append(out, name)
		if len(out) == accountUsedLimit {
			break
		}
	}
	return out
}

func containsAccount(list []string, want string) bool {
	for _, name := range list {
		if strings.EqualFold(name, want) {
			return true
		}
	}
	return false
}

// existingAccountSpelling 返回列表里大小写等价的那一项写法，没有则原样返回 want。
//
// 服务端报上来的名字与下拉里已有的只差大小写时，换成新写法会让同一账号的拼写每次同步都在变，
// "列表没变化就不写盘"也就永远不成立（实测过一轮：alpha 与 Alpha 交替覆盖，每次调用都重写设置文件）。
func existingAccountSpelling(list []string, want string) string {
	for _, name := range list {
		if strings.EqualFold(name, want) {
			return name
		}
	}
	return want
}

func sameAccountList(a, b []string) bool {
	if len(a) != len(b) {
		return false
	}
	for index := range a {
		if a[index] != b[index] {
			return false
		}
	}
	return true
}

// AccountEnv 返回要注入给会话编排的那个环境变量；空串表示"什么都不加"，
// 服务端就会用它自己的默认名。
//
// 走环境变量而不是命令行参数：旧的服务端二进制会直接忽略认不出的变量，而不认识的参数会被
// 能力探测从命令里剪掉，两种情况下业主看到的都是"选了新账号但还是登录旧账号"。
func AccountEnv(name string) string {
	normalized := NormalizeAccount(name)
	if normalized == "" || normalized == AccountDefault {
		return ""
	}
	return "DFO_ACCOUNT=" + normalized
}
