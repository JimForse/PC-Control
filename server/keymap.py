# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 JimForse
"""Which keys type which characters on the keyboard layout that is active right now."""
import configparser
import ctypes
import functools

import gi
gi.require_version("Gio", "2.0")
from gi.repository import Gio, GLib

# Common names of keys -> their X11 names.
ALIASES = {"ctrl": "Control_L", "control": "Control_L", "shift": "Shift_L", "alt": "Alt_L",
           "altgr": "ISO_Level3_Shift", "super": "Super_L", "win": "Super_L", "windows": "Super_L",
           "cmd": "Super_L", "meta": "Super_L", "enter": "Return", "esc": "Escape",
           "del": "Delete", "ins": "Insert", "pageup": "Prior", "pagedown": "Next",
           "arrowup": "Up", "arrowdown": "Down", "arrowleft": "Left", "arrowright": "Right"}
SHIFT, ALTGR = 0xFFE1, 0xFE03
LEVELS = ((), (SHIFT,), (ALTGR,))  # modifiers that select the character printed on a key


class Names(ctypes.Structure):
    _fields_ = [(n, ctypes.c_char_p) for n in ("rules", "model", "layout", "variant", "options")]


u32, ptr = ctypes.c_uint32, ctypes.c_void_p
xkb = ctypes.CDLL("libxkbcommon.so.0")
for name, result, args in (
        ("context_new", ptr, [ctypes.c_int]),
        ("keymap_new_from_names", ptr, [ptr, ctypes.POINTER(Names), ctypes.c_int]),
        ("keymap_min_keycode", u32, [ptr]), ("keymap_max_keycode", u32, [ptr]),
        ("keymap_key_get_syms_by_level", ctypes.c_int,
         [ptr, u32, u32, u32, ctypes.POINTER(ctypes.POINTER(u32))]),
        ("keysym_from_name", u32, [ctypes.c_char_p, ctypes.c_int]),
        ("keysym_get_name", ctypes.c_int, [u32, ctypes.c_char_p, ctypes.c_size_t]),
        ("keysym_to_utf32", u32, [u32]), ("utf32_to_keysym", u32, [u32])):
    f = getattr(xkb, "xkb_" + name)
    f.restype, f.argtypes = result, args


def keysym(name):
    """Key symbol of a character ("a", "?") or of a named key ("ctrl", "Return")."""
    if len(name) == 1:
        sym = xkb.xkb_utf32_to_keysym(ord(name))
    else:
        sym = xkb.xkb_keysym_from_name(ALIASES.get(name.lower(), name).encode(), 1)
    if not sym:
        raise ValueError(f"Unknown key: {name!r}")
    return sym


def x11_name(name):
    buf = ctypes.create_string_buffer(64)
    xkb.xkb_keysym_get_name(keysym(name), buf, 64)
    return buf.value.decode()


class Keymap:
    def __init__(self, layout, variant, options):
        self.name, self.keys = layout, {}
        names = Names(None, None, layout.encode(), variant.encode(), options.encode())
        kmap = xkb.xkb_keymap_new_from_names(xkb.xkb_context_new(0), ctypes.byref(names), 0)
        if not kmap:
            raise ValueError(f"Unknown keyboard layout: {layout}")
        syms = ctypes.POINTER(u32)()
        for level in range(len(LEVELS)):
            for code in range(xkb.xkb_keymap_min_keycode(kmap), xkb.xkb_keymap_max_keycode(kmap) + 1):
                n = xkb.xkb_keymap_key_get_syms_by_level(kmap, code, 0, level, ctypes.byref(syms))
                for sym in syms[:max(n, 0)]:
                    char = xkb.xkb_keysym_to_utf32(sym)
                    if char > 32 and not 0xFF80 <= sym <= 0xFFBD:  # the keypad depends on Num Lock
                        sym = xkb.xkb_utf32_to_keysym(char)  # one symbol per character
                    self.keys.setdefault(sym, (code - 8, level))
        # Apps match shortcuts on a layout without Latin letters by the position on a US keyboard.
        self.latin = self if ord("a") in self.keys else load("us", "", options)

    def find(self, sym):
        """evdev codes to press together for a key symbol, or None if the layout lacks it."""
        if sym not in self.keys:
            return None
        code, level = self.keys[sym]
        return [self.keys[m][0] for m in LEVELS[level]] + [code]


load = functools.lru_cache(maxsize=None)(Keymap)


def _gnome():
    schema = "org.gnome.desktop.input-sources"
    if not Gio.SettingsSchemaSource.get_default().lookup(schema, True):
        raise LookupError(schema)
    s = Gio.Settings.new(schema)
    # The most recently used source is the current one, unless every window has its own.
    sources = s.get_value("mru-sources").unpack() or s.get_value("sources").unpack()
    if s.get_boolean("per-window") or not sources or sources[0][0] != "xkb":
        raise LookupError("layout")
    layout, _, variant = sources[0][1].partition("+")
    return layout, variant, ",".join(s.get_strv("xkb-options"))


def _kde():
    conf = configparser.ConfigParser(strict=False, interpolation=None)
    conf.read(GLib.get_user_config_dir() + "/kxkbrc")
    if conf.get("Layout", "Use", fallback="") == "true":
        layouts, variants, options = (conf.get("Layout", k, fallback="")
                                      for k in ("LayoutList", "VariantList", "Options"))
    else:  # the system-wide setting
        layouts, variants, options = (
            Gio.bus_get_sync(Gio.BusType.SYSTEM).call_sync(
                "org.freedesktop.locale1", "/org/freedesktop/locale1",
                "org.freedesktop.DBus.Properties", "Get",
                GLib.Variant("(ss)", ("org.freedesktop.locale1", k)), None, 0, 3000, None).unpack()[0]
            for k in ("X11Layout", "X11Variant", "X11Options"))
    try:
        i = Gio.bus_get_sync(Gio.BusType.SESSION).call_sync(
            "org.kde.keyboard", "/Layouts", "org.kde.KeyboardLayouts", "getLayout", None, None,
            Gio.DBusCallFlags.NO_AUTO_START, 3000, None).unpack()[0]
    except GLib.Error:
        i = 0  # not offered when there is only one layout
    return layouts.split(",")[i], (variants.split(",") + [""] * 9)[i], options


def active(gnome):
    """Keymap of the current layout, or the US one if the desktop does not tell."""
    try:
        return load(*(_gnome() if gnome else _kde()))
    except (GLib.Error, LookupError, ValueError, configparser.Error):
        return load("us", "", "")
