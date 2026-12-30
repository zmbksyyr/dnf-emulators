#!/usr/bin/env bash
# 玩家通过公网直连，账号与管理接口仅监听回环。运行时数据与口令留在源码树外。
set +x
set -euo pipefail
umask 077

# Use these party defaults only when the operator has not set a value.
export DNFBRIDGE_PARTY_FORMATION_ORDER="${DNFBRIDGE_PARTY_FORMATION_ORDER-vendor_wire}"
export DNFBRIDGE_PARTY_PEER_ENDPOINTS_AFTER_ROSTER="${DNFBRIDGE_PARTY_PEER_ENDPOINTS_AFTER_ROSTER-repeat}"
export DNFBRIDGE_PARTY_PEER_ENDPOINT_REBROADCAST="${DNFBRIDGE_PARTY_PEER_ENDPOINT_REBROADCAST-on}"
export DNFBRIDGE_PARTY_DUNGEON_ALL_MEMBER_USER_STATE="${DNFBRIDGE_PARTY_DUNGEON_ALL_MEMBER_USER_STATE-all}"

fail() { printf 'Mo90Server 出错，%s\n' "$1" >&2; exit 1; }
check_only=false
if [[ ${1:-} == --check ]]; then check_only=true; shift; fi
[[ $# == 3 ]] || fail '用法为 run-game.sh [--check] /路径/Mo90Server /私有游戏目录 /路径/Script.pvf'
[[ -n $1 && -n $2 && -n $3 ]] || fail '三个路径都不能为空'
config_dir=$(dirname -- "$(realpath -e -- "${BASH_SOURCE[0]}")")
root=$(realpath -e -- "$config_dir/../..")
binary=$(realpath -e -- "$1")
work=$(realpath -m -- "$2")
pvf=$(realpath -e -- "$3")
[[ "$work" != / && "$work" != "$root" && "$work" != "$root/"* ]] || fail '请使用源码树外的独立游戏工作目录'
[[ -f $binary && -s $binary && -x $binary ]] || fail '找不到可执行的 Mo90Server'
[[ -f $pvf && -s $pvf && -r $pvf ]] || fail '找不到可读的客户端配套 Script.pvf'
[[ $(stat -c %s -- "$pvf") -le 536870912 ]] || fail 'PVF 大于当前配置的 512 MiB 限制'
for file in "$config_dir"/{dnfbridge.toml,logic.toml,servergroup.json,channel_info.etc} \
            "$root"/server/game/configs/{gm-config.json,fame_rules.json}; do
    [[ -f $file && -r $file && -s $file ]] || fail "缺失或无法读取 $file"
done
if [[ -e $work ]]; then
    [[ -d $work && -O $work && -w $work ]] || fail '需要本用户可写的独立目录'
    if [[ ! -f $work/.mo90-local-game ]]; then
        [[ -z $(find "$work" -mindepth 1 -maxdepth 1 -print -quit) ]] || fail '首次使用须选择新目录或空目录'
    fi
fi

# 公网地址用于下发频道和组队中继。云主机可通过一对一 NAT 接入。
public_ip=${MO90_PUBLIC_IPV4:-}
[[ $public_ip =~ ^([1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})$ ]] || fail '请在 game.env 设置 MO90_PUBLIC_IPV4 为公网 IPv4'
IFS=. read -r ip1 ip2 ip3 ip4 <<<"$public_ip"
(( ip1 < 224 && ip2 < 256 && ip3 < 256 && ip4 < 256 && ip1 != 127 && ip1 != 10 &&
   !(ip1 == 172 && ip2 >= 16 && ip2 <= 31) && !(ip1 == 192 && ip2 == 168) &&
   !(ip1 == 169 && ip2 == 254) && !(ip1 == 100 && ip2 >= 64 && ip2 <= 127) )) || fail 'MO90_PUBLIC_IPV4 必须是玩家可直连的公网 IPv4'

# 组队 UDP 和游戏频道共用本机监听地址。路由查询只读取内核选择的源地址，
# 不发探测包，也不要求 NAT 映射的公网地址实际配置在服务器网卡上。
bind_ip=${MO90_BIND_IPV4:-}
if [[ -z $bind_ip ]]; then
    bind_ip=$(ip -4 -o route get "$public_ip" | awk '{for (i = 1; i < NF; i++) if ($i == "src") {print $(i+1); exit}}') ||
        fail '无法确定游戏网卡，请在 game.env 设置 MO90_BIND_IPV4'
fi
[[ -n $bind_ip && $bind_ip != 0.0.0.0 && $bind_ip != 127.* ]] || fail 'MO90_BIND_IPV4 需要本机网卡的具体 IPv4'
ip -4 -o addr show scope global | awk -v wanted="$bind_ip" '{split($4, local_ip, "/"); if (local_ip[1] == wanted) found=1} END {exit !found}' ||
    fail 'MO90_BIND_IPV4 必须是本机网卡已配置的地址'

# 不读取环境里其他版本的地址、配置路径、测试开关或外部中继参数。
for key in "${!DNF@}" "${!DFO@}" "${!LONGHENG@}" "${!MO90@}"; do
    case $key in
        DNFBRIDGE_ACCOUNT_API_DSN|DNFBRIDGE_PLAYER_PROXY_SECRET|DNFBRIDGE_PLAYER_ADMIN_SECRET) ;;
        *) unset -v "$key" ;;
    esac
done
proxy=${DNFBRIDGE_PLAYER_PROXY_SECRET:-}
admin=${DNFBRIDGE_PLAYER_ADMIN_SECRET:-}
[[ $proxy =~ ^[[:graph:]]{32,}$ && $admin =~ ^[[:graph:]]{32,}$ && $proxy != "$admin" ]] || fail '请分别设置两个不同的至少 32 位私有服务密钥'
dsn=${DNFBRIDGE_ACCOUNT_API_DSN:-}
suffix='@tcp(127.0.0.1:3306)/mo90_local?charset=utf8mb4&parseTime=true&loc=Local'
[[ $dsn == mo90:?*"$suffix" && ! $dsn =~ [[:cntrl:]] ]] || fail 'DNFBRIDGE_ACCOUNT_API_DSN 必须使用本地 mo90 专用账号和库，格式见部署说明'
password=${dsn%"$suffix"}
password=${password#mo90:}
[[ $password != "$proxy" && $password != "$admin" ]] || fail '数据库密码与服务密钥必须分开'
unset password proxy admin
if $check_only; then
    printf '路径和环境参数检查通过，未创建配置、连接数据库或启动进程。\n'
    exit 0
fi

command -v flock >/dev/null || fail 'Linux 需要 util-linux 的 flock'
command -v openssl >/dev/null || fail '需要 openssl 生成独立的框架管理令牌'
mkdir -p -- "$work"
cd -- "$work"
chmod 700 .
exec 9>>.mo90-local-game
flock -n 9 || fail '该目录已有游戏服务在运行'
mkdir -p configs gm logs data
for dir in configs gm logs data; do
    [[ ! -L $dir ]] || fail '本地工作子目录不能是符号链接'
done
# 首次填充可由维护者修改的私有配置，重启保留修改。
[[ -f gm/gm-config.json ]] || cp -- "$root/server/game/configs/gm-config.json" gm/
[[ -f configs/fame_rules.json ]] || cp -- "$root/server/game/configs/fame_rules.json" configs/
cp -- "$config_dir/servergroup.json" configs/servergroup.json

# 平台 TOML 支持环境变量替换，仓储 TOML 由独立加载器读取，必须实际写入 DSN。
# 使用 Bash 内置 printf 将转义后的值写入 0600 临时文件，避免口令进入进程参数。
private=$(mktemp configs/.logic.XXXXXXXX)
trap 'rm -f -- "$private"' EXIT
cat -- "$config_dir/logic.toml" >"$private"
dsn=${dsn//\\/\\\\}
dsn=${dsn//\"/\\\"}
printf '\nmysql_dsn = "%s"\n' "$dsn" >>"$private"
unset dsn
mv -fT -- "$private" configs/logic.toml
trap - EXIT

MO90_FRAMEWORK_TOKEN=$(openssl rand -hex 32)
export MO90_FRAMEWORK_TOKEN TZ=Asia/Shanghai
export LONGHENG_DNF_CONFIG=configs/logic.toml
export DNFBRIDGE_PVF_PATH="$pvf" DNFBRIDGE_CHANNEL_INFO_PATH="$config_dir/channel_info.etc"
export DNFBRIDGE_GM_CONFIG_PATH=gm/gm-config.json DNFBRIDGE_FAME_RULES_PATH=configs/fame_rules.json
# The standard bootstrap advertises town channel 11 only. A manual refresh keeps all nine channels.
export DNFBRIDGE_CURRENT_CLIENT_VERSION=official-24.9 DNFBRIDGE_DEFAULT_GROUP_LOGIN_ONLY=off
export DNFBRIDGE_SERVER_IP="$public_ip" DNFBRIDGE_GAME_LISTEN_HOST="$bind_ip"
export DNFBRIDGE_CHANNEL_LISTEN=0.0.0.0:17001
# 24.9 游戏服发包用 16 字节包头，客户端上行仍为原生格式。
# CHANNELINFO 走协议内置专用编码。普通业务包与正式版协议配置一致。
export DNFBRIDGE_GAME_UPPER_HEADER=server16
export DNFBRIDGE_GAME_UPPER_BODY_CODEC=plaintext DNFBRIDGE_GAME_UPPER_CLIENT_BODY_CODEC=plaintext
export DNFBRIDGE_GAME_INITIAL_MODE=notice DNFBRIDGE_DPROTO_MODE=legacy_patch
# 与登录器的固定协议前缀一致，实际账号令牌仍由网关按次签发并由游戏服核验。
export DNFBRIDGE_GAME_OUTER_TOKEN=0xde509f65
# 读取静态表的第 1 组，向当前客户端公布 0 号区服。
export DNFBRIDGE_CHANNEL_SERVER_INDEX=1 DNFBRIDGE_CHANNEL_ADVERTISE_SERVER_INDEX=0
# 使用默认频道端口 10000 + 频道编号，与登录器及默认频道回退规则一致。
export DNFBRIDGE_PARTY_UDP_RELAY_ENABLED=on DNFBRIDGE_PARTY_UDP_RELAY_MODE=embedded
export DNFBRIDGE_PARTY_UDP_RELAY_PORT_START=31800 DNFBRIDGE_PARTY_UDP_RELAY_PORT_COUNT=64
export DNFBRIDGE_PARTY_UDP_RELAY_PROBE_PORTS=31800
export DNFBRIDGE_ACCOUNT_API_LISTEN=127.0.0.1:18080 DNFBRIDGE_ACCOUNT_API_TABLE=mo90_web_accounts
export DNFBRIDGE_ACCOUNT_API_LOGIN_TOKEN=on DNFBRIDGE_PLAYER_STRICT=on
exec "$binary" -config "$config_dir/dnfbridge.toml"
