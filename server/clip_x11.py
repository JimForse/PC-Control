# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 JimForse
"""Child process: owns the X11 selections named in its arguments with the text from stdin
and reports each time it is taken."""
import sys

import gi
gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, GLib, Gtk

if not Gtk.init_check([])[0]:
    sys.exit(1)
text = sys.stdin.buffer.read().decode()


def give(_widget, data, _info, _time):
    data.set_text(text, -1)
    print("taken", flush=True)


owner = Gtk.Invisible()
owner.realize()
owner.connect("selection-get", give)
for name in sys.argv[1:]:
    selection = Gdk.Atom.intern(name, False)
    for target in ("UTF8_STRING", "text/plain;charset=utf-8", "text/plain", "STRING"):
        Gtk.selection_add_target(owner, selection, Gdk.Atom.intern(target, False), 0)
    if not Gtk.selection_owner_set(owner, selection, Gdk.CURRENT_TIME):
        sys.exit(1)
print("ready", flush=True)
GLib.MainLoop().run()
