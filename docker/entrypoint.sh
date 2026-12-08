#!/bin/bash
# Starts the Homey services named in HOMEY_ROLES (api, web, sync) and keeps each one running.
#
#   HOMEY_ROLES     comma list, default "api,web,sync". Any subset works, so one image serves one machine or several.
#   HOMEY_API_PORT  where the Api listens, on this machine only (default 5100)
#   HOMEY_WEB_PORT  where Web listens for the outside world (default 8080)
#   HOMEY_DATA_DIR  a persistent folder (a Fly volume, usually /data). Web keeps its sign-in keys in $HOMEY_DATA_DIR/dp_keys and
#                   Sync writes the digest file copy to $HOMEY_DATA_DIR/digests.
#
#   Any arguments given to the container are run as a command instead of the services.
#
# A service that stops is restarted after a short, growing pause, independently of the others, and its log lines are prefixed
# with its name. When the container is told to stop, everything stops.

set -u

ROLES="${HOMEY_ROLES:-api,web,sync}"
API_PORT="${HOMEY_API_PORT:-5100}"
WEB_PORT="${HOMEY_WEB_PORT:-8080}"

has_role() { [[ ",${ROLES}," == *",$1,"* ]]; }

# ---- check the roles before starting anything ----
if [[ -z "${ROLES// /}" ]]; then echo "[entrypoint] HOMEY_ROLES is empty. Use api, web, sync or a comma list."; exit 64; fi
for role in ${ROLES//,/ }; do
  case "$role" in
    api|web|sync) ;;
    *) echo "[entrypoint] unknown role '$role' in HOMEY_ROLES. Use api, web, sync or a comma list."; exit 64 ;;
  esac
done

# ---- as root: prepare the data folder, then become the unprivileged user ----
if [[ "$(id -u)" == "0" ]]; then
  if [[ -n "${HOMEY_DATA_DIR:-}" ]] && has_role web; then
    mkdir -p "$HOMEY_DATA_DIR/dp_keys"
    chown -R 1654:1654 "$HOMEY_DATA_DIR/dp_keys"
    chmod 700 "$HOMEY_DATA_DIR/dp_keys"
  fi
  if [[ -n "${HOMEY_DATA_DIR:-}" ]] && has_role sync; then
    mkdir -p "$HOMEY_DATA_DIR/digests"
    chown -R 1654:1654 "$HOMEY_DATA_DIR/digests"
  fi
  exec setpriv --reuid=1654 --regid=1654 --clear-groups "$0" "$@"
fi

# A command given to the container runs instead of the services (Fly's release command uses this to apply migrations):
#   docker run homey dotnet /app/sync/Homey.Sync.dll --migrate-only
if [[ $# -gt 0 ]]; then exec "$@"; fi

# ---- settings derived from the roles ----
if has_role web && [[ -n "${HOMEY_DATA_DIR:-}" ]]; then
  export DataProtection__KeysPath="$HOMEY_DATA_DIR/dp_keys"
fi
# Web finds the Api on this machine unless it was told where else to look (after a split).
if has_role web && has_role api && [[ -z "${Api__BaseUrl:-}" ]]; then
  export Api__BaseUrl="http://127.0.0.1:${API_PORT}"
fi
# The digest's file copy needs a folder the unprivileged user can write to: the data volume, or /tmp when there is none.
if has_role sync && [[ -z "${Digest__OutputFolder:-}" ]]; then
  export Digest__OutputFolder="${HOMEY_DATA_DIR:-/tmp}/digests"
fi
export Web__TrustForwardedHeaders="${Web__TrustForwardedHeaders:-true}"   # Fly ends TLS in front of us

PIDS=()

# run_role <name> <folder> <command...>: keep a service running from its own folder (so it finds its wwwroot and appsettings.json),
# prefix its log lines, and back off when it keeps failing.
run_role() {
  local name="$1" dir="$2"; shift 2
  (
    cd "$dir" || exit 1
    delay=2
    while true; do
      started=$SECONDS
      "$@" > >(sed -u "s/^/[$name] /") 2>&1
      code=$?
      if (( SECONDS - started > 60 )); then delay=2; fi
      echo "[$name] exited with code $code; restarting in ${delay}s"
      sleep "$delay"
      delay=$(( delay * 2 ))
      if (( delay > 60 )); then delay=60; fi
    done
  ) &
  PIDS+=($!)
}

stop_all() {
  echo "[entrypoint] stopping"
  trap - TERM INT
  kill 0 2>/dev/null
  exit 0
}
trap stop_all TERM INT

echo "[entrypoint] starting roles: ${ROLES}"
if has_role api;  then run_role api  /app/api  env "ASPNETCORE_URLS=http://127.0.0.1:${API_PORT}" dotnet Homey.Api.dll; fi
if has_role web;  then run_role web  /app/web  env "ASPNETCORE_URLS=http://0.0.0.0:${WEB_PORT}"   dotnet Homey.Web.dll; fi
if has_role sync; then run_role sync /app/sync dotnet Homey.Sync.dll; fi

wait
