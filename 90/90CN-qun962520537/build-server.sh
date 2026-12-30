#!/bin/sh
set -eu
umask 077
[ "$#" -eq 1 ] || { echo 'usage: sh build-server.sh NEW_OUTPUT_DIR' >&2; exit 1; }
root=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd -P)
out=$(realpath -m -- "$1")
case "$out/" in "$root/"*) echo 'choose an output outside the source tree' >&2; exit 1;; esac

release_file="${MO90_RELEASE_ID_FILE:-$HOME/mo90-private/mo90.release.id}"
if [ ! -f "$release_file" ] || [ ! -r "$release_file" ]; then
    echo '无法读取配套客户端的 mo90.release.id，请通过 MO90_RELEASE_ID_FILE 指定文件路径。' >&2
    exit 1
fi
release_id=$(tr -d '\r' < "$release_file")
case "$release_id" in
    *[!0123456789abcdef]*|'') echo '发行编号只能包含小写十六进制字符。' >&2; exit 1 ;;
esac
if [ "${#release_id}" -ne 64 ] || [ "$release_id" = "$(printf '%064d' 0)" ]; then
    echo '发行编号必须为 64 位，且不能全为零。' >&2
    exit 1
fi

mkdir -- "$out"
export GOOS=linux GOARCH=amd64 CGO_ENABLED=0 GOWORK=off GOFLAGS=''
compile() {
    ldflags='-s -w'
    if [ "$1" = game ]; then
        ldflags="$ldflags -X longheng.io/server/internal/notice.ReleaseID=$release_id"
    fi
    (cd "$root/server/$1" && go build -buildvcs=false -trimpath -mod=readonly -ldflags "$ldflags" -o "$out/$2" "$3")
}
compile game Mo90Server ./cmd/server/dnf90
compile gateway Mo90Gateway ./cmd/playergateway
printf 'Built in %s\n' "$out"
