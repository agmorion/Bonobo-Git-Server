#!/usr/bin/env bash
# Runs the tests that drive the application in headless Edge (Bonobo.Git.Server.Test/EdgeTests).
#
# The application is installed on the test host as "Default Web Site/BonoboE2E", in its own app pool
# and folder, with an EMPTY database and no repositories (whatever an earlier run left is deleted).
# The admin password is random for each run, and the app pool is stopped afterwards.
#
# Usage:  deploy/test-edge.sh [--no-build] [--no-deploy] [--tests <name part>] [--data-folder <path>] [--msi]
#   --no-build     use the last package and test assembly built
#   --no-deploy    test what is installed (still with an empty database)
#   --tests        only run tests whose full name contains this
#   --data-folder  install with this data folder (a Windows path on the test host, e.g.
#                  'E:\BonoboE2E-data'); an existing installation's data is moved there first.
#                  Later runs keep it; '' moves it back into App_Data.
#   --msi          install with the release's MSI instead of Install-Bonobo.ps1.  The first time,
#                  this converts the installation, which is then the test host's MSI installation:
#                  Install-Bonobo.ps1 refuses to change it, so keep using --msi (or uninstall it).
#
# Needs: ssh to the test host as an administrator, Web Deploy there, and Edge on this computer.
# Settings (environment variables, or deploy/local.env; see deploy/local.env.example):
#   E2E_HOST  the test host, as ssh knows it (required)
#   E2E_SITE  the HTTPS address of its IIS site, e.g. https://server.example.com (required)
set -euo pipefail

# Fixed on purpose: this script deletes the data of the application it names.
APP_NAME="BonoboE2E"
APP_CONFIG="/c/inetpub/wwwroot/$APP_NAME/Web.config"
APPCMD="/c/Windows/System32/inetsrv/appcmd.exe"

MSBUILD="${MSBUILD:-/c/Program Files (x86)/Microsoft Visual Studio/2019/BuildTools/MSBuild/Current/Bin/MSBuild.exe}"
VSTEST="${VSTEST:-/c/Program Files (x86)/Microsoft Visual Studio/2019/BuildTools/Common7/IDE/Extensions/TestPlatform/vstest.console.exe}"
REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
# Host names and URLs come from deploy/local.env (not tracked; copy deploy/local.env.example)
# or from the environment.
[[ -f "$REPO_ROOT/deploy/local.env" ]] && source "$REPO_ROOT/deploy/local.env"
: "${E2E_HOST:?Set E2E_HOST (see deploy/local.env.example)}"
: "${E2E_SITE:?Set E2E_SITE (see deploy/local.env.example)}"

build=1 deploy=1 filter="TestCategory=IntegrationTest" data_folder_args="" msi=0
while [[ $# -gt 0 ]]; do
    case "$1" in
        --msi) msi=1 ;;
        --no-build) build=0 ;;
        --no-deploy) deploy=0 ;;
        --tests) filter="$filter&FullyQualifiedName~$2"; shift ;;
        --data-folder) data_folder_args="-DataFolder '$2' -Url '$E2E_SITE/$APP_NAME/Home/LogOn' -Force"; shift ;;
        *) echo "Unknown option $1" >&2; exit 2 ;;
    esac
    shift
done

remote() { ssh -o BatchMode=yes -o LogLevel=ERROR "$E2E_HOST" "$@"; }

pool_start() { remote "$APPCMD start apppool /apppool.name:$APP_NAME" > /dev/null 2>&1 || true; }

pool_stop() {
    remote "$APPCMD stop apppool /apppool.name:$APP_NAME > /dev/null 2>&1
        for i in \$(seq 30); do
            [ \"\$($APPCMD list wp /apppool.name:$APP_NAME 2>/dev/null)\" = '' ] &&
            $APPCMD list apppool $APP_NAME /text:state | grep -q Stopped && exit 0
            sleep 1
        done
        echo 'The app pool $APP_NAME did not stop' >&2; exit 1"
}

if [[ $build == 1 ]]; then
    echo "==> Building"
    "$MSBUILD" "$REPO_ROOT/Bonobo.Git.Server.sln" -p:Configuration=Release -nologo -v:q -m -nodeReuse:false
fi

if [[ $deploy == 1 ]]; then
    build_args=()
    [[ $build == 1 ]] || build_args=(--no-build)
    release=$("$REPO_ROOT/deploy/build-package.sh" ${build_args[@]+"${build_args[@]}"} | tail -1)
    remote_dir=$(remote 'cygpath -m "$(mktemp -d)"' < /dev/null)   # in the remote user's temp folder
    echo "==> Installing $(basename "$release") as $APP_NAME on $E2E_HOST"
    remote "rm -rf '$remote_dir' && mkdir -p '$remote_dir'"
    tar -C "$release" -cf - . | remote "tar -xf - -C '$remote_dir'"
    pool_start   # the install script recycles it
    if [[ $msi == 1 ]]; then
        [[ -z "$data_folder_args" ]] || { echo "--data-folder can't be combined with --msi" >&2; exit 2; }
        # msiexec returns at once; Start-Process -Wait waits for the installation.  The installer's
        # own lines in its log start with "Bonobo:" or "==>".
        remote "cat > '$remote_dir/run-msi.ps1'" <<EOF
\$msi = Get-ChildItem '$remote_dir' -Filter *.msi | Select-Object -First 1
\$log = '$remote_dir/msi.log'
\$p = Start-Process msiexec.exe -ArgumentList "/i \`"\$(\$msi.FullName)\`" /qn /l*v \`"\$log\`" BONOBO_PATH=$APP_NAME BONOBO_URL=$E2E_SITE/$APP_NAME/Home/LogOn" -Wait -PassThru
Get-Content \$log | Where-Object { \$_ -match '^WixQuietExec:  (Bonobo|==>|    )' } | ForEach-Object { \$_.Substring(14) }
exit \$p.ExitCode
EOF
        remote "powershell -NoProfile -ExecutionPolicy Bypass -File '$remote_dir/run-msi.ps1'" \
            || { echo "The MSI installation failed; its log: $remote_dir/msi.log on $E2E_HOST" >&2; exit 1; }
    else
        remote "powershell -NoProfile -ExecutionPolicy Bypass -Command \"& '$remote_dir/Install-Bonobo.ps1' -Application 'Default Web Site/$APP_NAME' -NoBackup $data_folder_args\"" \
            | grep -v '^ *8\|^888\|^ *$'
    fi
    remote "rm -rf '$remote_dir'"
fi

trap 'echo "==> Stopping the app pool"; pool_stop' EXIT

# The data folder: the bonobo-data subfolder of web.config's DataFolder, or App_Data when it is empty.
data_folder=$(remote "grep -o 'key=\"DataFolder\" value=\"[^\"]*\"' $APP_CONFIG" | sed 's/.*value="//; s/"$//' || true)
if [[ -n "$data_folder" ]]; then
    APP_DATA="$(remote "cygpath -u '$data_folder'" | sed 's#/$##')/bonobo-data"
else
    APP_DATA="/c/inetpub/wwwroot/$APP_NAME/App_Data"
fi
echo "==> Emptying $APP_NAME (data folder $APP_DATA)"
pool_stop
# web.config's old push-audit switch: the default of Settings > Allow push auditing until Settings are saved,
# as on installations upgraded from before 7.4.0.  PushesAreAudited sets the setting itself.
remote "grep -q IsPushAuditEnabled $APP_CONFIG ||
        sed -i 's#<appSettings>#<appSettings>\r\n    <add key=\"IsPushAuditEnabled\" value=\"true\" />#' $APP_CONFIG"
remote "[ -d '$APP_DATA' ] && cd '$APP_DATA' && rm -rf Bonobo.Git.Server.db config.xml Recovery CI && rm -rf Repositories/* Logs/* && mkdir -p Repositories"
pool_start

# A real gitlab-runner for CiRunnerTests.ARealRunnerRunsAPipeline (inconclusive without one).
if [[ -z "${BONOBO_E2E_RUNNER:-}" && -f "$HOME/gitlab-runner/gitlab-runner.exe" ]]; then
    BONOBO_E2E_RUNNER="$(cygpath -w "$HOME/gitlab-runner/gitlab-runner.exe")"
fi
export BONOBO_E2E_RUNNER="${BONOBO_E2E_RUNNER:-}"

BONOBO_E2E_URL="$E2E_SITE/$APP_NAME"
BONOBO_E2E_PASSWORD="E2e-$(openssl rand -hex 12)"
export BONOBO_E2E_URL BONOBO_E2E_PASSWORD

code=$(curl -s -o /dev/null -D - --max-time 120 "$BONOBO_E2E_URL/Home/LogOn" | awk 'NR==1 {print $2}') || true
[[ "$code" == "200" ]] || { echo "$BONOBO_E2E_URL answers '$code'" >&2; exit 1; }

echo "==> Testing $BONOBO_E2E_URL"
cd "$REPO_ROOT"
"$VSTEST" Bonobo.Git.Server.Test/bin/Release/Bonobo.Git.Server.Test.dll "/TestCaseFilter:$filter" /Platform:x86
