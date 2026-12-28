package serverbuild

// BuildEnv 返回编译子进程的环境变量（buildEnv 的公开形式）。
//
// 语义与 Build 内部用的那一份**完全一致**：保留玩家环境，只覆盖必要项 ——
// GOPATH/GOCACHE 无条件指到包内 tools/gopath（目录不存在就建出来），所以构建产物与缓存都留在
// 整合包里、可被"用后即清"一并收掉；GOTOOLCHAIN=local 不因 go.mod 的版本要求去下载新工具链；
// CGO_ENABLED=0 不需要 C 编译器；GOPROXY/GOSUMDB 在国内网络下走国内镜像且跳过 sumdb 在线查询。
//
// 为什么单独开一个文件把它公开：编译环境的定义只该有**一处**。internal/buildenv 在"从源码编译"
// 里还要编第二个目标（服务端编排 CLI cmd/dfolauncher），它必须与编服务端程序用同一套环境；
// 若在那边自己再拼一遍变量表，两条编译路径迟早漂移（例如只在一侧补了 GOSUMDB=off），而漂移的
// 后果是玩家机器上"服务端编得过、编排程序编不过"（或反过来）这种最难查的故障。
func BuildEnv(root string) []string { return buildEnv(root) }
