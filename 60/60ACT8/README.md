# 60ACT8 · 暗夜降临（单仓库 · 双发布线）

ACT8（第一季第八章「暗夜降临」）的客户端脱壳与服务端模拟开源项目。本仓库用 **一个 monorepo** 同时维护两条发布线，用目录与 Git tag 区分，不拆多个仓库。

| 发布线 | 目录 | Git tag | 形态 | 活动 | 管家 / MOD | 时装分解 / 宠物转化 | 注册口 7003 | 远程网页 GM |
|---|---|---|---|---|---|---|---|---|
| **V**（原版净化版） | `releases/V` | `v0-vanilla` | `-p:VanillaEdition=true` 编译，原版 DNF.exe / PVF / NPK | 原版 23 项 | 无 | 无（服务端与登录器均已去除） | 有 | 有（`--bind` / `--token`） |
| **V1.0**（自研扩展版） | `releases/V1.0` | `v1.0-mod` | Full 编译，含 QoL / MOD / 自定义道具 | 扩展活动（51 项） | 有（105度游戏管家 / act8qol） | 有（保留在服务端与万能一键登录器） | 有 | 有（含云服务器全自动部署） |

> 两版共享 12/20–12/27 同一条 ACT8 开发线，12/27（s333–s340）分叉成两个发行形态后并行维护。V1.0 是「ACT8 + 自研扩展」，V 是同一底座的「ACT8 原版发行版」，互不替代。

## 目录结构

```
60ACT8/
├─ README.md                # 本说明（双发布线对照 + 下载入口）
├─ .gitignore / .gitattributes
├─ docs/                    # 两版《创作之路》、开源心得与配图、GM 操作说明
│  ├─ 60ACT8开源心得.docx
│  ├─ images/
│  ├─ V/
│  └─ V1.0/
├─ src/                     # 源码（服务端一份共享，登录器按版分目录）
│  ├─ server/               # 服务端统一源码 Citris60.Server（含 config，VanillaEdition 开关区分两版）
│  ├─ launcher-player/      # 玩家联机版登录器（V）
│  ├─ launcher-player-v10/  # 玩家联机版登录器（V1.0）
│  ├─ launcher-gm/          # （单机或服主）万能一键登录器（V，无 QoL，含云模式）
│  ├─ launcher-gm-v10/      # （单机或服主）万能一键登录器（V1.0，保留 QoL，含云模式）
│  └─ clientmod/            # 105度游戏管家内辅 act8qol.c（V1.0，i686-w64-mingw32-gcc 构建）
├─ configs/                 # 两套默认配置
│  ├─ vanilla/server.ini    # V 版（register_port=7003）
│  └─ mod/server.ini        # V1.0 版（register_port=7003）
├─ releases/                # 发布产物（大文件走 Git LFS / Release Assets）
│  ├─ V/                    # Server + GM + 登录器 + Client 补丁
│  └─ V1.0/                 # Server + GM + 登录器 + Client 补丁 + 105度管家 + 商店创意工坊
└─ tools/                   # 构建 / 打包 / 校验脚本
```

## 构建

### 服务端（一份源码，两套开关）

```powershell
# V 版（原版净化版）
dotnet publish src/server/Citris60.Server/Citris60.Server.csproj `
  -c Release -r win-x64 --self-contained true -p:VanillaEdition=true -o out/vanilla

# V1.0 版（扩展版）
dotnet publish src/server/Citris60.Server/Citris60.Server.csproj `
  -c Release -r win-x64 --self-contained true -o out/mod
```

> 服务端核心为同一套 `Citris60.Server`。`VanillaEdition=true` 会通过 csproj 的 `Compile Remove` 与 `#if !VANILLA` 排除管家 / MOD / QoL 时装分解与宠物转化等非原版子系统；Full 编译则保留全部扩展。玩家注册口（`register_port=7003`）与远程网页 GM（`--bind` / `--token`）为两版共有。

### 登录器

- 玩家联机版登录器：`dotnet build src/launcher-player/Act8Launcher.csproj -c Release`（V1.0 版在 `launcher-player-v10`，仅标题不同）。
- 万能一键登录器：运行 `src/launcher-gm/build.cmd`（V1.0 版在 `launcher-gm-v10/build.cmd`），用 .NET Framework 4.0 csc 编译 `Program.cs` + `CloudDeploy.cs`。

### 105度游戏管家内辅（V1.0，`act8qol.dll`）

`src/clientmod/act8qol.c` 编译为 32 位 `act8qol.dll`，用 MinGW-w64 **i686** GCC（本机：`D:\mingw32\bin\i686-w64-mingw32-gcc.exe`）：

```bat
src\clientmod\build.cmd
:: 等价于：
:: i686-w64-mingw32-gcc -shared -O2 -finput-charset=UTF-8 -fexec-charset=GBK ^
::   -o act8qol.dll act8qol.c -luser32 -lgdi32 -lws2_32 -lmsimg32 -static-libgcc
```

产物 `act8qol.dll` 放到 `Client\`（连同 `qol.ini` / `qol_db.txt` / `qol_bg.bmp` / `qol_abyss.bmp` / `evt_art\`）与 `105度游戏管家\`。仅 V1.0 使用，V 版不含管家。

## 分发策略（重要）

客户端完整资源约 2.2 GB（`ImagePacks2` / `SoundPacks` / `Music` / `Video` / `fonts` 等），**不入库**，通过 GitHub Releases 的附件分发，采用「一份基础包 + 两份覆盖包」省去一半重复下载。客户端压缩包内统一带 `Client/` 顶层目录，解压到发布根目录即可：

1. **`Client-Base.7z.001` ~ `.003`**（3 卷，共约 1.17 GiB 压缩 / 2.13 GB 原始，1,354 个文件，每卷 480 MiB）——两版字节完全一致的公共文件（资源包、根目录运行库、`start/`、`fonts/` 等），只上传一份；
2. **`V-Overlay.7z`**（约 69 MiB）——V 版差异覆盖包（V 版的 `DNF.exe` / `Script.pvf` / `version.dll` + 2 个差异 NPK）；
3. **`V1.0-Overlay.7z`**（约 96 MiB）——V1.0 版差异覆盖包（V1.0 版的 `DNF.exe` / `Script.pvf` / `version.dll` + 2 个差异 NPK，以及 `act8qol.dll` / `qol.ini` / `qol_db.txt` / `qol_bg.bmp` / `qol_abyss.bmp` / `evt_art/` 等 QoL 素材）。

打包与校验脚本见 `tools/package.ps1`（按两版 Client 逐文件 SHA-256 自动分类，解压重建后与完整发布包逐字节一致），产物附 `SHA256SUMS.txt`。本仓库 `releases/` 内已含服务端、网页 GM、登录器与客户端补丁，`Server` 与 `Script.pvf`、`DNF.exe` 等大文件走 Git LFS。

## 下载与安装

- **V（原版净化版）**：在 [v0-vanilla 发布页](../../releases/tag/v0-vanilla) 下载 `Client-Base.7z.001` ~ `.003`（三卷需放在同一目录）、`V-Overlay.7z` 与 `SHA256SUMS.txt`，另取仓库 `releases/V/`（服务端 + GM + 登录器）。
- **V1.0（自研扩展版）**：在 [v1.0-mod 发布页](../../releases/tag/v1.0-mod) 下载 `V1.0-Overlay.7z` 与 `SHA256SUMS.txt`，基础包共用 [v0-vanilla 发布页](../../releases/tag/v0-vanilla) 的 `Client-Base.7z.001` ~ `.003`（只上传一份），另取仓库 `releases/V1.0/`（服务端 + GM + 登录器 + 105度游戏管家 + 商店创意工坊）。

安装步骤：

1. 下载后先用 `SHA256SUMS.txt` 校验文件摘要；
2. 将 `Client-Base.7z.001` ~ `.003` 放在同一目录，用 7-Zip 打开 `.001` 解压到发布根目录，得到 `Client/` 目录（7-Zip 会自动拼接其余分卷）；
3. 再将对应版本的 Overlay 压缩包解压到同一发布根目录，覆盖 `Client/` 内的差异文件；
4. 启动登录器，如未自动识别客户端目录，手动指向解压出的 `Client` 文件夹即可。

详细操作见 `docs/V/发布版V_GM操作说明与已知问题.md` 与两版《创作之路》。

## 指纹（发布版 V / V1.0）

| 文件 | V | V1.0 |
|---|---|---|
| Server exe | 55,576,917 B · `309D7A088C00EB04559C2FE532FA71EE` | 55,680,224 B · `8BC112137D427A9110093E4F8F012F34` |
| Script.pvf | 94,581,572 B · `0847414E647863B8CD9D4D6013AFF0E3` | 94,864,896 B · `7C2EDCF90FEF09E9D39D803C2A66D1BB` |
| DNF.exe | 23,119,224 B · `086E16E7F32A67895A72FB08A8172C85` | 23,119,224 B · `7E2974E3E8FD0022941FC334B2DDC0DB` |
| 玩家联机版登录器 | 83,456 B · `9EF8A9B7DC30F3589D9B707489FB6F02` | 83,456 B · `AA4F1D7E83A6A5C3F1CF73D3E2BC7183` |
| 万能一键登录器 | 135,168 B · `43FC41A1E59FB3B45FCF1AF578AB57AF` | 161,280 B · `C9C50F8280D3018C9962F9DE830BE6FD` |
| 105度游戏管家 `act8qol.dll` | — | 319,063 B · `D6B637D28D9FF9CF45563324FEB4DFAB` |
| 空库 sqlite | 720,896 B · `5A3D5C6D6E065BA466BA307B41804A35` | 774,144 B · `35E33A0A097154B007641D85F15484BA` |

## 许可与免责声明

- 本项目为 ACT8 客户端脱壳与服务端模拟的**技术研究 / 存档 / 教学**用途整理，供学习网络协议、二进制逆向与自建私有环境交流。
- 相关素材、程序、界面、数值等的著作权归原权利人所有；请勿用于任何商业运营、对外公开服务器或侵犯他人权益的用途。
- 仓库内默认不包含玩家存档、测试账号（`accounts=0`）与运行日志；使用前请自行确认所在地法律法规。

> 许可证文件如需要，请在 `LICENSE` 或 `THIRD_PARTY_NOTICES.md` 中补充后再发布。
