#!/usr/bin/python3
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 JimForse
import pathlib
import zipfile

root = pathlib.Path(__file__).resolve().parent
out = root / "pc-control-windows.mcpb"
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for f in [root / "manifest.json", root / "README.md", root / "LICENSE", *sorted((root / "server").iterdir())]:
        z.write(f, f.relative_to(root))
print(out)
