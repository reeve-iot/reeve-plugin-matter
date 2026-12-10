#!/bin/sh
# Starts the Matter adapter.
#
# Node applies NODE_OPTIONS before any adapter code runs, and NODE_OPTIONS can load code (--require, --import) or open a
# debugger (--inspect). So the adapter takes no Node options from its environment: this script clears NODE_OPTIONS, asks
# node-flags.mjs for the heap flag the maxOldSpaceMb parameter decides, checks that it is that one flag and nothing else,
# and starts the adapter with it.
set -eu

unset NODE_OPTIONS

here=$(dirname "$0")

refuse() {
  printf '{"ts":"%s","level":"error","message":"refusing to start","reason":"%s"}\n' \
    "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$1" >&2
  exit 70
}

heap_flag=$(node "$here/node-flags.mjs") || exit $?

case "$heap_flag" in
  --max-old-space-size-percentage=33) ;;
  --max-old-space-size=*)
    case "${heap_flag#--max-old-space-size=}" in
      '' | *[!0-9]*) refuse "the heap flag is not --max-old-space-size=<MiB>" ;;
      *) ;;
    esac
    ;;
  *) refuse "the heap flag is not one the entrypoint allows" ;;
esac

exec node "$heap_flag" "$here/main.mjs" "$@"
