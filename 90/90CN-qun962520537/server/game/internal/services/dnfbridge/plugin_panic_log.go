package dnfbridge

import (
	"fmt"
	"log/slog"
)

// pluginLogPanic 输出插件 panic 日志（不依赖 Service 实例，保证任何入口都能记）。
func pluginLogPanic(name string, recovered any, stack string) {
	slog.Error("dnfbridge plugin recovered panic",
		"plugin", name,
		"panic", fmt.Sprint(recovered),
		"stack", stack)
}
