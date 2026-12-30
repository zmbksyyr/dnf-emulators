package dnfbridge

import (
	"runtime/debug"
)

// pluginRecover 是插件入口的统一兜底：插件出错只记日志，绝不能把游戏服带崩。
// 用法：在插件入口函数第一行 defer pluginRecover("名字")。
func pluginRecover(name string) {
	if recovered := recover(); recovered != nil {
		logPluginPanic(name, recovered)
	}
}

func logPluginPanic(name string, recovered any) {
	defer func() { _ = recover() }()
	stack := debug.Stack()
	pluginLogPanic(name, recovered, string(stack))
}
