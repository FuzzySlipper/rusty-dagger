"""Studio's concept art, read by the plugin: each character's candidates and approved views."""

from collections import defaultdict
import json
import threading
import time
from urllib.parse import urlsplit
from urllib.request import urlopen

VIEWS = ("front", "left", "right", "back")


class StudioConcepts:
    """Studio files concept art under a character's current id, so art filed before a merge stays under the earlier id
    until it is moved: a stage gathers both, as the character's other records do."""

    def __init__(self, api, fetch=None, ttl=5.0):
        self.images = urlsplit(api).path.rstrip("/") + "/concept-images/"
        self.fetch = fetch or (lambda: json.load(urlopen(api.rstrip("/") + "/concepts", timeout=30)))
        self.ttl = ttl
        self.lock = threading.Lock()
        self.read_at = None
        self.index = None

    def listing(self):
        """Candidates and approvals by subject, read again once the last read is `ttl` seconds old."""
        with self.lock:
            if self.read_at is None or time.monotonic() - self.read_at >= self.ttl:
                listing = self.fetch()
                candidates, approvals = defaultdict(list), defaultdict(list)
                for row in listing["candidates"]:
                    candidates[row["subject"]].append(self.candidate(row))
                for row in listing["approvals"]:
                    approvals[row["subject"]].append(row)
                self.index, self.read_at = (candidates, approvals), time.monotonic()
            return self.index

    def subjects(self):
        return sorted(self.listing()[0])

    def stage(self, subject, aliases=()):
        candidates_by, approvals_by = self.listing()
        subjects = (subject, *aliases)
        candidates = sorted((c for s in subjects for c in candidates_by.get(s, ())), key=lambda c: c["id"])
        approvals = [a for s in subjects for a in approvals_by.get(s, ())]
        images = {candidate["id"]: candidate for candidate in candidates}
        selected_views, conflicts = {}, []
        for view in VIEWS:
            view_approvals = [row for row in approvals if row["view"] == view]
            selected = next((row for row in view_approvals if row["subject"] == subject), None)
            if selected is None and view_approvals:
                if len({row["candidateId"] for row in view_approvals}) == 1:
                    selected = view_approvals[0]
                else:
                    conflicts.append(view)
            candidate = images.get(selected["candidateId"]) if selected else None
            selected_views[view] = candidate | {"approvedAt": selected["approvedAt"]} if candidate else None
        return {"id": subject, "candidates": candidates, "approvals": selected_views, "conflicts": conflicts,
                "approved": selected_views["front"], "conflict": "front" in conflicts}

    def candidate(self, row):
        return {"id": row["id"], "subject": row["subject"], "batch": row["batch"], "name": row["name"],
                "url": self.images + row["file"], "details": row["details"], "createdAt": row["createdAt"]}
