#!/bin/bash
# This experiment is confined to the isolated, ephemeral Ubuntu ARM64 VM.
set -euo pipefail
cd "$(dirname "$0")"
profiles=/sys/kernel/security/apparmor/profiles
label=wayfarer-681-shell-1248
bundle=/wayfarer-681/wayfarer-browsers
exe=$bundle/chromium_headless_shell-1248/chrome-headless-shell-linux-arm64/chrome-headless-shell
policy=kernel.apparmor_restrict_unprivileged_userns
test "$(sysctl -n "$policy")" = 1
test "$(cat /sys/module/apparmor/parameters/enabled)" = Y
test "$(cat /proc/self/attr/current)" = unconfined
test "$(uname -m)" = aarch64
test "$(realpath -e "$exe")" = "$exe"
test "$(stat -c %h "$exe")" = 1
test "$(jq -r '.browsers[]|select(.name=="chromium-headless-shell").revision' /wayfarer-681/probe/.playwright/package/browsers.json)" = 1248
echo "0f696dbaf73f8cfe8e387a5f41e2ff822b96526d57d8aac952f10899ff59d29e  $exe" | sha256sum -c -
install -o root -g root -m 600 candidate /wayfarer-681/probe/681.profile
profile=/wayfarer-681/probe/681.profile
echo "3b95b7af07d22c81c7d31977db893d13a4b2f82978513c82483950920f00ed01  $profile" | sha256sum -c -
cat "$profile"
apparmor_parser -Q -K "$profile"
test -s /etc/os-release
cat "$profiles" > /wayfarer-681/probe/before.profiles
test -s /wayfarer-681/probe/before.profiles
if grep -E 'wayfarer-681|/wayfarer-681/wayfarer-browsers' /wayfarer-681/probe/before.profiles; then exit 1; fi

# Prevent traversal by other users, including through the revision directory.
test "$(getent group wayfarer | cut -d: -f4)" = ""
test "$(getent passwd | awk -F: -v g="$(id -g wayfarer)" '$4==g{print $1}')" = wayfarer
chown root:wayfarer "$bundle" "$exe"
chmod 0750 "$bundle" "$exe"
namei -l "$exe"
test "$(stat -c '%U:%G:%a' /wayfarer-681)" = root:wayfarer:750
test -z "$(find / -maxdepth 0 \( ! -user root -o -perm /022 \) -print)"
unsafe=$(find /wayfarer-681 ! -type l \( ! -user root -o -perm /022 \) -print -quit)
test -z "$unsafe"
runuser -u wayfarer -- test -x "$exe"
runuser -u wayfarer -- test ! -w "$exe"
runuser -u wayfarer -- test ! -w "$(dirname "$exe")"
runuser -u nobody -- test ! -x "$exe"
echo 'Verified root ownership, service access, write protection and unrelated UID exclusion'
# Check the ordinary service has no attached browser profile before the single launch.
test "$(runuser -u wayfarer -- cat /proc/self/attr/current)" = unconfined
echo

# Never replace a loaded profile. Remove only our own addition, even on failure.
cleanup() {
  local primary=$? failed=0
  set +e
  systemctl stop wayfarer681.service >/dev/null 2>&1
  if pgrep -u wayfarer; then failed=1; fi
  apparmor_parser -K -R "$profile" || failed=1
  cat "$profiles" > /wayfarer-681/probe/after.profiles || failed=1
  test -s /wayfarer-681/probe/after.profiles || failed=1
  if grep -F "$label" /wayfarer-681/probe/after.profiles; then failed=1; fi
  test "$(sysctl -n "$policy")" = 1 || failed=1
  echo "primary=$primary cleanup_error=$failed restriction=$(sysctl -n "$policy")"
  if (( primary )); then exit "$primary"; fi
  exit "$failed"
}
apparmor_parser -K -a "$profile"
trap cleanup EXIT
grep -F "$label " "$profiles"
test "$(sysctl -n "$policy")" = 1
test "$(runuser -u nobody -- cat /proc/self/attr/current)" = unconfined
echo 'Unrelated UID still unconfined under global restriction=1'
python3 -I observe.py "$1"
