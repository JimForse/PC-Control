# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 JimForse
"""GStreamer helpers: raw video sample -> JPEG."""
import gi
gi.require_version("Gst", "1.0")
from gi.repository import Gst

Gst.init(None)


def size(sample):
    s = sample.get_caps().get_structure(0)
    return s.get_value("width"), s.get_value("height")


def _error(pipe, fallback):
    m = pipe.get_bus().pop_filtered(Gst.MessageType.ERROR)
    return RuntimeError(m.parse_error()[0].message if m else fallback)


def jpeg(sample, max_edge, box=None):
    w, h = size(sample)
    x0, y0, x1, y1 = box or (0, 0, w, h)
    cw, ch = x1 - x0, y1 - y0
    k = min(1, max_edge / max(cw, ch))
    ow, oh = max(1, round(cw * k)), max(1, round(ch * k))
    pipe = Gst.parse_launch(
        "appsrc name=src format=time ! videoconvert ! "
        f"videocrop left={x0} top={y0} right={w - x1} bottom={h - y1} ! videoscale ! "
        f"video/x-raw,width={ow},height={oh},pixel-aspect-ratio=1/1 ! videoconvert ! "
        "jpegenc quality=85 ! appsink name=out sync=false")
    try:
        src = pipe.get_by_name("src")
        src.set_property("caps", sample.get_caps())
        pipe.set_state(Gst.State.PLAYING)
        src.emit("push-buffer", sample.get_buffer().copy())
        src.emit("end-of-stream")
        got = pipe.get_by_name("out").emit("try-pull-sample", 10 * Gst.SECOND)
        if not got:
            raise _error(pipe, "Could not encode the screenshot")
        buf = got.get_buffer()
        return bytes(buf.extract_dup(0, buf.get_size())), (ow, oh)
    finally:
        pipe.set_state(Gst.State.NULL)


def grab_x11():
    pipe = Gst.parse_launch("ximagesrc num-buffers=1 use-damage=false show-pointer=true ! "
                            "appsink name=out sync=false")
    try:
        pipe.set_state(Gst.State.PLAYING)
        got = pipe.get_by_name("out").emit("try-pull-sample", 10 * Gst.SECOND)
        if not got:
            raise _error(pipe, "Could not capture the X11 screen")
        return got
    finally:
        pipe.set_state(Gst.State.NULL)
