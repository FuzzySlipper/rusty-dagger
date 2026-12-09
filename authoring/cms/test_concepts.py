from unittest import TestCase

from studio_concepts import StudioConcepts


class StudioListing:
    """Studio's concept listing (`GET {api}/concepts`), kept in memory: a submit adds a candidate, an approval replaces
    the subject's view."""

    def __init__(self):
        self.candidates, self.approvals = [], []

    def __call__(self):
        return {"candidates": self.candidates, "approvals": self.approvals}

    def submit(self, subject, name, batch="b1"):
        id = len(self.candidates) + 1
        self.candidates.append({"id": id, "subject": subject, "batch": batch, "name": name, "file": f"{id}.png",
                                "sha256": "", "details": {"prompt": "A teal robe.", "seed": "1"},
                                "createdAt": "2026-12-09T00:00:00Z"})
        return id

    def approve(self, subject, candidate, view="front"):
        self.approvals = [a for a in self.approvals if (a["subject"], a["view"]) != (subject, view)]
        self.approvals.append({"subject": subject, "view": view, "candidateId": candidate,
                               "approvedAt": "2026-12-09T00:00:00Z"})

    def store(self):
        return StudioConcepts("http://hub/api/v1/p/test", fetch=self, ttl=0)


class StudioConceptsTests(TestCase):
    def setUp(self):
        self.studio = StudioListing()
        self.concepts = self.studio.store()

    def test_a_stage_shows_the_approved_views_with_studio_image_urls(self):
        front = self.studio.submit("npc-381", "Front A")
        back = self.studio.submit("npc-381", "Back A")
        self.studio.submit("npc-381", "Front B")
        self.studio.approve("npc-381", front)
        self.studio.approve("npc-381", back, "back")
        stage = self.concepts.stage("npc-381")
        self.assertEqual(len(stage["candidates"]), 3)
        self.assertEqual(stage["approved"]["url"], f"/api/v1/p/test/concept-images/{front}.png")
        self.assertEqual(stage["approvals"]["back"]["id"], back)
        self.assertIsNone(stage["approvals"]["left"])
        self.assertEqual(self.concepts.subjects(), ["npc-381"])

    def test_art_filed_under_an_earlier_id_stays_the_characters_own(self):
        front = self.studio.submit("npc-382", "Front A")
        self.studio.approve("npc-382", front)
        stage = self.concepts.stage("npc-381", ("npc-382",))
        self.assertEqual(stage["approved"]["id"], front)
        self.assertEqual(len(stage["candidates"]), 1)

    def test_merged_npcs_with_two_selections_require_a_new_choice(self):
        first = self.studio.submit("npc-382", "Front A")
        second = self.studio.submit("npc-383", "Front B")
        back = self.studio.submit("npc-382", "Back A")
        self.studio.approve("npc-382", first)
        self.studio.approve("npc-383", second)
        self.studio.approve("npc-382", back, "back")
        aliases = ("npc-382", "npc-383")
        stage = self.concepts.stage("npc-381", aliases)
        self.assertIsNone(stage["approved"])
        self.assertTrue(stage["conflict"])
        self.assertEqual(stage["approvals"]["back"]["id"], back)
        # Studio files the new choice under the current id, which outranks the earlier ids' approvals.
        self.studio.approve("npc-381", first)
        resolved = self.concepts.stage("npc-381", aliases)
        self.assertEqual(resolved["conflicts"], [])
        self.assertEqual(resolved["approved"]["id"], first)
        self.assertEqual(resolved["approvals"]["back"]["id"], back)

    def test_a_listing_is_read_again_once_it_is_ttl_seconds_old(self):
        reads = []
        concepts = StudioConcepts("http://hub/api/v1/p/test", fetch=lambda: reads.append(1) or self.studio(), ttl=60)
        concepts.stage("npc-381")
        concepts.subjects()
        self.assertEqual(len(reads), 1)
