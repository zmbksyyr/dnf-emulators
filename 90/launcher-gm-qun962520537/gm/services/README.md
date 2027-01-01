# 本地 GM 管理服务

GMService 在本机提供工作台网页，默认入口为 `http://127.0.0.1:18082/console/`。GMService 负责登录与物品目录查询。角色、账号、邮件等业务由 Mo90Gateway 的私有管理端处理。公告、下载源和连接设置使用同一工作台会话，另由私有 Hub 发布。完整接口见[功能与接口](./功能与接口.md)。

首次部署先看[两个仓库的交接顺序](../../README.md#首次部署顺序)。二号仓根目录 `Build.ps1 -Part gm` 只构建 Windows 桌面端和网页。请在部署机按本页第 1 节另行构建 `GMService` 和 `gmindex`。已有服务更换管理员电脑时，直接准备[管理端文件](../../OPERATIONS.md#4-gm-文件交接)，保留服务器现有配置及状态。

| 服务 | 默认地址 | 职责 |
|---|---|---|
| 游戏服务管理接口 | 127.0.0.1:18080/api/game/admin | 已授权的游戏操作 |
| Mo90Gateway 私有端 | 127.0.0.1:18081 | 管理事务和 Hub 内部转发 |
| GMService | 127.0.0.1:18082/console/ | 登录、会话、工作台和业务转发 |
| GMService 私有目录 | 127.0.0.1:18083 | 物品、职业和任务定义 |
| Mo90Gateway 玩家端 | 网关配置中的公网 HTTPS 入口，示例端口 `18084` | 登录器接口和已批准的公开发布内容 |

远程管理只需通过受信任的隧道访问服务器回环端口 18082。玩家通过公网连接，不需要 GM 会话。

## 管理员与部署人员的分工

- **部署人员** 先准备游戏服务与数据库，构建管理服务和网页，再从配套 PVF 建立索引。按下文顺序启动 GMService 和网关，向已授权的管理员单独交付当前 GM 访问 Token。
- **管理员** 在可信设备上使用 [MokeGM 桌面端](../desktop/README.md)。内置远程连接须保留[配套 PortableGit 和连接配置](../desktop/README.md#准备-portablegit)。服务器 SSH 密码用来建立转发，工作台登录使用当前 GM 访问 Token。管理员电脑无需重复部署服务。
- **发布人员** 通过发布服务管理更新包。工作台中的公告与来源设置只维护已接入的发布来源和连接。

## 1. 准备程序与工作台

从本仓库根目录构建 [GMService 和 gmindex](../backend/cmd/)，需要 Go 1.26.5。使用与游戏服务相同的私有目录。Windows 和 Linux 的命令分别如下。

Linux 和 Bash 示例使用与[游戏服部署](https://github.com/MoKE-S/90CN-qq962520537/blob/main/server/deploy/README.md)一致的独立目录。

~~~bash
umask 077
private="$HOME/mo90-private"
sh gm/services/build.sh "$private/bin"
~~~

Windows 使用 PowerShell。请预先限制私有目录的访问权限，只授予维护者及运行账号所需的访问权。

~~~powershell
$private = Join-Path $HOME 'mo90-private'
$bin = Join-Path $private 'bin'
.\gm\services\Build.ps1 -OutputDirectory $bin
~~~

### 安装 GM 网页

先把整仓构建输出的 `gm/web/dist/` 完整复制到部署机二号仓的 `gm/web/dist/`。也可按[GM 网页构建步骤](../web/README.md)，直接在部署机二号仓的 `gm/web` 目录运行 `npm ci` 和 `npm run build`。任选一种方式，保留 `dist/index.html`、`dist/assets/`、`dist/brand/` 及其他产物。准备脚本会按二号仓的位置记录绝对路径。

请先安装网页，再生成下节的私有配置。`GMService` 运行期间会从 `gmservice.json` 中的 `webRoot` 读取网页文件，迁移网页目录时请同步更新该路径。

## 2. 建立私有配置和 PVF 索引

仅首次准备时提供以下值。首次的 gm 私有子目录必须尚未创建，准备程序会自行建立。确保本地副本与游戏服务使用相同的 Script.pvf。

| 环境变量 | 用途 |
|---|---|
| DNFBRIDGE_ACCOUNT_API_DSN | 与游戏相同的本地 MySQL 连接串。需指定数据库、启用 parseTime=true 并禁用 multiStatements |
| DNFBRIDGE_PLAYER_ADMIN_SECRET | 游戏管理接口的独立凭据，与游戏进程一致，至少 32 字节 |
| MO90_GM_PASSWORD | GM 初始登录令牌，使用独立随机值，至少 32 字节，与数据库口令和服务密钥分开 |

**首次打开桌面端不会自动生成或展示访问 Token。** `MO90_GM_PASSWORD` 的值由部署人员在首次准备时提供。请先在受保护的凭据管理器中生成并保管独立随机值，再通过下方方式提供给准备程序。使用已有环境时直接取得当前有效的访问 Token。重新打开桌面程序、重新解压或单独修改终端环境变量不会轮换现有令牌。

在 Bash 终端载入本地游戏服务使用的 game.env，交互输入预先生成并妥善保存的独立 GM 令牌。准备过程会生成 gm/gmservice.json 和 gm/management.json，分别供 GMService 与 Mo90Gateway 使用。

~~~bash
private="$HOME/mo90-private"
source "$private/game.env"
IFS= read -r -s -p '输入 GM 初始登录令牌 ' MO90_GM_PASSWORD
printf '\n'
export MO90_GM_PASSWORD
sh gm/services/prepare.sh "$private/bin" "$private/gm" "$HOME/mo90-assets/Script.pvf"
unset MO90_GM_PASSWORD DNFBRIDGE_ACCOUNT_API_DSN DNFBRIDGE_PLAYER_ADMIN_SECRET DNFBRIDGE_PLAYER_PROXY_SECRET
~~~

Windows 下通过本机受保护的环境提供同样的三个变量后执行以下命令。

~~~powershell
$private = Join-Path $HOME 'mo90-private'
$bin = Join-Path $private 'bin'
$state = Join-Path $private 'gm'
.\gm\services\Prepare.ps1 -Bin $bin -State $state -Pvf (Join-Path $HOME 'mo90-assets/Script.pvf')
~~~

准备脚本使用 [控制台模板](./gmservice.example.json) 和 [私有管理模板](../backend/config/management.example.json)。它计算 PVF 哈希，为双向私有访问生成独立凭据，创建本地索引并执行离线配置检查。此步骤不连接数据库。默认账号表为 mo90_web_accounts，游戏表配置前缀为 dnf，实际表名以 dnf_ 开头。管理配置持有数据库和游戏凭据，请勿放入网页、登录器或更新包。

## 3. 启动

确认一号仓游戏进程完成本地数据库初始化。按[网关说明](https://github.com/MoKE-S/90CN-qq962520537/blob/main/server/gateway/README.md)准备 `gateway.json`、Hub 签名材料和管理表。用本次生成的 `gm/management.json` 对接网关私有管理端，GMService 使用同一批的 `gm/gmservice.json`。先启动 GMService，再在另一个终端启动 Mo90Gateway。以下是 GMService 的前台启动命令，按部署平台选择一组。

~~~bash
private="$HOME/mo90-private"
"$private/bin/GMService" -config "$private/gm/gmservice.json"
~~~

Windows 下的 GM 启动命令为

~~~powershell
$private = Join-Path $HOME 'mo90-private'
& (Join-Path $private 'bin/GMService.exe') -config (Join-Path $private 'gm/gmservice.json')
~~~

随后按网关说明启动 Mo90Gateway。浏览器或桌面端打开 http://127.0.0.1:18082/console/，首次使用时输入部署时设置的访问 Token，轮换过的环境使用最新值。管理设备与服务器分开时请先按[远程管理步骤](../desktop/README.md#直接连接远端管理服务)建立连接。工作台通过 GET /api/v1/capabilities 获取会话状态和可用权限。GET /api/status 仅供手工诊断。默认 scanEnabled 关闭。独立 Hub 管理界面在 http://127.0.0.1:18081/admin/，使用专属发布口令。仅启用完整模板时可管理公告和下载源。

## 按现象排查

| 现象 | 先看哪一处 |
| --- | --- |
| 准备阶段提示状态目录已存在 | 准备程序用于新建环境。已有服务用原 `gmservice.json` 启动。迁移时保留原私有配置及状态，切勿把删除状态目录当成重置 Token 的步骤。 |
| 准备阶段提示初始凭据不符合要求 | 两个独立凭据都至少 32 字节，初始 Token 必须与游戏管理凭据、数据库口令各不相同。使用同一个受保护的终端环境提供准备参数。 |
| 管理页面连接失败 | 先看 GMService 是否监听配置的回环端口，再核对桌面端连接方式和 `publicOrigin`。管理端口与玩家入口的作用不同。 |
| 页面能打开，提交操作时出现同源错误 | 比对浏览器地址与 `publicOrigin` 的协议、主机和端口。回环地址与 `localhost` 在浏览器中属于不同来源。 |
| 能登录但查询账号、操作角色或发邮件失败 | 核对 Mo90Gateway 私有管理端是否启动、是否使用同一次准备生成的 `management.json`，以及它指向的游戏区和数据库。 |
| 物品、任务或职业定义不匹配 | 核对 GMService 当前读取的 `webRoot` 和索引路径，确保索引来自在用的 `Script.pvf`。切换 PVF 时连同配套索引一起切换。 |
| 仅公告或下载来源不可用 | 核对私有 Hub 和所用发布模板是否支持相应操作。控制台登录成功只说明 GM 会话可用。 |
| 修改了深渊或团本但当前战斗没变化 | 看[热更新生效时机与常见误区](../热更新说明.md)。深渊从下一次结算读取，已开团的攻坚战保留原规则。 |

## 会话与维护

- 原生令牌轮换会使旧令牌、活动会话和记住连接的会话全部失效。新令牌仅在本次操作中显示，请立即保存，随后工作台用新令牌重新登录。轮换结果保存在 sessions.json.token.json，审计记录保存在 sessions.json.token.json.audit.jsonl。备份和迁移时应保留凭据状态、会话和队列的一致性。
- 浏览器的协议、主机与端口须匹配 publicOrigin。启用自管 HTTPS 时请同时设置私有配置的 tlsCertificate、tlsKey 和 publicOrigin，并同步桌面端访问地址。
- 工作台只通过 GM 会话访问业务接口。公告、下载源和连接设置保留原生的同源与 CSRF 检查。GM 工作台无权上传登录器包或确认新的资源发布。深渊与团本热更新另走受保护的业务路由。
- PVF 变更时应使用新的私有工作目录建立配套索引，并同步更新游戏、管理端和签名发布配置。将私有状态保存在源码树外，只允许受信的本机账号访问。
