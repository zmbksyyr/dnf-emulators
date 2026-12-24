package gmrules

import (
	"strconv"
	"strings"
)

// containsFold 是大小写不敏感的字符串包含（关键词筛选用）。
func containsFold(s, sub string) bool {
	if sub == "" {
		return true
	}
	return strings.Contains(strings.ToLower(s), strings.ToLower(sub))
}

// utoa 把副本 id 转成十进制字符串（关键词筛选里允许直接搜 id）。
func utoa(id uint32) string { return strconv.FormatUint(uint64(id), 10) }
