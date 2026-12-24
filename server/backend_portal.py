# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 JimForse
"""Wayland sessions: the xdg-desktop-portal RemoteDesktop + ScreenCast interfaces."""
import itertools
import os
import re
import threading
import time

import capture
import keymap
from capture import Gst
import gi
gi.require_version("Gio", "2.0")
from gi.repository import Gio, GLib

BUS = "org.freedesktop.portal.Desktop"
PATH = "/org/freedesktop/portal/desktop"
RD = "org.freedesktop.portal.RemoteDesktop"
SC = "org.freedesktop.portal.ScreenCast"
CB = "org.freedesktop.portal.Clipboard"
MIMES = ["text/plain;charset=utf-8", "text/plain", "UTF8_STRING"]
BUTTONS = {"left": 0x110, "right": 0x111, "middle": 0x112}

SELECT_ALL = [keymap.keysym("ctrl"), keymap.keysym("a")]
STUCK = ("The desktop's permission service (xdg-desktop-portal) does not answer right now. This can pass "
         "by itself: try again once in a minute. If it does not, the user can restart it: "
         "systemctl --user restart xdg-desktop-portal")
counter = itertools.count(1)
loop_started = False


def start_loop():
    global loop_started
    if not loop_started:
        threading.Thread(target=GLib.MainLoop().run, daemon=True).start()
        loop_started = True


def check_stuck(error):
    if error.matches(Gio.io_error_quark(), Gio.IOErrorEnum.TIMED_OUT):
        raise RuntimeError(STUCK)


class PortalBackend:
    def __init__(self):
        self.bus = Gio.bus_get_sync(Gio.BusType.SESSION)
        self.session = self.pipe = None
        self.closed = threading.Event()
        self.clipboard, self.text, self.sent = False, b"", threading.Event()
        self.held, self.pos, self.ratio = False, (0, 0), 1
        start_loop()
        self.gnome = self.bus.call_sync(
            "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner",
            GLib.Variant("(s)", ("org.gnome.Mutter.RemoteDesktop",)), None, 0, 5000, None).unpack()[0]
        try:
            self._open()
        except BaseException:
            self.close()
            raise

    def _call(self, iface, method, args, reply=None):
        try:
            return self.bus.call_sync(BUS, PATH, iface, method, args,
                                      GLib.VariantType(reply) if reply else None, 0, 15000, None)
        except GLib.Error as e:
            check_stuck(e)
            raise

    def _property(self, iface, name, default, dest=BUS, path=PATH):
        try:
            return self.bus.call_sync(dest, path, "org.freedesktop.DBus.Properties", "Get",
                                      GLib.Variant("(ss)", (iface, name)), None, 0, 5000,
                                      None).unpack()[0]
        except GLib.Error as e:
            if dest == BUS:
                check_stuck(e)
            return default

    def _request(self, iface, method, sig, args, options, timeout=15):
        """Portal calls answer through a Response signal on a Request object."""
        token = f"pcc{next(counter)}"
        sender = self.bus.get_unique_name()[1:].replace(".", "_")
        path = f"{PATH}/request/{sender}/{token}"
        done, box = threading.Event(), []

        def on_response(_c, _s, _p, _i, _n, params):
            box.append(params.unpack())
            done.set()

        sub = self.bus.signal_subscribe(BUS, "org.freedesktop.portal.Request", "Response",
                                        path, None, 0, on_response)
        try:
            options = {**options, "handle_token": GLib.Variant("s", token)}
            self._call(iface, method, GLib.Variant(sig, (*args, options)))
            if not done.wait(timeout):
                raise RuntimeError("The user did not answer the permission window in time")
        finally:
            self.bus.signal_unsubscribe(sub)
        code, results = box[0]
        if code == 1:
            raise RuntimeError("The user did not allow control. Do not ask again unless they want it.")
        if code:
            raise RuntimeError(f"The desktop portal refused {method}")
        return results

    def _open(self):
        if not self._property(RD, "version", 0):
            raise RuntimeError("This Wayland desktop has no remote control portal. GNOME and KDE "
                               "Plasma have one; otherwise the user can log in with an X11 session.")
        r = self._request(RD, "CreateSession", "(a{sv})", (),
                          {"session_handle_token": GLib.Variant("s", f"pccs{next(counter)}")})
        self.session = r["session_handle"]
        self.bus.signal_subscribe(BUS, "org.freedesktop.portal.Session", "Closed", self.session,
                                  None, 0, lambda *_: self.closed.set())
        self._request(RD, "SelectDevices", "(oa{sv})", (self.session,),
                      {"types": GLib.Variant("u", 3)})
        cursor = 2 if self._property(SC, "AvailableCursorModes", 1) & 2 else 1
        self._request(SC, "SelectSources", "(oa{sv})", (self.session,),
                      {"types": GLib.Variant("u", 1), "multiple": GLib.Variant("b", False),
                       "cursor_mode": GLib.Variant("u", cursor)})
        if self._property(CB, "version", 0):
            try:
                self.bus.signal_subscribe(BUS, CB, "SelectionTransfer", PATH, None, 0, self._send_text)
                self._call(CB, "RequestClipboard", GLib.Variant("(oa{sv})", (self.session, {})))
            except GLib.Error:
                pass
        r = self._request(RD, "Start", "(osa{sv})", (self.session, ""), {}, timeout=50)
        if r.get("devices", 0) & 3 != 3 or not r.get("streams"):
            raise RuntimeError("The user has to allow both screen sharing and remote interaction")
        self.clipboard = r.get("clipboard_enabled", False)
        self.node, props = r["streams"][0]
        self.logical, self.position = props.get("size"), props.get("position", (0, 0))
        self.monitor = self._monitor()
        try:
            reply, fds = self.bus.call_with_unix_fd_list_sync(
                BUS, PATH, SC, "OpenPipeWireRemote", GLib.Variant("(oa{sv})", (self.session, {})),
                GLib.VariantType("(h)"), 0, 15000, None, None)
        except GLib.Error as e:
            check_stuck(e)
            raise
        fd = fds.get(reply.unpack()[0])
        self.pipe = Gst.parse_launch(
            f"pipewiresrc fd={fd} path={self.node} always-copy=true ! video/x-raw ! "
            "appsink name=out sync=false max-buffers=1 drop=true")
        self.sink = self.pipe.get_by_name("out")
        self.pipe.set_state(Gst.State.PLAYING)

    def alive(self):
        return bool(self.session) and not self.closed.is_set()

    def close(self):
        if self.pipe:
            self.pipe.set_state(Gst.State.NULL)
            self.pipe = None
        if self.session and not self.closed.is_set():
            try:
                self.bus.call_sync(BUS, self.session, "org.freedesktop.portal.Session", "Close",
                                   None, None, 0, 2000, None)
            except GLib.Error:
                pass
        self.closed.set()

    def _monitor(self):
        """Mode and scale of the shared monitor right now, as far as the desktop tells."""
        try:
            if self.gnome:
                _, monitors, logical, _ = self.bus.call_sync(
                    "org.gnome.Mutter.DisplayConfig", "/org/gnome/Mutter/DisplayConfig",
                    "org.gnome.Mutter.DisplayConfig", "GetCurrentState", None, None, 0, 5000,
                    None).unpack()
                return [(place[2], mode[0]) for place in logical if place[:2] == self.position
                        for name in place[5] for m in monitors if m[0] == name
                        for mode in m[1] if mode[6].get("is-current")]
            info = self.bus.call_sync("org.kde.KWin", "/KWin", "org.kde.KWin", "supportInformation",
                                      None, None, 0, 5000, None).unpack()[0]
            return re.findall(r"Geometry: (%d,%d,\S+)" % self.position, info)
        except GLib.Error:
            return None

    def outdated(self):
        """After a change of scale GNOME ignores positions and KDE puts them in the wrong place."""
        return self._monitor() != self.monitor

    def check_stop(self):
        self._check_alive()
        if self.outdated():
            raise RuntimeError("The display settings changed, so positions are no longer valid. "
                               "Take a new screenshot: the user will be asked for permission again.")

    def _check_alive(self):
        if not self.alive():
            raise RuntimeError("The user stopped control")

    def grab(self):
        # Frames only arrive when the screen changes, so the last one is the current picture.
        for _ in range(100):
            self._check_alive()
            sample = self.sink.get_property("last-sample")
            if sample:
                return sample
            time.sleep(0.1)
        raise capture._error(self.pipe, "No picture arrived from the desktop")

    def input_size(self, frame):
        width, height = self.logical or frame
        self.ratio = frame[0] / width if self.gnome else 1
        return width, height

    def _notify(self, method, sig, *args):
        self._check_alive()
        self._call(RD, method, GLib.Variant(f"(oa{{sv}}{sig})", (self.session, {}, *args)))

    def move(self, x, y):
        if self.ratio == 1:
            self._notify("NotifyPointerMotionAbsolute", "udd", self.node, x, y)
        elif self.held:  # no detours while dragging
            self._notify("NotifyPointerMotion", "dd", x - self.pos[0], y - self.pos[1])
        else:
            # GNOME divides the position by the display scale, contrary to the portal documentation,
            # while the portal only lets through values within the logical size. So go as far as
            # that allows and make the rest of the way as a relative move.
            px, py = x * self.ratio, y * self.ratio
            ax, ay = min(px, self.logical[0] - 1), min(py, self.logical[1] - 1)
            self._notify("NotifyPointerMotionAbsolute", "udd", self.node, ax, ay)
            if (ax, ay) != (px, py):
                self._notify("NotifyPointerMotion", "dd",
                             (px - ax) / self.ratio, (py - ay) / self.ratio)
        self.pos = x, y

    def button(self, name, down):
        self._notify("NotifyPointerButton", "iu", BUTTONS[name], int(down))
        self.held = down

    def scroll(self, direction, amount):
        axis = 0 if direction in ("up", "down") else 1
        step = -1 if direction in ("up", "left") else 1
        for _ in range(amount):
            self._notify("NotifyPointerAxisDiscrete", "ui", axis, step)
            time.sleep(0.03)

    def _send_text(self, _c, _s, _p, _i, _n, params):
        session, _mime, serial = params.unpack()
        if session != self.session:
            return
        ok = False
        try:
            reply, fds = self.bus.call_with_unix_fd_list_sync(
                BUS, PATH, CB, "SelectionWrite", GLib.Variant("(ou)", (session, serial)),
                GLib.VariantType("(h)"), 0, 5000, None, None)
            with os.fdopen(fds.get(reply.unpack()[0]), "wb") as f:
                f.write(self.text)
            ok = True
        except (GLib.Error, OSError):
            pass
        try:
            self._call(CB, "SelectionWriteDone", GLib.Variant("(oub)", (session, serial, ok)))
        except (GLib.Error, RuntimeError):
            pass
        self.sent.set()

    def _in_overview(self):
        return self.gnome and self._property("org.gnome.Shell", "OverviewActive", False,
                                             "org.gnome.Shell", "/org/gnome/Shell")

    def type(self, text, terminal=False):
        """Returns whether anything took the text."""
        if not self.clipboard:
            return self._type_keys(text)
        # Paste: that works with any layout, and the desktop tells when an app takes the text.
        self.text = text.encode()
        self._call(CB, "SetSelection", GLib.Variant("(oa{sv})", (
            self.session, {"mime_types": GLib.Variant("as", MIMES)})))
        time.sleep(0.15)  # clipboard managers read it right away
        if self._paste(["ctrl", "shift", "v"] if terminal else ["ctrl", "v"]):
            return True
        # GNOME's search field matches Ctrl+V by letter: on a layout without "v" that only moves
        # the focus there, and closing search results can take it away again, hence two rounds.
        # Elsewhere Shift+Insert could paste an unrelated selection.
        return self._in_overview() and (self._paste(["shift", "Insert"])
                                        or self._paste(["ctrl", "v"])
                                        or self._paste(["shift", "Insert"]))

    def _paste(self, keys):
        self.sent.clear()
        self.key(keys)
        if not self.sent.wait(0.8):
            return False
        time.sleep(0.15)  # let the app insert it before the next key
        return True

    def _type_keys(self, text):
        """Desktops without a clipboard portal: only characters of the active layout."""
        layout = keymap.active(self.gnome)
        found = {ch: layout.find(keymap.keysym("\r" if ch == "\n" else ch)) for ch in text}
        missing = "".join(ch for ch in found if not found[ch])
        if missing:
            raise ValueError(f"The active keyboard layout ({layout.name}) cannot type {missing!r}. "
                             "Switch the layout first (GNOME: key super+space).")
        for ch in text:
            self._press(found[ch], 0.005)
        return True

    def key(self, names):
        """Press keys together. Returns a note if a character was pressed by position."""
        keys, layout, note = [keymap.keysym(n) for n in names], keymap.active(self.gnome), None
        if len(keys) > 1:
            if keys == SELECT_ALL and layout is not layout.latin and self._in_overview():
                self.key(["Home"])  # the search field would ignore Ctrl+A here
                return self.key(["shift", "End"])
            layout = layout.latin
        codes = []
        for name, sym in zip(names, keys):
            found = layout.find(sym)
            if not found:
                found = layout.latin.find(sym)
                note = (f"{name!r} is not on the active keyboard layout ({layout.name}): its key was "
                        "pressed by position and gave another character. Use type for text.")
            if not found:
                raise ValueError(f"No key for {name!r} on this keyboard")
            codes += [c for c in found if c not in codes]
        self._press(codes, 0.02)
        return note

    def _press(self, codes, delay):
        pressed = []
        try:
            for c in codes:
                self._notify("NotifyKeyboardKeycode", "iu", c, 1)
                pressed.append(c)
                time.sleep(delay)
        finally:
            for c in reversed(pressed):
                self._notify("NotifyKeyboardKeycode", "iu", c, 0)
                time.sleep(delay / 2)
