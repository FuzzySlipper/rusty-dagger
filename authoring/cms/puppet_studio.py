"""On-demand embedded Puppet Studio host & same-origin reverse proxy for Rusty Dagger CMS."""

from __future__ import annotations

import atexit
from http import HTTPStatus
import http.client
import json
import os
from pathlib import Path
import socket
import subprocess
import threading
import time
from urllib.parse import urlsplit

from router import Response, Router

_HOP_BY_HOP = frozenset({
    "connection", "keep-alive", "proxy-authenticate", "proxy-authorization",
    "te", "trailers", "transfer-encoding", "upgrade", "host", "content-length",
})


def _pick_free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


class PuppetStudioHost:
    """Manages a local `puppet serve <workspace>` child process and proxies `/puppet-studio/*`."""

    def __init__(self, repo_root: Path, dagger_characters: Path | None, asset_pipeline: Path | None = None):
        self.repo_root = Path(repo_root).resolve()
        self.asset_pipeline = Path(asset_pipeline).resolve() if asset_pipeline else (self.repo_root.parent / "asset-pipeline")
        default_ws = Path(dagger_characters).resolve() if dagger_characters else (self.repo_root / "local/art/generated/people/dagger-characters")
        self._active_workspace = default_ws
        self._lock = threading.Lock()
        self._proc: subprocess.Popen | None = None
        self._port = 0
        self._last_error: str | None = None
        atexit.register(self.stop)

    def resolve_puppet_studio_root(self) -> Path | None:
        env = os.environ.get("PUPPET_STUDIO")
        candidates = []
        if env:
            candidates.append(Path(env))
        candidates.extend([
            self.repo_root.parent / "puppet-studio",
            Path.home() / "dev/puppet-studio",
        ])
        for cand in candidates:
            if (cand / "studio/web").is_dir() and ((cand / "bin/puppet").is_file() or (cand / "bin/puppet-studio").is_file() or (cand / "studio/puppet_studio/cli.py").is_file()):
                return cand.resolve()
        return None

    def workspace_presets(self) -> list[dict[str, str]]:
        presets: list[dict[str, str]] = [
            {
                "id": "dagger-characters",
                "label": "Rusty Dagger Characters (dagger-characters)",
                "path": str((self.repo_root / "local/art/generated/people/dagger-characters").resolve()),
            }
        ]
        if self.asset_pipeline and (self.asset_pipeline / "outputs/characters").is_dir():
            presets.append({
                "id": "asset-pipeline",
                "label": "Asset Pipeline Generic (outputs/characters)",
                "path": str((self.asset_pipeline / "outputs/characters").resolve()),
            })
        ps = self.resolve_puppet_studio_root()
        if ps and (ps / "workspace").is_dir():
            presets.append({
                "id": "puppet-studio-ws",
                "label": "puppet-studio/workspace",
                "path": str((ps / "workspace").resolve()),
            })
        return presets

    def _is_running_locked(self) -> bool:
        return self._proc is not None and self._proc.poll() is None and self._port > 0

    def snapshot(self) -> dict:
        with self._lock:
            running = self._is_running_locked()
            port = self._port if running else 0
            ws = str(self._active_workspace)
            err = self._last_error
        ps = self.resolve_puppet_studio_root()
        return {
            "running": running,
            "workspace": ws,
            "port": port,
            "baseUrl": "/puppet-studio/",
            "puppetStudioPath": str(ps) if ps else None,
            "error": err,
            "presets": self.workspace_presets(),
        }

    def _stop_locked(self) -> None:
        if self._proc is not None:
            try:
                if self._proc.poll() is None:
                    self._proc.terminate()
                    try:
                        self._proc.wait(timeout=3)
                    except subprocess.TimeoutExpired:
                        self._proc.kill()
            except OSError:
                pass
            if self._proc.stderr is not None:
                try:
                    self._proc.stderr.close()
                except OSError:
                    pass
            self._proc = None
        self._port = 0

    def stop(self) -> dict:
        with self._lock:
            self._stop_locked()
        return self.snapshot()

    def ensure_started(self, workspace_override: str | None = None, restart: bool = False) -> dict:
        with self._lock:
            target = Path(workspace_override).resolve() if workspace_override else self._active_workspace
            if not restart and self._is_running_locked() and target == self._active_workspace:
                return self._snapshot_locked()

            self._stop_locked()
            ps = self.resolve_puppet_studio_root()
            if ps is None:
                self._last_error = "puppet-studio checkout not found (set PUPPET_STUDIO or clone beside rusty-dagger)."
                return self._snapshot_locked()

            target.mkdir(parents=True, exist_ok=True)
            port = _pick_free_port()

            go_bin = ps / "bin/puppet"
            wrapper = ps / "bin/puppet-studio"
            if go_bin.is_file() and os.access(go_bin, os.X_OK):
                cmd = [str(go_bin), "serve", str(target), "--host", "127.0.0.1", "--port", str(port)]
            elif wrapper.is_file() and os.access(wrapper, os.X_OK):
                cmd = [str(wrapper), "serve", str(target), "--host", "127.0.0.1", "--port", str(port)]
            else:
                cmd = ["python3", "-m", "puppet_studio.cli", "serve", str(target), "--host", "127.0.0.1", "--port", str(port)]

            env = dict(os.environ)
            env["PUPPET_STUDIO_ROOT"] = str(ps)
            env["RUSTY_DAGGER"] = str(self.repo_root)
            if self.asset_pipeline and self.asset_pipeline.is_dir():
                env["ASSET_PIPELINE"] = str(self.asset_pipeline)
                vendor = self.asset_pipeline / "src/AssetWorkbench.Web/web/node_modules"
                if vendor.is_dir():
                    env.setdefault("PUPPET_STUDIO_SPLAT_VENDOR", str(vendor))
            studio_pkg = str(ps / "studio")
            env["PYTHONPATH"] = f"{studio_pkg}:{env['PYTHONPATH']}" if env.get("PYTHONPATH") else studio_pkg

            try:
                proc = subprocess.Popen(
                    cmd,
                    cwd=str(ps),
                    env=env,
                    stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.PIPE,
                )
            except OSError as exc:
                self._last_error = f"Failed to start puppet-studio: {exc}"
                return self._snapshot_locked()

            self._proc = proc
            self._port = port
            self._active_workspace = target
            self._last_error = None

            deadline = time.monotonic() + 12.0
            while time.monotonic() < deadline:
                if proc.poll() is not None:
                    stderr = ""
                    try:
                        stderr = (proc.stderr.read() or b"").decode("utf-8", errors="replace").strip() if proc.stderr else ""
                    except OSError:
                        pass
                    self._last_error = stderr or f"puppet-studio exited with code {proc.returncode}"
                    self._stop_locked()
                    return self._snapshot_locked()
                try:
                    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=1.5)
                    conn.request("GET", "/api/health")
                    resp = conn.getresponse()
                    resp.read()
                    conn.close()
                    if 200 <= resp.status < 300:
                        return self._snapshot_locked()
                except OSError:
                    pass
                time.sleep(0.12)

            self._last_error = "Timed out waiting for puppet-studio /api/health"
            self._stop_locked()
            return self._snapshot_locked()

    def _snapshot_locked(self) -> dict:
        running = self._is_running_locked()
        ps = self.resolve_puppet_studio_root()
        return {
            "running": running,
            "workspace": str(self._active_workspace),
            "port": self._port if running else 0,
            "baseUrl": "/puppet-studio/",
            "puppetStudioPath": str(ps) if ps else None,
            "error": self._last_error,
            "presets": self.workspace_presets(),
        }

    def proxy(self, method: str, raw_target: str, req_headers: dict[str, str], body: bytes | None) -> Response:
        parsed = urlsplit(raw_target)
        if parsed.path == "/puppet-studio":
            loc = "/puppet-studio/" + (f"?{parsed.query}" if parsed.query else "")
            return Response(b"", HTTPStatus.FOUND, "text/plain; charset=utf-8", headers={"Location": loc})

        status = self.ensure_started()
        if not status["running"] or not status["port"]:
            return Response(
                {"error": status.get("error") or "Puppet Studio failed to start."},
                HTTPStatus.SERVICE_UNAVAILABLE,
            )

        subpath = parsed.path[len("/puppet-studio"):] or "/"
        upstream_target = subpath + (f"?{parsed.query}" if parsed.query else "")

        fwd_headers = {}
        for k, v in req_headers.items():
            if k.lower() not in _HOP_BY_HOP:
                fwd_headers[k] = v

        try:
            conn = http.client.HTTPConnection("127.0.0.1", int(status["port"]), timeout=90)
            conn.request(method, upstream_target, body=body if method not in ("GET", "HEAD") else None, headers=fwd_headers)
            resp = conn.getresponse()
            data = resp.read()
            resp_headers: dict[str, str] = {}
            ctype = "application/octet-stream"
            for k, v in resp.getheaders():
                kl = k.lower()
                if kl in _HOP_BY_HOP:
                    continue
                if kl == "content-type":
                    ctype = v
                else:
                    resp_headers[k] = v
            conn.close()
            return Response(data, HTTPStatus(resp.status), ctype, headers=resp_headers)
        except OSError as exc:
            return Response({"error": f"Puppet Studio proxy error: {exc}"}, HTTPStatus.BAD_GATEWAY)


def register_routes(router: Router, host: PuppetStudioHost) -> None:
    router.get("/api/puppet-studio/status", lambda _req: host.snapshot())

    def handle_start(req):
        body = req.json() if req.raw_body else {}
        if not isinstance(body, dict):
            body = {}
        ws = body.get("workspace")
        restart = bool(body.get("restart", False))
        return host.ensure_started(workspace_override=ws if isinstance(ws, str) and ws.strip() else None, restart=restart)

    router.post("/api/puppet-studio/start", handle_start)
    router.post("/api/puppet-studio/stop", lambda _req: host.stop())
