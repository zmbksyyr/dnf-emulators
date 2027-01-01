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

按[完整部署流程](../../部署说明.md)运行过 `sh build-server.sh "$private/bin"` 的部署者可跳过下方的 `go build`。两套仓库共用 `$HOME/mo90-private`，网页保留在 `launcher-gm-qq962520537/gm/web/dist`。已有部署仅换 PVF 时，从[准备新索引](../../部署说明.md#现有部署原地更换-pvf)开始，再执行[迁移兼容配置](#已有部署迁移兼容配置)和[原生发布](#在原生-hub-确认发布)。已有密钥与管理表不需要重新生成。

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

冷启动时先等游戏服和 GM 真正[就绪](../../部署说明.md#冷启动与服务就绪)，再等玩家 HTTPS 的 `/api/status`、`/launcher/v2/bootstrap.json` 及回环管理页正常响应。原生 Hub 按请求签发当前启动文档。已有部署若刚更换兼容配置，请在第 4 节正式发布完成前保持玩家入口关闭。

公告通过 GM 工作台或 Hub 管理页发布。管理页保存历史公告，登录器只下载当前发布窗口。发布新版登录器时在 Hub 管理页上传配套的完整应用 ZIP，版本号须递增，文件位于 ZIP 根目录。签名发布后通过 `/launcher/v2/bundles/<sha256>.zip` 下载。`release/` 只用于原生历史入口，按需放入公开的 `settings.json`、`release.json`、`MokeLauncher.exe`、版本化便携包或配套校验文件。不要放入私有材料。

## 4. 自建内容源

本节使用开源版原生 Hub 的签名、候选检查与确认发布流程。完整模板将 `gateway.json` 中的 `launcher_hub.profile_file` 解析到 `hub/profile.json`，`launcher_hub.data_dir` 解析到 `hub/state`。示例使用 `stable`、同源下载和已经配套的 `DNF.exe`。只分发自己有权提供的资源。

| 入口 | 正确顺序 |
| --- | --- |
| 首次部署 | 按第 1 至 3 节初始化并启动，创建一次[资源签名密钥](#首次准备资源签名密钥)，再生成清单 |
| 原服更换 PVF | [生成索引并停服切换](../../部署说明.md#现有部署原地更换-pvf)，在网关停止时[迁移兼容配置](#已有部署迁移兼容配置)，再启动服务并签发清单 |
| 相同 PVF 重新发布 | 原有两份兼容配置和文件已匹配时，直接用原密钥[生成更高序号的清单](#生成只下载-pvf-的清单) |

### 已有部署迁移兼容配置

`hub/profile.json` 保存本服批准的兼容配置。`hub/state/state.json` 的 `published.profile` 是已经发布的配置。网关会对比两者的公钥、站点、证书指纹、客户端类型、注册配置和 EXE、PVF 摘要。只改一份会触发 `approved profile changed: migrate publication state explicitly`。只替换清单则会在候选检查时遇到兼容性不符。

以下命令承接[停服切换步骤](../../部署说明.md#停服并切换配置)。在原 Bash 终端继续，`batch` 为那次生成的私有目录。保持网关停止，玩家入口继续关闭。若另开终端，先将 `batch` 设为本次维护记录中的原路径。示例先比对停服快照，防止把维护期间另一次发布覆盖掉。已有配置冲突时先找回同一批的有效状态。

~~~bash
(
  set -euo pipefail
  umask 077
  : "${batch:?请指定本次停服备份目录}"
  private="$HOME/mo90-private"
  hub="$private/hub"
  old="$batch/old"
  new="$batch/new"
  profile="$hub/profile.json"
  state="$hub/state/state.json"
  cmp -s "$old/profile.json" "$profile"
  cmp -s "$old/state.json" "$state"
  h=$(sha256sum "$HOME/mo90-assets/Script.pvf" | cut -d' ' -f1)
  exe=$(sha256sum "$HOME/mo90-assets/DNF.exe" | cut -d' ' -f1)
  test "$h" = "$(cat "$new/pvf.sha256")"
  jq -e --slurpfile cfg "$profile" --arg exe "$exe" '
    .published.profile as $p | $cfg[0] as $c |
    ($p.UpdatePublicKey == $c.UpdatePublicKey) and
    ($p.CertificateSha256 == $c.CertificateSha256) and
    ($p.ApiUrl == $c.ApiUrl) and ($p.ExeSha256 == $c.ExeSha256) and
    (($c.ExeSha256 | ascii_downcase) == $exe) and
    ($p.PvfSha256 == $c.PvfSha256) and
    ((.published.sequence | type) == "number")
  ' "$state" >/dev/null
  jq --arg h "$h" '.PvfSha256=$h' "$profile" > "$new/profile.json"
  jq --arg h "$h" '
    .published.profile.PvfSha256=$h |
    .published.sequence += 1 |
    .published.content=null
  ' "$state" > "$new/state.json"
  install -m 600 "$new/profile.json" "$profile"
  install -m 600 "$new/state.json" "$state"
)
~~~

只更新两份配置中的 PVF 摘要。旧的 `published.content` 仍指向旧文件，先解除这一关联，待管理页批准新候选后由 Hub 重写。此阶段的启动文档没有可下载内容，不能分发给玩家。这里的多文件替换依靠停服窗口保持一致，任意一步失败都应保留备份，恢复成套文件后再启动。

**保留原有信任关系。** 不重新生成 `signing.pem`、`public.pem`、`UpdatePublicKey`、资源密钥、TLS 证书或管理凭据。保留来源、公告、登录器版本、渠道历史和会话。按[冷启动顺序](../../部署说明.md#冷启动与服务就绪)启动游戏服、GMService 和网关，等服务就绪后继续，仍不开放玩家流量。

### 首次准备资源签名密钥

资源清单由来源方使用 `content-signing.pem` 签名，Hub 根据来源登记的 `content-public.pem` 验签。登录器通过 `profile.json` 中的 `UpdatePublicKey` 验证 Hub 发出的启动文档。两组密钥用途不同。已有来源直接复用对应文件，跳过本段。若登记的是其他位置的已有资源公钥，应使用其配对的原私钥。

~~~bash
(
  set -eC
  umask 077
  hub="$HOME/mo90-private/hub"
  test ! -e "$hub/content-signing.pem"
  test ! -e "$hub/content-public.pem"
  openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 > "$hub/content-signing.pem"
  openssl pkey -in "$hub/content-signing.pem" -pubout > "$hub/content-public.pem"
)
~~~

### 生成只下载 PVF 的清单

原生协议要求清单至少有两项，且必须能与本服批准的 EXE 和 PVF 配对。`client/DNF.exe` 提供实际长度和摘要，`Downloadable=false`，不上传 EXE 的下载文件。`client/Script.pvf` 使用 `Downloadable=true`，只将这个文件按摘要保存到 `content-blobs/`。不匹配的 EXE 应由玩家从已授权的配套客户端恢复。

发布的新清单会整体替换当前游戏资源列表。如果仍需向新玩家分发以前的 NPK 或其他资源，需在同一清单中保留这些合法条目与相应文件。以下最小示例适用于玩家已有完整基础资源的场景。

| 字段 | 如何递增 |
| --- | --- |
| `published.sequence` | Hub 的启动文档序号。迁移兼容配置时加一，管理页确认发布后由 Hub 再加一。公告等独立变化也会影响此值 |
| 清单 `Sequence` | 按来源 ID 与频道分别维护。示例读取 `sourceSequences["public:stable"]` 后加一，首次从 1 开始。`sourceDigests` 由 Hub 在发布时更新 |
| 清单 `Version` | 管理页可读版本标签。按本服发行习惯填写。它与登录器应用 ZIP 的版本号各自管理 |

在新 Bash 终端也可以执行。`source_id` 与 `channel` 必须和管理页实际选择一致。已有部署沿用原 ID。若有多份待发清单，先确定最高已用序号，避免并行操作产生同号不同内容。暂停其他发布和来源变更。

~~~bash
(
  set -euo pipefail
  umask 077
  hub="$HOME/mo90-private/hub"
  assets="$HOME/mo90-assets"
  data="$hub/state"
  state="$data/state.json"
  source_id=public
  channel=stable
  stage="$data/channels/$channel"
  blobs="$data/content-blobs"
  mkdir -p "$stage" "$blobs"
  work=$(mktemp -d "$stage/.build.XXXXXXXX")
  seq=$(jq -er --arg k "$source_id:$channel" '(.sourceSequences[$k] // 0) + 1' "$state")
  version="1.0.$seq"
  exe=$(sha256sum "$assets/DNF.exe" | cut -d' ' -f1)
  pvf=$(sha256sum "$assets/Script.pvf" | cut -d' ' -f1)
  ebytes=$(stat -c %s "$assets/DNF.exe")
  pbytes=$(stat -c %s "$assets/Script.pvf")
  test "$ebytes" -gt 0
  test "$pbytes" -gt 0
  jq -e --slurpfile cfg "$hub/profile.json" --arg exe "$exe" --arg pvf "$pvf" '
    all([$cfg[0], .published.profile][];
      (.ExeSha256 | ascii_downcase) == $exe and (.PvfSha256 | ascii_downcase) == $pvf)
  ' "$state" >/dev/null
  if test ! -e "$blobs/$pvf"; then
    install -m 600 "$assets/Script.pvf" "$blobs/$pvf"
  fi
  test "$pvf" = "$(sha256sum "$blobs/$pvf" | cut -d' ' -f1)"
  jq -n --arg v "$version" --arg ch "$channel" --argjson seq "$seq" \
    --arg exe "$exe" --arg pvf "$pvf" --argjson en "$ebytes" --argjson pn "$pbytes" '
    {Format:1,Product:"YKCN90",Channel:$ch,Version:$v,Sequence:$seq,Files:[
      {Path:"client/DNF.exe",Length:$en,Sha256:$exe,Downloadable:false,Compression:""},
      {Path:"client/Script.pvf",Length:$pn,Sha256:$pvf,Downloadable:true,Compression:""}
    ]}' > "$work/manifest.json"
  openssl dgst -sha256 -sign "$hub/content-signing.pem" \
    -out "$work/manifest.sig" "$work/manifest.json"
  openssl dgst -sha256 -verify "$hub/content-public.pem" \
    -signature "$work/manifest.sig" "$work/manifest.json"
  openssl base64 -A -in "$work/manifest.json" > "$work/payload.txt"
  openssl base64 -A -in "$work/manifest.sig" > "$work/signature.txt"
  jq -n --rawfile Payload "$work/payload.txt" --rawfile Signature "$work/signature.txt" \
    '{Payload:$Payload,Signature:$Signature}' > "$work/manifest.signed.json"
  mv -T "$work/manifest.signed.json" "$stage/manifest.signed.json"
  printf '已暂存 %s %s %s，资源序号 %s\n' "$source_id" "$channel" "$version" "$seq"
)
~~~

采用清单原始字节的 RSA PKCS#1 v1.5 SHA-256 签名。签名后不要再修改 JSON、换行或编码。`manifest.signed.json` 必须是普通文件。已存在的同名资源会校验摘要，若内容损坏，先隔离有问题的文件再按正确版本补齐。生成清单只完成暂存。

### 在原生 Hub 确认发布

1. 在服务器本机打开 `http://127.0.0.1:18081/admin/`，用 Hub 专用凭据登录。首次在“游戏内容来源”登记 ID、显示名称、`profile.json` 的 `ApiUrl`、`CertificateSha256` 和 `content-public.pem` 全文，启用并保存。示例 ID 为 `public`。同源地址只填 HTTPS 源，不加 `/channels` 或其他路径。已有来源优先直接选中。
2. 进入“检查与发布”，选“稳定频道”或对应的预览频道，点“检查签名清单”。核对候选版本和序号、兼容结果、文件总数 2，下载列表只有 `client/Script.pvf`。若出现 `DNF.exe` 下载项，请退回检查 `Downloadable`。修改过来源或重新生成清单后必须重新检查。
3. 确认配套资源兼容，勾选确认框，点击“发布已批准游戏内容”。保存来源和检查候选均不会发布。管理页分别调用 `POST /admin/api/check`、`POST /admin/api/publish`，后者使用本次返回的 `candidateId` 和明确的 `confirmCompatibility=true`。由 Hub 写入当前内容及序号，再对玩家请求签发启动文档。不要用“登录器自身更新”上传 PVF。
4. 管理页的当前发布版本和配置序号应已变化。发生 `source changed; inspect again` 时，重新选择已启用来源并检查。发生 `source sequence rollback/equivocation` 时，按同一来源和频道改用更高序号，重新签名并发布。不要删除历史计数。仅在发布成功后检查实际下载结果。

### 发布后核对与交付

下面在网关主机上按默认的自签 IP 证书及 18084 端口访问本机监听。连接保留 `ApiUrl` 中的服务器身份，核对 HTTPS 证书、Hub 签名和发布状态。使用自有 CA 时将 `--cacert` 指向对应的可信 CA 文件。最后一步流式读取已发布的 PVF，不落地额外副本。

~~~bash
(
  set -euo pipefail
  umask 077
  private="$HOME/mo90-private"
  hub="$private/hub"
  out=$(mktemp -d "$private/pvf-delivery.XXXXXXXX")
  api=$(jq -er '.ApiUrl | rtrimstr("/")' "$hub/profile.json")
  pvf=$(sha256sum "$HOME/mo90-assets/Script.pvf" | cut -d' ' -f1)
  get=(curl --noproxy '*' -fsS --cacert "$private/tls/player.crt" --connect-to '::127.0.0.1:18084')
  "${get[@]}" "$api/api/status" | jq -e '.ok == true' >/dev/null
  "${get[@]}" "$api/launcher/v2/bootstrap.json" > "$out/bootstrap.json"
  jq -jer '.Payload' "$out/bootstrap.json" | base64 --decode > "$out/payload.json"
  jq -jer '.Signature' "$out/bootstrap.json" | base64 --decode > "$out/signature.bin"
  openssl dgst -sha256 -verify "$hub/public.pem" -signature "$out/signature.bin" \
    -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 "$out/payload.json"
  jq -e --arg h "$pvf" --slurpfile st "$hub/state/state.json" '
    .sequence == $st[0].published.sequence and
    .profile.PvfSha256 == $h and .content.sourceSequence == $st[0].published.content.sourceSequence and
    ([.content.files[] | select(.Downloadable)] | length) == 1 and
    any(.content.files[]; .Path == "Script.pvf" and .Downloadable and .Sha256 == $h) and
    any(.content.files[]; .Path == "DNF.exe" and .Downloadable == false)
  ' "$out/payload.json" >/dev/null
  test "$pvf" = "$("${get[@]}" "$api/blobs/$pvf" | sha256sum | cut -d' ' -f1)"
  printf '本批次签名启动文档位于 %s/bootstrap.json\n' "$out"
)
~~~

核对成功后恢复玩家入口，通知玩家打开原登录器检查更新。需要手工补包时，按二号仓 [PVF 升级与手动覆盖](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/OPERATIONS.md#pvf-升级与手动覆盖) 交付匹配的 `Script.pvf`、公开 `profile.json` 和最终签名原文 `.purplemagic/state/standard/bootstrap.json`。这里要用最后下载的完整 `bootstrap.json`，严禁拿解码的 `payload.json`、管理端 `state.json` 或整份私有目录代替。新安装先让登录器自行初始化数据目录。出现错误请按[批次回退](../../部署说明.md#回退顺序)处理，已发布过的新序号不会随服务器文件还原而在客户端消失。

### 其他下载来源

同源 Hub 直接从私有 `channels/stable/manifest.signed.json` 或 `channels/preview/manifest.signed.json` 读取候选。`/blobs/<sha256>` 只提供当前已发布清单内可下载、文件名和长度都匹配的本地资源，发布前访问新资源返回 404 属于预期。外部 HTTPS 来源需按对应频道提供签名清单和下载文件。OpenList 和百度下载适配器默认关闭，启用时使用独立凭据与映射。仅向经确认可信的 HTTPS `renew_endpoint` 提交刷新凭据。可选 QQ 绑定机器人使用回环 `qq_bot_listen` 和专用 `MO90_QQ_BOT_TOKEN`，不接入玩家入口。
