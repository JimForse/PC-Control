# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 JimForse
"""X11 sessions: xdotool for input, ximagesrc for the picture."""
import os
import select
import shutil
import subprocess
import sys
import time

import capture
import keymap

BUTTONS = {"left": "1", "middle": "2", "right": "3"}
WHEEL = {"up": "4", "down": "5", "left": "6", "right": "7"}
QUESTION = ("Claude wants to see the screen and control the mouse and keyboard.\n"
            "Allow until Claude is closed?\n\n"
            "Emergency stop: move the mouse to the top left corner of the screen.\n\n\n"
            "Claude хочет видеть экран и управлять мышкой и клавиатурой.\n"
            "Разрешить до закрытия Claude?\n\n"
            "Экстренная остановка: уведите мышку в левый верхний угол экрана.")


def ask():
    if shutil.which("zenity"):
        cmd = ["zenity", "--question", "--title=PC Control", "--text=" + QUESTION]
    elif shutil.which("kdialog"):
        cmd = ["kdialog", "--title", "PC Control", "--yesno", QUESTION]
    else:
        raise ImportError("zenity")
    try:
        ok = subprocess.run(cmd, timeout=50, stdout=subprocess.DEVNULL).returncode == 0
    except subprocess.TimeoutExpired:
        raise RuntimeError("The user did not answer the permission window in time")
    if not ok:
        raise RuntimeError("The user did not allow control. Do not ask again unless they want it.")


class X11Backend:
    def __init__(self):
        if not shutil.which("xdotool"):
            raise ImportError("xdotool")
        ask()
        self.open = True
        self.clip = None

    def run(self, *args):
        r = subprocess.run(["xdotool", *args], capture_output=True, text=True, timeout=60)
        if r.returncode or "No such key name" in r.stderr:
            raise RuntimeError(r.stderr.strip() or "xdotool failed")
        return r.stdout

    def alive(self):
        return self.open

    def close(self):
        self.open = False
        if self.clip:
            self.clip.kill()
            self.clip.wait()
            self.clip = None

    def outdated(self):
        return False

    def check_stop(self):
        pos = dict(l.split("=") for l in self.run("getmouselocation", "--shell").split())
        if pos["X"] == "0" and pos["Y"] == "0":
            self.close()
            raise RuntimeError("The user stopped control (mouse in the top-left corner)")

    def grab(self):
        return capture.grab_x11()

    def input_size(self, frame):
        return frame

    def move(self, x, y):
        # (0, 0) is the user's stop signal, so never go there ourselves.
        x, y = int(x), int(y)
        self.run("mousemove", str(max(x, 1)), str(max(y, 1)))

    def button(self, name, down):
        self.run("mousedown" if down else "mouseup", BUTTONS[name])

    def scroll(self, direction, amount):
        self.run("click", "--repeat", str(amount), "--delay", "30", WHEEL[direction])

    def type(self, text, terminal=False):
        """Returns whether anything took the text."""
        # xdotool remaps keys for letters missing from the layout and apps can lose them,
        # so paste instead: that works with any layout.
        # Terminals paste PRIMARY on Shift+Insert. Elsewhere leave it alone: a text field drops
        # its selection when PRIMARY changes hands, so the text would not replace it.
        selections, keys = ((["PRIMARY", "CLIPBOARD"], ["shift", "Insert"]) if terminal
                            else (["CLIPBOARD"], ["ctrl", "v"]))
        old, self.clip = self.clip, subprocess.Popen(
            [sys.executable, os.path.join(os.path.dirname(os.path.abspath(__file__)), "clip_x11.py"),
             *selections],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0,
            env={**os.environ, "GDK_BACKEND": "x11"})
        self.clip.stdin.write(text.encode())
        self.clip.stdin.close()
        ready = self.clip.stdout.readline()
        if old:
            old.kill()
            old.wait()
        if not ready:
            raise RuntimeError("Cannot set the clipboard. Ask the user to run: "
                               "sudo apt install gir1.2-gtk-3.0")
        self._taken(0.15)  # clipboard managers read it right away
        self.key(keys)
        if not self._taken(0.8):
            return False
        time.sleep(0.15)  # let the app insert it before the next key
        return True

    def _taken(self, timeout):
        fd = self.clip.stdout.fileno()
        return bool(select.select([fd], [], [], timeout)[0] and os.read(fd, 4096))

    def key(self, names):
        self.run("key", "--", "+".join(keymap.x11_name(n) for n in names))
