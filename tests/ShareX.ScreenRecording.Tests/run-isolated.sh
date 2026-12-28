#!/usr/bin/env bash
# Runs the recorder tests on a private Xvfb, D-Bus, PipeWire and mock portal. Nothing here touches the real session.
# XVFB_ROOT can point to a directory with extracted xvfb, openbox and dbus-daemon packages.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
if [ "${1:-}" != --inside ]; then
    root=${XVFB_ROOT:-}
    export PATH="${root:+$root/usr/bin:}$PATH" LD_LIBRARY_PATH="${root:+$root/usr/lib/x86_64-linux-gnu}"
    work=$(mktemp -d "${TMPDIR:-/tmp}/sharex-rec-test.XXXXXX")
    mkdir -m 700 "$work/run" "$work/state" "$work/config"
    mkdir -p "$work/config/pipewire/pipewire.conf.d"
    cat > "$work/config/pipewire/pipewire.conf.d/test.conf" <<'CONF'
context.objects = [
  { factory = adapter args = { factory.name = support.null-audio-sink node.name = test-sink node.description = "Test Sink"
      media.class = Audio/Sink audio.position = [ FL FR ] object.linger = true } }
  { factory = adapter args = { factory.name = support.null-audio-sink node.name = test-mic node.description = "Test Mic"
      media.class = Audio/Source/Virtual audio.position = [ FL FR ] object.linger = true } }
]
CONF
    trap 'rm -rf "$work"' EXIT
    env -u WAYLAND_DISPLAY -u WAYLAND_SOCKET -u DISPLAY -u XAUTHORITY -u DBUS_SESSION_BUS_ADDRESS -u PULSE_SERVER -u PIPEWIRE_REMOTE \
        XDG_SESSION_TYPE=x11 XDG_RUNTIME_DIR="$work/run" XDG_STATE_HOME="$work/state" XDG_CONFIG_HOME="$work/config" \
        SHAREX_TEST_WORK="$work" dbus-run-session -- "$0" --inside "$@"
    exit
fi
shift
work=$SHAREX_TEST_WORK
trap 'kill $(jobs -p) 2>/dev/null || true; wait 2>/dev/null || true' EXIT
Xvfb -displayfd 3 -screen 0 1280x720x24 -nolisten tcp 3> "$work/display" 2> "$work/xvfb.log" &
for _ in $(seq 100); do [ -s "$work/display" ] && break; sleep 0.1; done
DISPLAY=:$(cat "$work/display"); export DISPLAY
[ "$DISPLAY" != : ] || { cat "$work/xvfb.log"; exit 1; }
root=${XVFB_ROOT:-}
XDG_CONFIG_DIRS="$root/etc/xdg" XDG_DATA_DIRS="$root/usr/share:/usr/share" openbox > "$work/openbox.log" 2>&1 &
pipewire 2> "$work/pipewire.log" &
sleep 0.5
# The policy profile has no device monitors, so real sound cards and cameras are never opened.
wireplumber -p policy 2> "$work/wireplumber.log" &
pipewire-pulse 2> "$work/pulse.log" &
sleep 1
gst-launch-1.0 -q videotestsrc is-live=true pattern=solid-color foreground-color=0xffff0000 \
    ! video/x-raw,format=BGRx,width=320,height=480,framerate=2/1 ! videobox right=-320 fill=blue \
    ! pipewiresink mode=provide stream-properties="props,node.name=test-screen,media.class=Video/Source" 2> "$work/screen.log" &
python3 "$here/mock_portal.py" "$work/portal.log" 2> "$work/portal.err" &
sleep 1
export SHAREX_TEST_DISPLAY=$DISPLAY
status=0
dotnet test "$here" "$@" || status=$?
if [ -n "${SHAREX_TEST_LOGS:-}" ]; then
    for log in "$work"/*.log "$work"/*.err; do echo "== $log"; tail -20 "$log"; done
fi
exit $status
