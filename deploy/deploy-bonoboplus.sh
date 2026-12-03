#!/usr/bin/env bash
# Build the Web Deploy package and install it on the BonoboPlus test instance with
# Install-Bonobo.ps1, exactly as an administrator would upgrade a real installation.
#
# Usage:  deploy/deploy-bonoboplus.sh [--no-build] [--preview]
#   --no-build  use the last package built
#   --preview   only show what would change on the server
#
# Settings (environment variables, or deploy/local.env; see deploy/local.env.example):
#   DEPLOY_HOST   the server, as ssh knows it (required)
#   DEPLOY_URL    the log-on page of the installed application, checked afterwards (required)
#   DEPLOY_APP    the IIS application (default "Default Web Site/BonoboPlus")
#   KEEP_BACKUPS  (default 3), MSBUILD
#
# Install-Bonobo.ps1 backs up the program files, database, config.xml and CI variable key, never
# touches runtime data (the data folder, or App_Data apart from the program files), carries the
# installation's settings into the new web.config, removes files that are no longer part of the
# application and keeps only the newest KEEP_BACKUPS backups.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
# Host names and URLs come from deploy/local.env (not tracked; copy deploy/local.env.example)
# or from the environment.
[[ -f "$REPO_ROOT/deploy/local.env" ]] && source "$REPO_ROOT/deploy/local.env"
: "${DEPLOY_HOST:?Set DEPLOY_HOST (see deploy/local.env.example)}"
: "${DEPLOY_URL:?Set DEPLOY_URL (see deploy/local.env.example)}"
DEPLOY_APP="${DEPLOY_APP:-Default Web Site/BonoboPlus}"
KEEP_BACKUPS="${KEEP_BACKUPS:-3}"

build_args=()
install_args=(-Url "'$DEPLOY_URL'" -KeepBackups "$KEEP_BACKUPS")
for arg in "$@"; do
    case "$arg" in
        --no-build) build_args+=(--no-build) ;;
        --preview) install_args=(-Preview) ;;
        *) echo "Unknown option $arg" >&2; exit 2 ;;
    esac
done

release=$("$REPO_ROOT/deploy/build-package.sh" "${build_args[@]}" | tail -1)
name=$(basename "$release")

echo "==> Copying $name to $DEPLOY_HOST"
# A new folder in the remote user's temp folder, as a Windows path for PowerShell.
remote_dir=$(ssh -o BatchMode=yes -o LogLevel=ERROR "$DEPLOY_HOST" 'cygpath -m "$(mktemp -d)"' < /dev/null)
trap 'ssh -o BatchMode=yes -o LogLevel=ERROR "$DEPLOY_HOST" "rm -rf \"$remote_dir\"" < /dev/null' EXIT
tar -C "$release" -cf - . | ssh -o BatchMode=yes -o LogLevel=ERROR "$DEPLOY_HOST" "tar -xf - -C '$remote_dir'"

echo "==> Running Install-Bonobo.ps1 on $DEPLOY_HOST"
# Arguments go through powershell -Command so that the quoted application name keeps its spaces.
ssh -o BatchMode=yes -o LogLevel=ERROR "$DEPLOY_HOST" \
    "powershell -NoProfile -ExecutionPolicy Bypass -Command \"& '$remote_dir/Install-Bonobo.ps1' -Application '$DEPLOY_APP' ${install_args[*]}\"" \
    | grep -v '^ *8\|^888\|^ *$'

if [[ " ${install_args[*]} " != *" -Preview "* ]]; then
    # The install script requested the page already; check the status code from here as well.
    code=$(curl -s -o /dev/null -D - --max-time 120 "$DEPLOY_URL" | awk 'NR==1 {print $2}') || true
    if [[ "$code" == "200" ]]; then
        echo "OK ($code)"
    else
        echo "FAILED (HTTP $code) - check App_Data/Logs on $DEPLOY_HOST" >&2
        exit 1
    fi
fi
