#!/usr/bin/env bash
# Runs every test, including those that open windows, on a private Xvfb with a temporary home folder and no session bus or sound server.
# TOOLS_TEST_SESSION=wayland with --filter WaylandNoticeTests checks what a Wayland session shows.
# XVFB_ROOT may name a folder with extracted Xvfb and openbox packages. Extra arguments go to dotnet test.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
display=:${TOOLS_TEST_DISPLAY:-93}
root=${XVFB_ROOT:-}
socket=/tmp/.X11-unix/X${display#:}
[ ! -e "$socket" ] || { echo "Display $display is in use. Set TOOLS_TEST_DISPLAY." >&2; exit 1; }

dotnet build "$here" -v q -clp:ErrorsOnly

# The temporary folder is left for the system to clean, so this script deletes nothing.
work=$(mktemp -d "${TMPDIR:-/tmp}/sharex-tools-gui.XXXXXX")
mkdir -p "$work/run" "$work/home"
chmod 700 "$work/run"
pids=()
cleanup() { for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done; }
trap cleanup EXIT

isolated=(env -u WAYLAND_DISPLAY -u WAYLAND_SOCKET -u DBUS_STARTER_ADDRESS
    DISPLAY="$display" XDG_SESSION_TYPE="${TOOLS_TEST_SESSION:-x11}" HOME="$work/home" XDG_RUNTIME_DIR="$work/run"
    XDG_CONFIG_HOME="$work/home/.config" XDG_DATA_HOME="$work/home/.local/share" XDG_CACHE_HOME="$work/home/.cache"
    DBUS_SESSION_BUS_ADDRESS="unix:path=$work/run/nobus" PULSE_SERVER="${TOOLS_TEST_PULSE:-unix:$work/run/nopulse}"
    DOTNET_ROOT="$(dirname "$(readlink -f "$(command -v dotnet)")")" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
    NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}" PATH="$PATH:$HOME/.local/bin")
xlibs=(LD_LIBRARY_PATH="${root:+$root/usr/lib/x86_64-linux-gnu:$root/usr/lib}" XDG_CONFIG_DIRS="$root/etc/xdg"
    XDG_DATA_DIRS="$root/usr/share:/usr/share")

"${isolated[@]}" "${xlibs[@]}" "$root/usr/bin/Xvfb" "$display" -screen 0 1600x1000x24 -nolisten tcp >"$work/xvfb.log" 2>&1 &
pids+=($!)
for _ in $(seq 50); do [ -e "$socket" ] && break; sleep 0.1; done
"${isolated[@]}" "${xlibs[@]}" "$root/usr/bin/openbox" --config-file "$root/etc/xdg/openbox/rc.xml" >"$work/openbox.log" 2>&1 &
pids+=($!)
sleep 1
"${isolated[@]}" SHAREX_TOOLS_GUI_TESTS=1 dotnet test "$here" --no-build "$@"
