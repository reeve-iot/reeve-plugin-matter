registry_has() {
  local error
  error="$("$oras" manifest fetch "$1" 2>&1 > /dev/null)" && return 0
  if grep -Eqi 'not found|manifest unknown|name unknown|denied' <<< "$error"; then
    return 1
  fi
  echo "cannot tell whether $1 exists: $error" >&2
  exit 1
}
