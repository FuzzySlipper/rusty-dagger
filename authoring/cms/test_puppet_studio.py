"""Tests for the embedded Puppet Studio host & reverse proxy in Rusty Dagger CMS."""

from __future__ import annotations

from http import HTTPStatus
import json
from pathlib import Path
import threading
import unittest
from urllib.request import Request, urlopen

from library import Library
from server import Workspace, make_server


class PuppetStudioCmsIntegrationTests(unittest.TestCase):
    def test_status_and_proxy_routes(self):
        cms_dir = Path(__file__).resolve().parent
        repo_root = cms_dir.parents[1]
        ps_root = repo_root.parent / "puppet-studio"
        if not (ps_root / "studio/web").is_dir():
            self.skipTest("sibling puppet-studio checkout not available")

        # Point at a tiny temp character folder so starting Puppet Studio is instant
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            char_dir = tmp_path / "npc-test"
            (char_dir / "00-brief").mkdir(parents=True)
            (char_dir / "00-brief/npc.json").write_text(json.dumps({"name": "Test NPC", "walker": True}), encoding="utf-8")
            (char_dir / "01-concept/approved").mkdir(parents=True)
            (char_dir / "01-concept/approved/front.png").write_bytes(b"fake-png")

            links = tmp_path / "links.json"
            links.write_text("{}", encoding="utf-8")
            merges = tmp_path / "merges.json"
            merges.write_text("{}", encoding="utf-8")
            npcs = tmp_path / "npcs"
            npcs.mkdir()

            lib = Library(npcs, repo_root.parent / "asset-pipeline", tmp_path, repo=repo_root)
            ws = Workspace(lib, links, merges)
            srv = make_server("127.0.0.1", 0, ws)
            port = srv.server_port
            th = threading.Thread(target=srv.serve_forever, daemon=True)
            th.start()
            try:
                # 1. Start Puppet Studio via CMS API
                req = Request(
                    f"http://127.0.0.1:{port}/api/puppet-studio/start",
                    data=b"{}",
                    headers={"Content-Type": "application/json"},
                    method="POST",
                )
                with urlopen(req, timeout=15) as resp:
                    self.assertEqual(resp.status, HTTPStatus.OK)
                    data = json.loads(resp.read().decode("utf-8"))
                self.assertTrue(data["running"], data)
                self.assertEqual(data["baseUrl"], "/puppet-studio/")

                # 2. Verify reverse proxy serves Go Puppet Studio health & splat catalog
                with urlopen(f"http://127.0.0.1:{port}/puppet-studio/api/health", timeout=10) as resp:
                    health = json.loads(resp.read().decode("utf-8"))
                self.assertEqual(health["status"], "ok")
                self.assertEqual(health["engine"], "puppet-go")

                with urlopen(f"http://127.0.0.1:{port}/puppet-studio/api/splat/catalog", timeout=10) as resp:
                    cat = json.loads(resp.read().decode("utf-8"))
                kinds = {t["kind"] for t in cat["tools"]}
                self.assertEqual(kinds, {"normal", "optional", "check", "fix"})

                # 3. Verify npc-test was discovered natively by Go pipeline
                with urlopen(f"http://127.0.0.1:{port}/puppet-studio/api/pipeline/assets", timeout=10) as resp:
                    assets = json.loads(resp.read().decode("utf-8"))
                self.assertEqual([a["id"] for a in assets["assets"]], ["npc-test"])
            finally:
                ws.puppet_studio.stop()
                srv.shutdown()
                srv.server_close()


if __name__ == "__main__":
    unittest.main()
