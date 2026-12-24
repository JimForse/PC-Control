# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 JimForse
"""Find the desktop session: apps may start MCP servers with a trimmed environment."""
import os
import subprocess

NAMES = ("DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY", "DBUS_SESSION_BUS_ADDRESS",
         "XDG_RUNTIME_DIR", "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP")


def _fill(pairs):
    for p in pairs:
        k, _, v = p.partition("=")
        if k in NAMES and v:
            os.environ.setdefault(k, v)


def restore():
    try:
        with open(f"/proc/{os.getppid()}/environ", "rb") as f:
            _fill(f.read().decode(errors="replace").split("\0"))
    except OSError:
        pass
    run = os.environ.setdefault("XDG_RUNTIME_DIR", f"/run/user/{os.getuid()}")
    if os.path.exists(f"{run}/bus"):
        os.environ.setdefault("DBUS_SESSION_BUS_ADDRESS", f"unix:path={run}/bus")
    if not (os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY")):
        try:
            _fill(subprocess.run(["systemctl", "--user", "show-environment"], timeout=5,
                                 capture_output=True, text=True).stdout.splitlines())
        except (OSError, subprocess.SubprocessError):
            pass


def is_wayland():
    kind = os.environ.get("XDG_SESSION_TYPE")
    return kind == "wayland" or (kind != "x11" and bool(os.environ.get("WAYLAND_DISPLAY")))
