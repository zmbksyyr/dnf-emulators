package gmbridge

import (
	"strings"
	"testing"
)

func TestGMOutputReasonPicksChildFailureLine(t *testing.T) {
	cases := []struct {
		name   string
		detail string
		want   string
	}{
		{
			name:   "去掉 Go 日志时间前缀",
			detail: "GM_PROGRESS: 首次准备 2/8：整理物品名称与说明…\n2026/10/10 17:22:31 准备本地 GM 资源失败：整理物品名称与说明失败：chunk 82568 decompress\n",
			want:   "准备本地 GM 资源失败：整理物品名称与说明失败：chunk 82568 decompress",
		},
		{name: "没有输出时不编造原因", detail: "   \n\n", want: ""},
		{name: "结尾缺少换行", detail: "2026/10/10 17:22:31 监听失败：端口被占用", want: "监听失败：端口被占用"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got := gmOutputReason(tc.detail)
			if got != tc.want {
				t.Fatalf("gmOutputReason() = %q, want %q", got, tc.want)
			}
			if got != "" && strings.Contains(got, "GM 通道已断开") {
				t.Fatalf("首行原因里不应混入通道提示：%q", got)
			}
		})
	}
}
