#!/usr/bin/env bash
# Builds the web package and compiles every Razor view with aspnet_compiler, so view errors show
# up before deployment (the project builds with MvcBuildViews=false, so views are otherwise only
# compiled when a page is first requested).  Prints nothing and exits 0 when all views compile.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
MSBUILD="${MSBUILD:-/c/Program Files (x86)/Microsoft Visual Studio/2019/BuildTools/MSBuild/Current/Bin/MSBuild.exe}"
COMPILER=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/aspnet_compiler.exe
PACKAGE_DIR="$REPO_ROOT/Bonobo.Git.Server/obj/Release/Package/PackageTmp"
OUT_DIR="$(mktemp -d)"
trap 'rm -rf "$OUT_DIR"' EXIT

if [[ "${1:-}" != "--no-build" ]]; then
    "$MSBUILD" "$REPO_ROOT/Bonobo.Git.Server/Bonobo.Git.Server.csproj" -p:Configuration=Release -p:DeployOnBuild=true \
        -nologo -v:q -nodeReuse:false
fi

# MSYS would turn the virtual path "/viewcheck" into a Windows path.
MSYS_NO_PATHCONV=1 "$COMPILER" -nologo -v /viewcheck -p "$(cygpath -w "$PACKAGE_DIR")" "$(cygpath -w "$OUT_DIR/out")"
