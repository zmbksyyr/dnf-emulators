module dfolauncher

go 1.26.0

require (
	github.com/jchv/go-webview2 v0.0.0-20260205173254-56598839c808
	golang.org/x/sys v0.48.0
	modernc.org/sqlite v1.59.0
)

// WebView2 创建回调的失败判据在上游是坏的（int64(res) < 0 在 amd64 上恒不成立，
// 控制器创建失败时会带着 NULL 走到空指针 panic）。改动只有一处，见
// third_party\README-go-webview2.md；依赖换版本前先按那里的基线 sha 重新核对。
replace github.com/jchv/go-webview2 => ./third_party/go-webview2

require (
	github.com/dustin/go-humanize v1.0.1 // indirect
	github.com/google/uuid v1.6.0 // indirect
	github.com/jchv/go-winloader v0.0.0-20250406163304-c1995be93bd1 // indirect
	github.com/mattn/go-isatty v0.0.24 // indirect
	github.com/ncruces/go-strftime v1.0.0 // indirect
	github.com/remyoudompheng/bigfft v0.0.0-20230129092748-24d4a6f8daec // indirect
	modernc.org/libc v1.77.1 // indirect
	modernc.org/mathutil v1.7.1 // indirect
	modernc.org/memory v1.12.1 // indirect
)
