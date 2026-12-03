#!/usr/bin/env bash
# Builds the Web Deploy package and puts a release folder together:
#
#   dist/Bonobo.Git.Server-<version>/
#       Bonobo.Git.Server.zip   the Web Deploy package
#       Install-Bonobo.ps1      installs or upgrades it in IIS (run on the server)
#       Restore-Bonobo.ps1      puts an installation back to the backup Install-Bonobo.ps1 made
#       INSTALL.md              instructions for administrators
#       Bonobo.Git.Server-<version>.msi   the Windows Installer package (Bonobo.Git.Server.Setup)
#
# Usage:  deploy/build-package.sh [--no-build]
# Prints the release folder's path on the last line.
set -euo pipefail

MSBUILD="${MSBUILD:-/c/Program Files (x86)/Microsoft Visual Studio/2019/BuildTools/MSBuild/Current/Bin/MSBuild.exe}"
REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PROJECT="$REPO_ROOT/Bonobo.Git.Server/Bonobo.Git.Server.csproj"
PACKAGE_ZIP="$REPO_ROOT/Bonobo.Git.Server/obj/Release/Package/Bonobo.Git.Server.zip"
PACKAGE_DIR="$REPO_ROOT/Bonobo.Git.Server/obj/Release/Package/PackageTmp"

if [[ "${1:-}" != "--no-build" ]]; then
    echo "==> Building the Web Deploy package (Release)" >&2
    "$MSBUILD" "$PROJECT" -p:Configuration=Release -p:DeployOnBuild=true -nologo -v:q -nodeReuse:false >&2
fi

# Sanity checks on what went into the package.
[[ -f "$PACKAGE_ZIP" ]] || { echo "Package not found at $PACKAGE_ZIP" >&2; exit 1; }
for f in Web.config bin/x64/SQLite.Interop.dll bin/x86/SQLite.Interop.dll bin/Bonobo.Git.Server.dll App_Data/Git/cmd/git.exe App_Data/Git/usr/bin/sh.exe App_Data/Web.config; do
    [[ -f "$PACKAGE_DIR/$f" ]] || { echo "Package is missing $f" >&2; exit 1; }
done
grep -q "BinaryGUID" "$PACKAGE_DIR/Web.config" || { echo "Web.config connection string was tokenized" >&2; exit 1; }
for f in App_Data/Bonobo.Git.Server.db App_Data/config.xml PrecompiledApp.config; do
    [[ ! -e "$PACKAGE_DIR/$f" ]] || { echo "Package must not contain $f" >&2; exit 1; }
done

# Version: written by the build (Bonobo.Build.targets), e.g. 7.0.0.1160+ab12cd3 (-dirty with
# uncommitted changes).  The release folder is named after it without the commit.
version_file="$REPO_ROOT/Bonobo.Git.Server/obj/Release/BonoboVersion.txt"
[[ -f "$version_file" ]] || { echo "Version not found at $version_file" >&2; exit 1; }
version=$(tr -d '\r\n' < "$version_file")
release_name="${version%%+*}"
[[ "$version" == *-dirty ]] && release_name="$release_name-dirty"

release="$REPO_ROOT/dist/Bonobo.Git.Server-$release_name"
rm -rf "$release"
mkdir -p "$release"
cp "$PACKAGE_ZIP" "$REPO_ROOT/deploy/Install-Bonobo.ps1" "$REPO_ROOT/deploy/Restore-Bonobo.ps1" "$REPO_ROOT/deploy/Move-BonoboData.ps1" "$REPO_ROOT/deploy/BonoboSetup.psm1" "$release/"
cp "$REPO_ROOT/deploy/INSTALL.md" "$release/INSTALL.md"

# The MSI, from the same files (docs/design/msi.md).
echo "==> Building the MSI" >&2
SETUP="$REPO_ROOT/Bonobo.Git.Server.Setup"
rm -rf "$SETUP/bin/Release"
"$MSBUILD" "$SETUP/Bonobo.Git.Server.Setup.wixproj" -restore -p:Configuration=Release -nologo -v:q -nodeReuse:false >&2
msi=$(find "$SETUP/bin/Release" -name "*.msi" | head -1)   # bin/Release/<culture>/
cp "$msi" "$release/"
echo "$version" > "$release/VERSION.txt"
echo "==> Release folder ($(du -sh "$release" | cut -f1)):" >&2
echo "$release"
