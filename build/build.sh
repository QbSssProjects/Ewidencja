#!/usr/bin/env bash
# EwidencjaHomeLab – publish i pakowanie (Linux, CI, Git Bash).
#
#   build/build.sh version             # wypisuje APP_VERSION=... (do $GITHUB_ENV)
#   build/build.sh publish <rid>       # self-contained: aplikacja + Worker + wbudowane rozszerzenia
#   build/build.sh tar     <rid>       # .tar.gz
#   build/build.sh zip     <rid>       # .zip (portable)
#   build/build.sh deb     <rid>       # .deb (linux-x64 / linux-arm64)
#   build/build.sh all     <rid>       # publish + pakiety właściwe dla RID + SHA256SUMS
#
# RID: win-x64 | linux-x64 | linux-arm64
# Zmienne: APP_VERSION (1.4.0 / v1.4.0-rc.1), READY_TO_RUN=true|false, CONFIGURATION=Release,
#          MAINTAINER="Imię <mail>"
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ART="$ROOT/artifacts"
DIST="$ART/dist"
CONFIGURATION="${CONFIGURATION:-Release}"
READY_TO_RUN="${READY_TO_RUN:-true}"
MAINTAINER="${MAINTAINER:-qbsss <noreply@qbsss.pl>}"

APP_NAME="EwidencjaHomeLab"
PKG_NAME="ewidencja-homelab"
APP_DIR="$ROOT/EwidencjaHomeLab"
APP_PROJ="$APP_DIR/EwidencjaHomeLab.csproj"
WORKER_PROJ="$ROOT/EwidencjaHomeLab.Extensions.Worker/EwidencjaHomeLab.Extensions.Worker.csproj"
BARCODE_PROJ="$ROOT/EwidencjaHomeLab.Extensions.Sample.Barcode/EwidencjaHomeLab.Extensions.Sample.Barcode.csproj"
WORKER_NAME="EwidencjaHomeLab.Extensions.Worker"

log() { printf '\n\033[1;36m==> %s\033[0m\n' "$*"; }
die() { printf '\033[1;31mBŁĄD: %s\033[0m\n' "$*" >&2; exit 1; }

# ---------------------------------------------------------------- wersja
resolve_version() {
  local raw="${APP_VERSION:-}"
  if [[ -z "$raw" ]]; then
    if ! raw="$(git -C "$ROOT" describe --tags --exact-match --match 'v[0-9]*' 2>/dev/null)"; then
      local sha run
      sha="$(git -C "$ROOT" rev-parse --short=8 HEAD 2>/dev/null || echo local)"
      run="${GITHUB_RUN_NUMBER:-${GITEA_RUN_NUMBER:-0}}"
      raw="0.0.0-dev.${run}+${sha}"
    fi
  fi
  VERSION="${raw#v}"
  [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([-+].+)?$ ]] \
    || die "Zła wersja '$VERSION' (oczekiwany SemVer, np. 1.2.3 albo 1.2.3-rc.1)"

  VERSION_CORE="${VERSION%%[-+]*}"                 # 1.2.3
  VERSION_NUMERIC="$VERSION_CORE.0"                # 1.2.3.0 (zasoby wersji exe/instalatora)
  local rest="${VERSION#"$VERSION_CORE"}"          # -rc.1+abc | +abc | ""
  rest="${rest%%+*}"                               # -rc.1 | ""
  VERSION_SUFFIX="${rest#-}"                       # rc.1 | ""
  FILE_VERSION="${VERSION//+/_}"                   # bez '+' w nazwach plików
  DEB_VERSION="$VERSION_CORE"
  if [[ -n "$VERSION_SUFFIX" ]]; then DEB_VERSION+="~${VERSION_SUFFIX//-/.}"; fi
}

dotnet_common() {
  COMMON=(-c "$CONFIGURATION" --nologo -v minimal
    "-p:VersionPrefix=$VERSION_CORE"
    "-p:InformationalVersion=$VERSION"
    -p:ContinuousIntegrationBuild=true
    -p:DebugType=none -p:DebugSymbols=false
    -p:GenerateDocumentationFile=false
    -p:PublishDocumentationFile=false
    -p:SkipExtensionCopy=true)
  if [[ -n "$VERSION_SUFFIX" ]]; then COMMON+=("-p:VersionSuffix=$VERSION_SUFFIX"); fi
}

check_rid() {
  case "${1:-}" in
    win-x64|linux-x64|linux-arm64) ;;
    *) die "Podaj RID: win-x64 | linux-x64 | linux-arm64" ;;
  esac
}

# ---------------------------------------------------------------- publish
manifest_id() {
  python3 -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8-sig"))["id"])' "$1"
}

prune() {
  find "$1" -type f -name '*.pdb' -delete
  local x
  while IFS= read -r -d '' x; do
    if [[ -f "${x%.xml}.dll" ]]; then rm -f "$x"; fi
  done < <(find "$1" -type f -name '*.xml' -print0)
}

verify() {
  local rid="$1" out="$2" exe="$APP_NAME" wk="$WORKER_NAME" missing=0
  if [[ "$rid" == win-* ]]; then exe+=".exe"; wk+=".exe"; fi

  need() { if [[ ! -e "$1" ]]; then printf 'BRAK: %s\n' "${1#"$out"/}" >&2; missing=1; fi; }
  need "$out/$exe"
  need "$out/Worker/$wk"
  need "$out/Assets/Lang/pl.json"
  need "$out/Assets/Lang/en.json"

  local dir
  for dir in "$out"/Extensions/*/; do
    need "${dir}manifest.json"
    python3 - "$dir" <<'PY' || missing=1
import json, os, sys
d = sys.argv[1]
m = json.load(open(os.path.join(d, "manifest.json"), encoding="utf-8-sig"))
bad = []
if not os.path.isfile(os.path.join(d, m["entryPoint"])):
    bad.append(m["entryPoint"])
for mig in (m.get("database") or {}).get("migrations") or []:
    f = mig.get("file") or "migrations/%s.json" % mig["id"]
    if not os.path.isfile(os.path.join(d, f)):
        bad.append(f)
if bad:
    print("BRAK w rozszerzeniu %s: %s" % (m["id"], ", ".join(bad)), file=sys.stderr)
    sys.exit(1)
PY
  done
  if (( missing != 0 )); then die "Niekompletny wynik publish (patrz wyżej)"; fi
}

publish() {
  local rid="$1"
  check_rid "$rid"
  command -v dotnet >/dev/null || die "Brak dotnet SDK (wymagany 10.x)"
  command -v python3 >/dev/null || die "Brak python3 (walidacja manifestów)"
  resolve_version
  dotnet_common

  # dwa csproj w jednym katalogu współdzielą obj/ i psują restore
  local extra
  extra="$(find "$APP_DIR" -maxdepth 1 -name '*.csproj' ! -name 'EwidencjaHomeLab.csproj' | head -n1)"
  [[ -z "$extra" ]] || die "Zbędny projekt obok aplikacji: ${extra#"$ROOT"/} – usuń go (konflikt obj/project.assets.json)"

  local out="$ART/$rid/app" tmp="$ART/$rid/ext-barcode"
  local rid_args=(-r "$rid" --self-contained true "-p:PublishReadyToRun=$READY_TO_RUN")
  rm -rf "$ART/$rid"
  mkdir -p "$out"

  log "Publish $APP_NAME $VERSION ($rid)"
  dotnet publish "$APP_PROJ" "${COMMON[@]}" "${rid_args[@]}" -o "$out"

  log "Publish Worker -> Worker/"
  dotnet publish "$WORKER_PROJ" "${COMMON[@]}" "${rid_args[@]}" -o "$out/Worker"

  log "Publish rozszerzenia Device Barcode -> Extensions/<id>/"
  dotnet publish "$BARCODE_PROJ" "${COMMON[@]}" -o "$tmp"
  local ext_id
  ext_id="$(manifest_id "$tmp/manifest.json")"
  mkdir -p "$out/Extensions"
  mv "$tmp" "$out/Extensions/$ext_id"

  prune "$out"
  verify "$rid" "$out"
  log "OK: $out ($(du -sh "$out" | cut -f1))"
}

need_published() { [[ -d "$ART/$1/app" ]] || die "Najpierw: $0 publish $1"; }

# ---------------------------------------------------------------- pakiety
make_zip() {
  local rid="$1"; resolve_version; need_published "$rid"
  command -v zip >/dev/null || die "Brak polecenia zip"
  local name="$APP_NAME-$FILE_VERSION-$rid-portable"
  mkdir -p "$DIST"
  rm -rf "$ART/$rid/$name" "$DIST/$name.zip"
  cp -al "$ART/$rid/app" "$ART/$rid/$name"
  (cd "$ART/$rid" && zip -qr9 "$DIST/$name.zip" "$name")
  rm -rf "$ART/$rid/$name"
  log "Utworzono $DIST/$name.zip"
}

make_tar() {
  local rid="$1"; resolve_version; need_published "$rid"
  local name="$APP_NAME-$FILE_VERSION-$rid"
  mkdir -p "$DIST"
  chmod 755 "$ART/$rid/app/$APP_NAME" "$ART/$rid/app/Worker/$WORKER_NAME"
  tar --sort=name --owner=0 --group=0 --numeric-owner \
      -C "$ART/$rid" --transform "s,^app,$name," \
      -czf "$DIST/$name.tar.gz" app
  log "Utworzono $DIST/$name.tar.gz"
}

make_deb() {
  local rid="$1"; resolve_version; need_published "$rid"
  local arch
  case "$rid" in
    linux-x64) arch=amd64 ;;
    linux-arm64) arch=arm64 ;;
    *) die "deb: nieobsługiwany RID '$rid'" ;;
  esac
  command -v dpkg-deb >/dev/null || die "Brak dpkg-deb"

   local base root opt="/opt/$PKG_NAME"
    base="$(mktemp -d)"
    root="$base/root"
    install -d -m 755 "$root" "$root/DEBIAN" "$root$opt" "$root/usr/bin" "$root/usr/share/applications"
  cp -a "$ART/$rid/app/." "$root$opt/"
  find "$root$opt" -type d -exec chmod 755 {} +
  find "$root$opt" -type f -exec chmod 644 {} +
  chmod 755 "$root$opt/$APP_NAME" "$root$opt/Worker/$WORKER_NAME"
  if [[ -f "$root$opt/createdump" ]]; then chmod 755 "$root$opt/createdump"; fi
  ln -s "$opt/$APP_NAME" "$root/usr/bin/$PKG_NAME"

  install -m 644 "$ROOT/packaging/linux/$PKG_NAME.desktop" "$root/usr/share/applications/$PKG_NAME.desktop"

  local icon_png="$ROOT/packaging/linux/$PKG_NAME.png" im=""
  if command -v magick >/dev/null; then im=magick; elif command -v convert >/dev/null; then im=convert; fi
  if [[ -f "$icon_png" ]]; then
    install -Dm644 "$icon_png" "$root/usr/share/icons/hicolor/256x256/apps/$PKG_NAME.png"
  elif [[ -n "$im" ]]; then
    install -d "$root/usr/share/icons/hicolor/32x32/apps"
    "$im" "$APP_DIR/Assets/icon.ico[0]" "$root/usr/share/icons/hicolor/32x32/apps/$PKG_NAME.png" || true
  fi

  local size
  size="$(du -sk --exclude=DEBIAN "$root" | cut -f1)"
  cat > "$root/DEBIAN/control" <<EOF
Package: $PKG_NAME
Version: $DEB_VERSION
Section: utils
Priority: optional
Architecture: $arch
Maintainer: $MAINTAINER
Installed-Size: $size
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libssl3t64 | libssl3, libicu78 | libicu76 | libicu74 | libicu72 | libicu70 | libicu67, libfontconfig1, libx11-6, libice6, libsm6, libxcursor1, libxext6, libxi6, libxrandr2
Recommends: libsecret-tools
Description: Ewidencja HomeLab – inwentarz sprzętu
 Aplikacja desktopowa (Avalonia, .NET) do prowadzenia inwentarza sprzętu
 z modułem rozszerzeń. Zawiera środowisko uruchomieniowe .NET.
EOF

  cat > "$root/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q /usr/share/applications || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
exit 0
EOF
  cp "$root/DEBIAN/postinst" "$root/DEBIAN/postrm"
  chmod 755 "$root/DEBIAN/postinst" "$root/DEBIAN/postrm"

  mkdir -p "$DIST"
  local deb="$DIST/${PKG_NAME}_${DEB_VERSION}_${arch}.deb"
  dpkg-deb --root-owner-group -Zxz -z6 --build "$root" "$deb"
  rm -rf "$base"
  log "Utworzono $deb"
}

checksums() {
  [[ -d "$DIST" ]] || return 0
  (cd "$DIST" && find . -maxdepth 1 -type f ! -name SHA256SUMS -printf '%f\n' | sort | xargs -r sha256sum > SHA256SUMS)
}

# ---------------------------------------------------------------- main
cmd="${1:-}"; rid="${2:-}"
case "$cmd" in
  version)
    resolve_version
    printf 'APP_VERSION=%s\nAPP_VERSION_NUMERIC=%s\nAPP_FILE_VERSION=%s\n' "$VERSION" "$VERSION_NUMERIC" "$FILE_VERSION"
    ;;
  publish) publish "$rid" ;;
  zip)  check_rid "$rid"; make_zip "$rid" ;;
  tar)  check_rid "$rid"; make_tar "$rid" ;;
  deb)  check_rid "$rid"; make_deb "$rid" ;;
  all)
    publish "$rid"
    case "$rid" in
      win-*)   make_zip "$rid" ;;
      linux-*) make_tar "$rid"; make_deb "$rid" ;;
    esac
    checksums
    ;;
  *) sed -n '2,15p' "${BASH_SOURCE[0]}"; exit 1 ;;
esac