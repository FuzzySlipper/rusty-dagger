#!/usr/bin/env python3
"""pictures.py GLB DIR: DIR/figure.webp (front, three-quarter, side and back), face.webp and walk.webp, for the wardrobe page."""

import base64
import io
import os
import subprocess
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from PIL import Image
from playwright.sync_api import sync_playwright

STUDIO = Path(os.environ.get("ASSET_STUDIO") or Path.home() / "dev/asset-studio")
STAND = {"clip": "idle", "time": 0.15}
SHEETS = {
    "figure": ([STAND | {"yaw": y, "height": 2.05} for y in (0, 35, 90, 180)], 420, 900),
    "face": ([STAND | {"yaw": y, "height": 0.42, "bone": "head", "lift": 0.075} for y in (0, 35)], 480, 480),
    "walk": ([{"clip": "walk", "time": 0.27 * i, "yaw": 50, "height": 2.05} for i in range(4)], 420, 900),
}


def viewer():
    return subprocess.run(
        [STUDIO / "node_modules/.bin/esbuild", Path(__file__).with_name("view.js"), "--bundle", "--format=iife"],
        env=os.environ | {"NODE_PATH": str(STUDIO / "packages/parahuman/node_modules")},
        check=True,
        stdout=subprocess.PIPE,
    ).stdout


def main(glb, out):
    files = {
        "/": (b'<body><script src="/view.js"></script>', "text/html"),
        "/view.js": (viewer(), "text/javascript"),
        "/figure.glb": (Path(glb).read_bytes(), "model/gltf-binary"),
    }

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            data, kind = files.get(self.path, (b"", "text/plain"))
            self.send_response(200 if self.path in files else 404)
            self.send_header("Content-Type", kind)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    with sync_playwright() as p:
        browser = p.chromium.launch(
            args=["--use-gl=angle", "--use-angle=vulkan", "--ignore-gpu-blocklist", "--enable-gpu"]
        )
        page = browser.new_page()
        page.on("pageerror", lambda e: print("page:", e))
        page.goto(f"http://127.0.0.1:{server.server_port}/")
        page.wait_for_function("window.ready")
        page.evaluate("load('/figure.glb')")
        for name, (views, w, h) in SHEETS.items():
            png = page.evaluate("([v, w, h]) => shoot(v, w, h)", [views, w, h]).split(",")[1]
            Image.open(io.BytesIO(base64.b64decode(png))).convert("RGB").save(Path(out) / f"{name}.webp", quality=88)
        browser.close()
    server.shutdown()


if __name__ == "__main__":
    main(*sys.argv[1:])
