package main

import (
	"strconv"
	"strings"
)

// itemQuery 是物品搜索框的匹配语义（/api/items 与 bridge 的 items 方法共用一份）。
//
// 语义是**显式**的，不依赖正则：
//  1. 不含 '*'：与旧行为逐字一致 —— 大小写不敏感的**子串**匹配。
//     物品按「中文名 + 英文名 + 原名」用空格拼成一串再找子串，ID 的十进制文本也找子串；
//     别的搜索框（时装套装）按「名称 + 来源」同样处理。调用方各自保留
//     "前缀优先"的排序（见 ItemIndex.Search），这里只负责"命中与否"。
//  2. 含 '*'：'*' 匹配任意长度（含空）的字符序列，且模式**两端锚定** ——
//     没有前导 '*' 就必须从头匹配，没有尾随 '*' 就必须匹配到结尾：
//     `*巨剑*` = 含"巨剑"；`巨剑*` = 以"巨剑"开头；`*巨剑` = 以"巨剑"结尾；
//     `100*` = 以 100 开头（ID 与名字都试）。
//  3. 只有 '*'（或全是 '*'，例如 `**`）没有任何约束，等价于空搜索词：
//     bridge 路径列出全部，/api/items 走原来的"没给关键字"档。
//  4. 大小写不敏感：先整体转小写再比较；ASCII 名称因此忽略大小写，
//     中文不受影响（ToLower 不动汉字）。
//
// 为什么不用 regexp：物品名里有 '+12'、'.'、'(' 这类字符，走正则就得逐个转义，
// 一旦漏转义就会把用户的字面量当成元字符，反而违背"字面搜索"的直觉。
type itemQuery struct {
	raw      string
	wildcard bool
	empty    bool   // 空串或只有 '*'
	needle   string // 小写；不含 '*' 时的子串
	pattern  string // 小写；含 '*' 时的通配模式
}

// parseItemQuery 解析搜索词。调用方负责先用 TrimSpace 得到用户输入。
func parseItemQuery(raw string) itemQuery {
	q := itemQuery{raw: strings.TrimSpace(raw)}
	if q.raw == "" || strings.Trim(q.raw, "*") == "" {
		q.empty = true
		return q
	}
	if strings.Contains(q.raw, "*") {
		q.wildcard = true
		q.pattern = strings.ToLower(q.raw)
		return q
	}
	q.needle = strings.ToLower(q.raw)
	return q
}

// matchesItem 判断一件物品是否命中搜索词。
func (q itemQuery) matchesItem(it *ItemEntry) bool {
	if q.empty {
		return true
	}
	id := strconv.FormatUint(uint64(it.ID), 10)
	if !q.wildcard {
		// 与旧的 bridge 过滤逐字一致：三列名称拼成一串找子串，ID 也找子串。
		return strings.Contains(strings.ToLower(it.Name+" "+it.NameEN+" "+it.NameOriginal), q.needle) ||
			strings.Contains(id, q.needle)
	}
	// 通配时逐字段匹配：拼串匹配会让 '*' 跨过字段边界（"剑 A"），那不是用户的意思。
	return matchWildcard(q.pattern, strings.ToLower(it.Name)) ||
		matchWildcard(q.pattern, strings.ToLower(it.NameEN)) ||
		matchWildcard(q.pattern, strings.ToLower(it.NameOriginal)) ||
		matchWildcard(q.pattern, id)
}

// matchesText 给只有展示文本的搜索框用（例如时装套装的「名称 + 来源」）。
// 不含 '*' 时与 matchesItem 的非通配分支同构（拼串子串匹配）。
func (q itemQuery) matchesText(parts ...string) bool {
	if q.empty {
		return true
	}
	if !q.wildcard {
		return strings.Contains(strings.ToLower(strings.Join(parts, " ")), q.needle)
	}
	for _, p := range parts {
		if matchWildcard(q.pattern, strings.ToLower(p)) {
			return true
		}
	}
	return false
}

// matchWildcard 做 '*' 通配匹配：'*' 匹配任意长度（含空）的字节序列，模式两端锚定。
//
// 逐字节比较对 UTF-8 是安全的：模式里除 '*' 外都必须逐字节相等，
// 而一个多字节汉字只有在整段字节都相等时才命中，不存在"半个汉字"被 '*' 吞掉后误配的可能
// （没有 '?' 这种可以匹配单字节的通配符，所以不会切进字符内部）。
//
// 实现是经典的线性回溯：star 记住最近一个 '*' 的位置，mark 记住它当前吞到哪个字节；
// 失配时让该 '*' 多吞一个字节再试。最坏 O(len(pattern)*len(s))，对物品名长度可以忽略。
func matchWildcard(pattern, s string) bool {
	pi, si, star, mark := 0, 0, -1, 0
	for si < len(s) {
		switch {
		case pi < len(pattern) && pattern[pi] == '*':
			star, mark = pi, si
			pi++
		case pi < len(pattern) && pattern[pi] == s[si]:
			pi++
			si++
		case star >= 0:
			// 回退：让最近那个 '*' 多吞一个字节。
			mark++
			pi, si = star+1, mark
		default:
			return false
		}
	}
	for pi < len(pattern) && pattern[pi] == '*' {
		pi++
	}
	return pi == len(pattern)
}

// hasWildcard 判断搜索词里是否有占位符（界面用来提示/回显语义）。
func hasWildcard(q string) bool { return strings.Contains(q, "*") }
