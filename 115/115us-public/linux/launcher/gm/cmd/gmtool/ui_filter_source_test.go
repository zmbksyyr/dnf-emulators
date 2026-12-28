package main

import (
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

// GM 界面的文本筛选**只能有一套语义**：'*' 通配（两端锚定）、大小写不敏感、
// 不含 '*' 时是子串。后端的唯一实现在本包（itemquery.go 的 parseItemQuery /
// matchesItem / matchesText），前端的唯一实现在启动器的 ui/gm.js
// （wildcardMatch / textMatchesQuery）。两半必须说同一种方言。
//
// 为什么这条用例放在 GM 模块里而不是启动器里：启动器那边本次只允许改
// `internal/appui/ui/gm.js` 与 `internal/appui/ui/index.html` 两个文件，
// 不新增文件；而"星号语义"的权威实现在这边，由这边守住更自然。
// 独立发布包（gm-tool）里没有启动器源码，路径不存在时跳过，不影响该包自测。
//
// 漏洞形态：新增一个筛选框时顺手写 `.toLowerCase().includes()`，它就成了第二套语义 ——
// 同一个星号在两个框里表现不一样，用户只会觉得"搜索坏了"，很难查到根因。
func TestGMUIFiltersShareOneDialect(t *testing.T) {
	path := filepath.Join("..", "..", "..", "internal", "appui", "ui", "gm.js")
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Skipf("不在启动器仓库里（读不到 %s），跳过界面源码检查", path)
	}
	src := string(raw)

	if !strings.Contains(src, "function wildcardMatch(") || !strings.Contains(src, "function textMatchesQuery(") {
		t.Fatal("gm.js 里找不到 wildcardMatch / textMatchesQuery：本地筛选的唯一实现丢了")
	}

	// 每个本地文本筛选都必须走 textMatchesQuery（目录搜索与时装图鉴的搜索走后端
	// itemquery.go 的 matchesItem / matchesText，不在这个清单里）。
	for _, fn := range []string{"bagFiltered", "filteredQuests", "renderData"} {
		body, ok := functionBodyJS(src, "function "+fn+"(")
		if !ok {
			t.Fatalf("gm.js 里找不到函数 %s：改名了就把这条用例一起改", fn)
		}
		if !strings.Contains(body, "textMatchesQuery(") {
			t.Errorf("%s 没有走 textMatchesQuery（同一个星号会跟别的框表现不一致）：%s", fn, strings.TrimSpace(body))
		}
	}

	// 反向：不许再出现"自己拼子串"的过滤 —— 同一行里既有查询变量、又有
	// toLowerCase().includes/indexOf（顺序不限，所以分两步判，不写顺序敏感的正则）。
	selfMade := regexp.MustCompile(`toLowerCase\(\)\s*\.(includes|indexOf)\(`)
	queryVar := regexp.MustCompile(`\b(query|needle|keyword|search)\b`)
	for i, line := range strings.Split(src, "\n") {
		if selfMade.MatchString(line) && queryVar.MatchString(line) {
			t.Errorf("gm.js:%d 又出现了自制的子串过滤（应改用 textMatchesQuery）：%s", i+1, strings.TrimSpace(line))
		}
	}
}

// functionBodyJS 取出以 marker 开头那个函数的函数体（按花括号配对）。
// 够用就好：gm.js 的筛选函数体里没有花括号字符串，配平不会被文字里的 '{' 骗到。
func functionBodyJS(src, marker string) (string, bool) {
	i := strings.Index(src, marker)
	if i < 0 {
		return "", false
	}
	open := strings.Index(src[i:], "{")
	if open < 0 {
		return "", false
	}
	depth := 0
	for j := i + open; j < len(src); j++ {
		switch src[j] {
		case '{':
			depth++
		case '}':
			depth--
			if depth == 0 {
				return src[i : j+1], true
			}
		}
	}
	return "", false
}
