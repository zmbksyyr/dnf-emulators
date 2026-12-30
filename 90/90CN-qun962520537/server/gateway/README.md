# PurpleMagic 玩家网关与自建发布源

Mo90Gateway 提供登录、注册、角色登录前的声明确认、内辅转发、公告与下载。玩家使用公网 HTTPS 直连，管理员使用私有端口。示例中的 203.0.113.10 必须换成自己的公网 IPv4。

| 入口 | 服务边界 |
| --- | --- |
| https://203.0.113.10:18084 | 登录器连接的玩家接口、签名公告、更新包和已发布资源 |
| http://127.0.0.1:18081/admin/ | Hub 独立管理页，用专属发布口令登录 |
| http://127.0.0.1:18082/console/ | GMService 的原生工作台，使用 GM 登录令牌 |
| http://127.0.0.1:18080 | 游戏账号服务，网关只转发明确允许的玩家请求 |

GM 的公告、下载源和连接设置由 GMService 验证会话、来源与写入凭据后，经私有服务凭据转发到 18081。安装包上传和发布确认只在 Hub 独立管理端办理。内辅使用玩家授权，网关仅向 /api/assist 保留玩家 Authorization。玩家入口不会代理 GM、后台管理或私有 Hub 路径。

## 1. 构建与目录

以下 Linux 和 Bash 示例均从服务端仓库 `90CN-qq962520537` 根目录执行。游戏和 MySQL 的准备见 [游戏服务说明](../deploy/README.md)。启用 GM 时，先在[登录器、GM 和内辅仓库](https://github.com/MoKE-S/launcher-gm-qq962520537)构建 [GM 网页](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/web/README.md) 并准备 [GM 索引和管理配置](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md)，确保私有目录中已生成 gm/management.json。使用 Go 1.26.5 及项目依赖。生成公开配置的示例还会用到 Python 3、OpenSSL 1.1.1 或更高版本、jq 与 GNU coreutils。

后续换版见[更新与回退](../../部署说明.md#6-更新与回退)。按[完整部署流程](../../部署说明.md)运行过 `sh build-server.sh "$private/bin"` 的部署者可跳过下方 `go build` 一行。两套仓库共用 `$HOME/mo90-private`，网页保留在 `launcher-gm-qq962520537/gm/web/dist`。

~~~bash
umask 077
private="$HOME/mo90-private"
mkdir -p "$private/bin" "$private/hub" "$private/release"
(cd server/gateway && go build -mod=readonly -trimpath -o "$private/bin/Mo90Gateway" ./cmd/playergateway)
cp -n server/gateway/config/gateway.example.json "$private/gateway.json"
~~~

选用一个模板并将副本命名为 gateway.json。网关以该文件所在目录为基准解析相对路径，已有配置请先核对再修改。

| 模板 | 适用范围 |
| --- | --- |
| [gateway.example.json](./config/gateway.example.json) | 启用玩家接口、GM 私有端、原生 Hub 与签名发布 |
| [gateway-no-hub.example.json](./config/gateway-no-hub.example.json) | 游戏和 GM 管理联调，省略 Hub 及签名发布 |
| [player-only.example.json](./config/player-only.example.json) | 仅玩家转发和指定文件。无需 GM 配置和管理表 |

## 2. 建立独立的签名与访问凭据

生成 Hub 密钥和签名配置的步骤仅适用于完整模板。三种模板均需完成下方的公网配置。每套新部署首次创建一次。签名私钥和发布口令须保存在源码和发布目录之外。下面的命令不会覆盖已有私钥或凭据文件。将 mo90-assets 指向本次服务端配套的独立客户端副本，文件名按实际大小写填写。

~~~bash
(
  set -eC
  umask 077
  assets="$HOME/mo90-assets"
  hub="$private/hub"
  openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 > "$hub/signing.pem"
  openssl pkey -in "$hub/signing.pem" -pubout > "$hub/public.pem"
  openssl rand -hex 32 > "$hub/admin-token"
  exe=$(sha256sum "$assets/DNF.exe")
  pvf=$(sha256sum "$assets/Script.pvf")
  jq --rawfile public "$hub/public.pem" --arg exe "${exe%% *}" --arg pvf "${pvf%% *}" \
    '.UpdatePublicKey=$public | .ExeSha256=$exe | .PvfSha256=$pvf' \
    server/gateway/config/profile.example.json > "$hub/profile.json"
)
~~~

### 配置公网入口

先按 [游戏服说明第 3 节](../deploy/README.md) 填写 game.env。以下命令在玩家网关停止期间执行。已有环境从回环迁移时直接输入自己的公网 IPv4 作为最后一个参数，保留原有的签名密钥、凭据和发布状态，跳过上面的初始化步骤。

~~~bash
private="$HOME/mo90-private"
source "$private/game.env"
python3 -B server/deploy/configure-public.py "$private" "$MO90_PUBLIC_IPV4"
~~~

脚本将玩家网关绑定到 0.0.0.0:18084，写入 game.env 的公网 IPv4。启动或重启游戏服务前重新载入该文件。网关使用 tls/player.crt 和 tls/player.key。已有证书须匹配该公网 IP。两者均不存在时，脚本生成带 IP SAN 的独立自签证书，有效期为 365 天。请在到期前更新证书和客户端指纹。无需把证书安装到玩家系统信任库。

完整模板的 [profile.json](./config/profile.example.json) 由脚本写入公网 ApiUrl、同源 SettingsUrl、叶证书 DER 的 SHA-256 指纹、GameHost 和引导端口 17001。ChannelServerId 设为 0。更改频道编号后，将新版 hub/profile.json 同步到测试登录器旁。已有 Hub 的连接信息发生变化时，脚本同步修改已发布配置、同源资源地址和证书指纹，递增发布序号，保留原签名密钥及 EXE、PVF 摘要。证书或地址变更后须将新的 hub/profile.json 通过受信任的渠道交付客户端，放到墨客登录器.exe 同级。旧入口的连接配置无法自动建立对新证书的信任。

玩家只需要公开的 hub/profile.json。严禁分发 tls/player.key、signing.pem、admin-token、game.env、gateway.json、完整 hub 目录或 gm 目录。管理端始终绑定回环地址。

## 3. 初始化与启动

先运行独立的游戏服务，让它完成建表。GM 模板首次使用时再初始化管理表。此步骤会写独立的本地数据库。仅玩家模板跳过这一条。

~~~bash
private="$HOME/mo90-private"
"$private/bin/Mo90Gateway" -config "$private/gateway.json" -init-management-schema
~~~

启用 GM 时，按二号仓库的 [GM 服务说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md) 在独立终端启动 GMService。另开终端回到服务端仓库，执行以下命令启动玩家网关。只需让网关进程继承代理凭据和本次启用的 Hub 发布口令。

~~~bash
private="$HOME/mo90-private"
source "$private/game.env"
unset DNFBRIDGE_PLAYER_ADMIN_SECRET DNFBRIDGE_ACCOUNT_API_DSN MO90_GM_PASSWORD
export MO90_HUB_ADMIN_TOKEN="$(cat "$private/hub/admin-token")"
"$private/bin/Mo90Gateway" -config "$private/gateway.json"
~~~

未用 Hub 的模板省去导出 MO90_HUB_ADMIN_TOKEN 的一行。若在私有配置中设置 admin_token_sha256，则使用该哈希校验发布口令。请为 Hub 独立生成不少于 32 字节的随机口令。它不与 GM 登录、游戏管理、玩家代理或服务间令牌共用。

登录器从 `/launcher/v2/bootstrap.json` 获取当前发布信息。公告通过 GM 工作台或 Hub 管理页发布。管理页会保存历史公告，登录器只下载当前发布窗口。需要发布新版登录器时在 Hub 管理页上传配套 ZIP，版本号须递增，文件位于 ZIP 根目录。签名发布后通过 /launcher/v2/bundles/<sha256>.zip 下载。release/ 只给原生历史入口使用，按需放入 settings.json、release.json、MokeLauncher.exe、版本化便携包或配套校验文件，不在这里存放任何私有材料。

## 4. 自建内容源

资源发布使用原生 stable 或 preview 清单。下载源公钥用于核对资源清单，Hub 的签名公钥用于核对玩家启动文档。二者可独立管理。下面示例为与玩家网关同源的公网下载服务准备独立的资源密钥和首份最小清单，包含配套的 DNF.exe 与 Script.pvf。请仅发布自己有权分发的内容。清单保存前请勿切换客户端或修改文件。

~~~bash
(
  set -eC
  umask 077
  hub="$private/hub"
  assets="$HOME/mo90-assets"
  stage="$hub/state/channels/stable"
  blobs="$hub/state/content-blobs"
  mkdir -p "$stage" "$blobs"
  openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 > "$hub/content-signing.pem"
  openssl pkey -in "$hub/content-signing.pem" -pubout > "$hub/content-public.pem"
  for name in DNF.exe Script.pvf; do
    file="$assets/$name"
    hash=$(sha256sum "$file")
    hash=${hash%% *}
    size=$(stat -c %s "$file")
    cp -n -- "$file" "$blobs/$hash"
    jq -n --arg path "client/$name" --arg hash "$hash" --argjson len "$size" \
      '{Path:$path,Length:$len,Sha256:$hash,Downloadable:true,Compression:""}'
  done | jq -cs '{Format:1,Product:"YKCN90",Channel:"stable",Version:"1.0.0",Sequence:1,Files:.}' > "$stage/manifest.json"
  openssl dgst -sha256 -sign "$hub/content-signing.pem" "$stage/manifest.json" > "$stage/manifest.sig"
  openssl base64 -A -in "$stage/manifest.json" > "$stage/payload.txt"
  openssl base64 -A -in "$stage/manifest.sig" > "$stage/signature.txt"
  jq -n --rawfile Payload "$stage/payload.txt" --rawfile Signature "$stage/signature.txt" \
    '{Payload:$Payload,Signature:$Signature}' > "$stage/manifest.signed.json"
)
~~~

在 Hub 管理页或 GM 下载源设置里新增来源，ID 可用 public，地址填公开配置中的 ApiUrl（如 https://203.0.113.10:18084），证书指纹填同一配置中的 CertificateSha256，公开密钥填 content-public.pem 的全文。启用并保存后，在 Hub 管理页选择 stable 检查兼容性，核对候选内容，再确认发布。保存来源本身不会对玩家发布。相同来源和频道的后续发布复用资源密钥，递增 Sequence 并重新签名。资源清单与下载源使用同一套发布配置。公开入口只提供当前清单中允许下载的 /blobs/<sha256>。

自管 HTTPS 来源按原协议提供 /channels/stable/manifest.signed.json 或 /channels/preview/manifest.signed.json 和配套资源。与公网玩家入口完全相同的来源直接读取私有目录中的清单。OpenList 和百度下载适配器默认关闭。启用时分别配置自己的访问凭据文件和资源映射。仅在明确配置可信的 HTTPS renew_endpoint 后才会向该服务提交百度刷新凭据。可选的 QQ 绑定机器人使用独立的回环 qq_bot_listen 及专用 MO90_QQ_BOT_TOKEN，玩家入口不接收机器人请求。
