# vendor/DNF100CN.Launcher.Kernel.dll

- 来源：成品包 DNF100CN 1.20（FoundationRevision 379-14）根目录的同名文件，原样复制，未修改。
- SHA256：`fb89d594f22778debae249e9a055784fbd8ab7262b6ed3db48e8ba9ab7c4943c`
- 作者：成品服作者（非本仓库），授权未明。仓库 `.gitignore` 默认排除 `*.dll`，此文件按维护者要求用 `git add -f` 单独纳入。
- 用途：原生 AOT 补丁内核，导出 `dnf100_kernel_invoke` / `dnf100_kernel_free`（JSON 接口）。NativeNotifyPatch 按成品登录器的顺序调用
  `patch-open → patch-is-ready → patch-apply → patch-close`，给 37.9.13 客户端注入：
  - 挂钩点 RVA `0x3A5EE2B` → 桩 `0x155000000`：本地仓库/人物及副本完整流程指定回包接收适配（没有它传送门 1/36 不切区）
  - `0x155010000` 普通选图权限适配；`0x155020000` 副本指定请求普通上报；`0x155030000` 资源绝对路径适配
  - `0x1550B0000` 客户端增强引导（从 baseDirectory 加载 ClientEnhancement 与 Plugins，所以仍需成品包目录）
- 以上说明来自内核自己的安装回执，补丁代码本身尚未逆向。
