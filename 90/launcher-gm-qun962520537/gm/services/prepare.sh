#!/bin/sh
set -eu
umask 077
if [ "$#" -ne 3 ] || [ -z "$1" ] || [ -z "$2" ] || [ -z "$3" ]; then
  echo 'usage: sh prepare.sh BINARY_DIRECTORY NEW_PRIVATE_DIRECTORY SCRIPT_PVF' >&2
  exit 2
fi
root=$(CDPATH='' cd -- "$(dirname -- "$0")/../.." && pwd)
bin=$1
state=$2
pvf=$3
checksum=$("$bin/GMService" -prepare -root "$root" -state "$state" -pvf "$pvf")
unset MO90_GM_PASSWORD DNFBRIDGE_ACCOUNT_API_DSN DNFBRIDGE_PLAYER_ADMIN_SECRET
"$bin/gmindex" -pvf "$pvf" -sha256 "$checksum" -directory-index "$state/index/catalog.pvfidx" -item-index "$state/index/items.json"
"$bin/GMService" -check -config "$state/gmservice.json"
echo 'GM configuration and offline indexes verified.'
