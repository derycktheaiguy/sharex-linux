"""A ScreenCast portal that approves everything and shares the test PipeWire node. For run-isolated.sh only."""
import json, os, socket, subprocess, sys
from gi.repository import Gio, GLib

XML = """<node>
<interface name="org.freedesktop.portal.ScreenCast">
<method name="CreateSession"><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
<method name="SelectSources"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
<method name="Start"><arg type="o" direction="in"/><arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
<method name="OpenPipeWireRemote"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="h" direction="out"/></method>
<property name="version" type="u" access="read"/><property name="AvailableCursorModes" type="u" access="read"/>
</interface>
<interface name="org.sharex.Test"><method name="EndSharing"/></interface>
<interface name="org.freedesktop.portal.Session"><method name="Close"/><signal name="Closed"><arg type="a{sv}"/></signal></interface>
</node>"""
INFO = Gio.DBusNodeInfo.new_for_xml(XML)
LOG = open(sys.argv[1], "a", buffering=1)
sessions, tokens = {}, 0


def node_id():
    for item in json.loads(subprocess.check_output(["pw-dump"])):
        if ((item.get("info") or {}).get("props") or {}).get("node.name") == "test-screen":
            return item["id"]
    raise RuntimeError("no test-screen node")


def respond(connection, sender, options, results):
    path = "/org/freedesktop/portal/desktop/request/%s/%s" % (sender[1:].replace(".", "_"), options["handle_token"])
    response = GLib.Variant("(ua{sv})", (0, results))
    GLib.timeout_add(20, lambda: connection.emit_signal(sender, path, "org.freedesktop.portal.Request", "Response", response) and False)
    return GLib.Variant("(o)", (path,))


def call(connection, sender, path, interface, method, parameters, invocation):
    global tokens
    args = parameters.unpack()
    LOG.write(json.dumps([method, args]) + "\n")
    if method == "CreateSession":
        session = "/org/freedesktop/portal/desktop/session/%s/%s" % (sender[1:].replace(".", "_"), args[0]["session_handle_token"])
        sessions[session] = connection.register_object(session, INFO.interfaces[2], call, None, None)
        invocation.return_value(respond(connection, sender, args[0], {"session_handle": GLib.Variant("s", session)}))
    elif method == "SelectSources":
        invocation.return_value(respond(connection, sender, args[1], {}))
    elif method == "Start":
        tokens += 1
        stream = (node_id(), {"position": GLib.Variant("(ii)", (100, 50)), "size": GLib.Variant("(ii)", (640, 480))})
        invocation.return_value(respond(connection, sender, args[2], {
            "streams": GLib.Variant("a(ua{sv})", [stream]), "restore_token": GLib.Variant("s", "token%d" % tokens)}))
    elif method == "OpenPipeWireRemote":
        remote = socket.socket(socket.AF_UNIX)
        remote.connect(os.environ["XDG_RUNTIME_DIR"] + "/pipewire-0")
        fds = Gio.UnixFDList.new()
        invocation.return_value_with_unix_fd_list(GLib.Variant("(h)", (fds.append(remote.fileno()),)), fds)
        remote.close()
    elif method == "EndSharing":
        for session in list(sessions):
            connection.emit_signal(None, session, "org.freedesktop.portal.Session", "Closed", GLib.Variant("(a{sv})", ({},)))
        invocation.return_value(None)
    elif method == "Close":
        connection.unregister_object(sessions.pop(path))
        invocation.return_value(None)


def get(connection, sender, path, interface, name):
    return GLib.Variant("u", 5 if name == "version" else 7)


def acquired(connection, name):
    for interface in INFO.interfaces[:2]:
        connection.register_object("/org/freedesktop/portal/desktop", interface, call, get, None)


Gio.bus_own_name(Gio.BusType.SESSION, "org.freedesktop.portal.Desktop", Gio.BusNameOwnerFlags.NONE, acquired, None, None)
GLib.MainLoop().run()
