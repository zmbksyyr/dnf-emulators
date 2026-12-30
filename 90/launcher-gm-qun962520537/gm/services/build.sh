#!/bin/sh
set -eu
umask 077
if [ "$#" -ne 1 ] || [ -z "$1" ]; then
  echo 'usage: sh build.sh OUTPUT_DIRECTORY' >&2
  exit 2
fi
root=$(CDPATH='' cd -- "$(dirname -- "$0")/../.." && pwd)
mkdir -p -- "$1"
bin=$(CDPATH='' cd -- "$1" && pwd)
cd "$root/gm/backend"
export GOWORK=off GOTOOLCHAIN=local
go build -mod=readonly -trimpath -o "$bin/gmindex" ./cmd/gmindex
go build -mod=readonly -trimpath -o "$bin/GMService" ./cmd/gmservice
