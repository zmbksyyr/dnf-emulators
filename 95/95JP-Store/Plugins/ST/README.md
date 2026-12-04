# ST 0.3 — Alt + 方向键顺图客户端插件

Windows x86 / C++17。当前为候选版本，游戏内过图验收尚未完成；随附配置默认 `DryRun=1`，仅诊断，不发送换房请求。仅用于获得授权的隔离测试环境。

## 目录

- `src/`：插件源码、精确版本签名及诊断配置模板。
- `tests/`：策略、版本签名、错误宿主加载、PE 检查；`fixtures/` 为签名生成所需的函数范围元数据。
- `build.ps1`：构建并执行测试，输出到被 Git 忽略的 `build/`。
- `release/`：经本次构建测试的 DLL、诊断配置和校验值；有意纳入 Git，方便与源码一同提交。
- `使用说明.md`：安装、诊断和隔离验收步骤。
- `VALIDATION.md`：本次整理的验证记录及未验证范围。

未引入本地历史备份、IDA 数据库、反编译工程、游戏 EXE、玩家数据或运行日志。不修改服务端工程及运行中的插件。

## 构建

需要 Windows、PowerShell、LLVM-MinGW 的 `i686-w64-mingw32-g++.exe`（x86 目标）和 PATH 中的 Python 3。无需游戏 EXE，即可使用已提交的签名头文件构建和执行默认测试。

从仓库根目录执行（将编译器路径替换为实际路径）：

```powershell
.\Plugins\ST\build.ps1 -Compiler 'C:\toolchains\llvm-mingw\bin\i686-w64-mingw32-g++.exe'
```

若 PATH 中已有 `g++.exe`，且同目录有上述 x86 编译器，也可省略 `-Compiler`。若 Windows 执行策略阻止脚本，可仅对本次构建进程临时放行，不更改系统策略：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Plugins\ST\build.ps1 -Compiler 'C:\toolchains\llvm-mingw\bin\i686-w64-mingw32-g++.exe'
```

脚本依次运行策略断言、版本签名断言、DLL 编译、隔离错误宿主加载和 PE 检查；已有部分输出会备份至 `backup/`。PE 报告输出为 `build/pe-verification.json`。

构建不会自动覆盖已审核的交付目录。确认测试通过后，显式更新交付：

```powershell
Copy-Item .\Plugins\ST\build\ST.dll .\Plugins\ST\release\ST.dll
Copy-Item .\Plugins\ST\src\ST.ini .\Plugins\ST\release\ST.ini
```

随后重新生成 `release/SHA256SUMS.txt`，记录验证结果，再一起提交。

## 可选：重新生成签名

普通构建不需要执行。必须自行合法持有两个完全匹配的 EXE；仓库不分发它们。使用显式参数，未保留原开发机路径：

```powershell
python .\Plugins\ST\tests\generate_signatures.py --analysis-exe 'C:\test-client\analysis.exe' --client-exe 'C:\test-client\ARAD.exe'
```

脚本验证固定 SHA256、代码片段一致性及重定位约束，再覆盖 `src/version_signatures.hpp`。不要以重新生成签名的方式跳过版本检查；生成后必须复查差异并重跑测试。

## 精确支持的 EXE

| Profile | SHA256 | SizeOfImage |
| --- | --- | --- |
| unpacked-analysis | F2B080DACE6011957F6081EDAC9DA3027BAFD04A2C0A971C729E8BFB9835D209 | 0x07717000 |
| client-copy | F0C0BAE025F3D07B2BD34B9D131B35A5BE756DFC096EE5DA0BEFF6199D5847DE | 0x07C73000 |

均要求 PE32/i386、timestamp `0x5E19A8AA`、基址 `0x00400000`。版本哈希、映像大小及时间戳须同时匹配，运行时还检查完整代码签名及可执行页；失败不安装游戏消息钩子。客户端文件名相同不代表支持。

## 行为及限制

Alt 加单个方向键；Ctrl/Shift、多方向、非前台、标准编辑控件输入会被忽略。按住只触发一次，须松开再按。窗口线程检查角色、地图管理器、pending、方向出口及原生门通行条件；主动模式调用原生换房包装函数，不写坐标、不清怪、不改门、不伪造服务端 ACK。

当前源码 `ST_Version()` 返回 `0x00030000`，原本地说明中的 0.2 已过期，本目录统一标为 0.3。默认诊断模式仍会读取状态并调用原生查询函数，不等于零风险。门条件是否严格等于清怪、窗口线程是否为逻辑线程、ABI、组队和特殊地图兼容性均需实机验证。自绘聊天框无法完全识别，输入聊天时不要使用快捷键。

## 来源和发布注意

本目录由本地顺图插件源码整理，保留现有源码与签名；仅调整构建辅助脚本的路径可移植性、报告位置和文档。未执行游戏注入或实机换房。仓库许可证参见根目录 `LICENSE.md`，提交者应在合并或对外发布前确认插件、嵌入的客户端代码签名及第三方材料的权利与许可证兼容性；整理操作本身不代表取得第三方再分发授权。
