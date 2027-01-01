# 部署墨客 90 公网游戏服

本节从服务端仓库启动游戏进程。玩家登录还需要另行启动 [HTTPS 玩家网关](../gateway/README.md)。GM 管理后台由[登录器、GM 和内辅仓库](https://github.com/MoKE-S/launcher-gm-qq962520537)提供，准备步骤见 [GM 服务说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/gm/services/README.md)。请使用自己的隔离环境、独立数据库与有权使用的配套客户端资源。源码包不含游戏客户端和 Script.pvf。

## 1. 构建

在 Linux 上准备 Go 1.26.5、Bash、Python 3、iproute2、awk、GNU coreutils、findutils、util-linux、OpenSSL、tzdata 和独立的 MySQL 8.0.18 或更高版本。若 Linux 图形桌面已设置 DISPLAY 或 WAYLAND_DISPLAY，还需要 Zenity 显示开源声明。无图形桌面时声明输出到终端。

初次部署先按[二号仓 Windows 构建说明](https://github.com/MoKE-S/launcher-gm-qq962520537/blob/main/README.md#从源码构建)构建配套客户端。整仓构建取 `<输出目录>/client/mo90.release.id`，单独运行登录器构建脚本时取 `<登录器输出目录>/mo90.release.id`。把这个文件单独交给服务端构建人员。在服务端仓库根目录执行 [build-server.sh](../../build-server.sh) 构建游戏服和玩家网关，输出目录应位于源码树外且尚未创建。已按[两仓部署流程](../../部署说明.md#1-准备程序和本机数据库)构建时，从第 2 节继续。

~~~bash
umask 077
private="$HOME/mo90-private"
mkdir -p "$private"
# 将本批次的 mo90.release.id 放在 $private 下，再执行下一行。
sh build-server.sh "$private/bin"
~~~

在不同终端执行后续步骤时，先重新设置 `private="$HOME/mo90-private"`。使用普通用户运行游戏服务，私有目录只供运行账号访问。

## 2. 新建独立本地库

确认 127.0.0.1 的 3306 端口属于本次新建的本地 MySQL 实例。只在首次初始化时，用有建库和建用户权限的本地管理员执行以下命令。请将命令返回的随机密码存入私有密码管理器，避免终端录制和日志保存。

~~~bash
mysql --no-defaults --protocol=TCP -h 127.0.0.1 -P 3306 -u root -p --batch --raw < server/deploy/init-local.sql
~~~

脚本创建 mo90_local 和仅能从 127.0.0.1 连接的 mo90 用户，授权范围为该库。已有同名库或账号时请先核实当前实例归属。启动游戏后，仓储与账号服务会在该库中创建所需表。区服 1 的读写均指向 mo90_local，网站账号表名为 mo90_web_accounts。仓储的 table_prefix 与管理端的 tablePrefix 均填 dnf，代码自动添加下划线，实际表名如 dnf_accounts 和 dnf_characters。

## 3. 准备环境变量

游戏和玩家网关使用相同的 DNFBRIDGE_PLAYER_PROXY_SECRET。GM 管理模块与游戏使用相同的 DNFBRIDGE_PLAYER_ADMIN_SECRET 和数据库连接串。两个密钥分别生成。每次启动都应加载同一套私有值。以下示例在 Bash 中生成一次，禁止覆盖既有文件。

~~~bash
(
  set -eC
  umask 077
  IFS= read -r -p '输入玩家直连的服务器公网 IPv4 ' public_ip
  [[ -n $public_ip ]] || exit 1
  IFS= read -r -s -p '输入刚才的 mo90 数据库密码 ' db_password
  printf '\n'
  [[ -n $db_password ]] || exit 1
  proxy=$(openssl rand -hex 32)
  admin=$(openssl rand -hex 32)
  {
    printf 'export MO90_PUBLIC_IPV4=%q\n' "$public_ip"
    printf 'export DNFBRIDGE_PLAYER_PROXY_SECRET=%q\n' "$proxy"
    printf 'export DNFBRIDGE_PLAYER_ADMIN_SECRET=%q\n' "$admin"
    printf 'export DNFBRIDGE_ACCOUNT_API_DSN=%q\n' \
      "mo90:${db_password}@tcp(127.0.0.1:3306)/mo90_local?charset=utf8mb4&parseTime=true&loc=Local"
  } > "$private/game.env"
)
~~~

请妥善保管 game.env 和运行目录中的 configs/logic.toml。两者均含数据库口令。MO90_PUBLIC_IPV4 对应签名配置的 GameHost。玩家只需要配套的公开 profile.json，切勿将私有文件或密钥放进客户端或源码包。

## 4. 检查和启动

先将下方 pvf 改为配套 Script.pvf 的绝对路径。使用 Bash 执行，参数依次为游戏二进制、专用工作目录和 PVF。首次启动可使用不存在的目录或空目录。--check 仅检查路径与环境变量，不写运行文件、不连接数据库、不验证客户端兼容性。

~~~bash
private="$HOME/mo90-private"
source "$private/game.env"
pvf="$HOME/mo90-assets/Script.pvf"
bash server/deploy/run-game.sh --check "$private/bin/Mo90Server" "$private/game" "$pvf"
bash server/deploy/run-game.sh "$private/bin/Mo90Server" "$private/game" "$pvf"
~~~

游戏进程在前台运行，可用 Ctrl+C 正常结束。首次运行会复制 gm/gm-config.json 和 configs/fame_rules.json，再次运行保留这些修改。区服路由和仓储配置每次从模板生成。游戏服务只读取所选 PVF。所有登录并选角的玩家默认可使用顺图、SSS、拾取、出售和分解。旧配置中的 `assist` 段不再控制内辅，无须删除原有私有配置。出售和分解仍需本人预览确认。GM 管理命令仍限制管理员账号。

## 公网和本机接口

游戏引导入口监听 0.0.0.0:17001。游戏频道与组队 UDP 中继需要绑定服务器网卡上的具体 IPv4。启动脚本按路由选择本机源地址。多网卡时可在 game.env 里用 `export MO90_BIND_IPV4=网卡IPv4` 指定，云主机通常填公网映射对应的内网地址。

服务端向玩家公布的频道及中继地址仍是 MO90_PUBLIC_IPV4，客户端 GameHost 与其保持一致。游戏端口使用 `10000 + 频道编号`。在安全组和主机防火墙对玩家开放 TCP 17001、18084、10010、10011、10019、10023、10075、10076、10181、10184、10187 和 UDP 31800–31863。如有 NAT，须同端口映射到服务器。

| 用途 | 协议与端口 |
| --- | --- |
| 登录器频道入口 | TCP 17001，GameHost 设为 MO90_PUBLIC_IPV4 的实际值，ChannelServerId 设为 0（静态表的源区服仍为 1） |
| 普通频道 10、11、19 | TCP 10010、10011、10019 |
| 安图恩、决斗匹配、决斗房间、卢克、超时空、帝国竞技场 | TCP 10023、10075、10076、10181、10184、10187 |
| 内嵌组队中继 | UDP 31800 至 31863，按需绑定 |
| 游戏账号服务 | TCP 18080，供本地网关和管理模块调用 |
| 框架管理 | 仅本机 TCP 18085，使用每次启动单独生成的管理令牌 |
| 玩家网关 | 公网 HTTPS 18084，由网关进程另行提供 |

这份示例只提供九个频道。调整频道时需要保持 channel_info.etc、服务端默认端口规则和登录器按端口反推的频道编号一致。默认登录频道 11 使用 TCP 10011。启动时如果出现独立目录锁冲突或端口占用，请先查明本地实例归属，避免重复启动。
