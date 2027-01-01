# 墨客 GM 控制台网页

[入口](./src/App.tsx)沿用 PurpleMagic 的 React 工作台。GMService 提供网页、会话与管理接口。默认入口为 `http://127.0.0.1:18082/console/`。远程管理请按[桌面端连接说明](../desktop/README.md#直接连接远端管理服务)操作，网页构建产物无需随玩家包分发。

## 从源码构建

若已运行仓库根目录的 `Build.ps1 -Part gm` 或 `-Part all`，可以把输出目录下的 `gm/web/dist/` 完整复制到部署机二号仓的 `gm/web/dist/`。需要单独构建时，请使用 Node.js 22.12 或更高的兼容版本，在 `gm/web` 目录运行以下命令。

```sh
npm ci
npm run build
```

构建脚本先由 TypeScript 检查源码，再由 Vite 生成 `dist/`。保留本仓库的 `gm/web/dist/`，其中应有 `index.html`、`assets/` 和 `brand/`。按[管理服务说明](../services/README.md)在本仓库根目录运行 `gm/services/prepare.sh`，使 GMService 的 `webRoot` 指向这个目录。游戏服、玩家网关和 GM 后台共用同一私有目录。

开发时 `npm run dev` 在 `127.0.0.1:8778` 启动 Vite。开发代理只转发 `/api` 到本机 `127.0.0.1:18082`。正式使用时由 GMService 直接提供 `/console/` 下的构建产物。设备访问凭证由管理员在登录界面输入，构建环境不需要任何访问凭证。

## 热更新

生效时间和奖励计算见[热更新说明](../热更新说明.md)。

- [深渊掉落](./src/pages/AbyssDrop.tsx)使用 `/api/v1/hot-update/abyss-drop`。可配置全局倍率、各难度碎片数、史诗件数池、史诗之路次数和副本独立覆盖。副本 ID 是正整数，最多保存 512 个覆盖项。删除覆盖后恢复使用全局配置。
- [团本配置](./src/pages/RaidReward.tsx)使用 `/api/v1/hot-update/raid-config`。安图恩、卢克和超时空之战独立配置人数、翻牌限制、开放日、时段和奖池。切换团本时草稿保留在当前页面，保存时一次提交完整的三份配置。离开页面前请先保存。
- [配置读写模块](./src/api/hot-update.ts)通过工作台的 [HTTP 客户端](./src/api/http.ts)读取和保存。GET 返回的 `data` 包含 `revision` 和 `config`。POST 携带这两个字段及当前会话的 CSRF 令牌、幂等键。相同草稿在响应丢失后重试会沿用原幂等键。遇到版本冲突，先记下本地修改，再刷新获取新版本。

[功能与接口](../desktop/功能与接口.md)列出工作台入口及主要源码。[第三方说明](./THIRD_PARTY_NOTICES.md)保留工作台与依赖的许可信息。