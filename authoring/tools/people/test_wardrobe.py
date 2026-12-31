"""A person's build is known by the recipe and the rules it was made from."""

import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).with_name("wardrobe")))
import wardrobe


class WardrobeStateTests(unittest.TestCase):
    def setUp(self):
        self.book = {"dyes": {"teal": "#1f6f73"}, "people": {"381": {"body": "man"}, "383": {"body": "stout"}}}
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.bodies = Path(folder.name) / "bodies.json"
        self.sculpt(man=0.3, stout=0.9)
        for name, value in {"OUT": Path(folder.name), "BODIES": self.bodies}.items():
            patch = mock.patch.object(wardrobe, name, value)
            patch.start()
            self.addCleanup(patch.stop)

    def sculpt(self, **waists):
        self.bodies.write_text(json.dumps({"custom": [{"key": k, "recipe": {"waistFat": v}} for k, v in waists.items()]}))

    def built(self, who, rules=None):
        (wardrobe.OUT / who).mkdir()
        made = {"recipe": wardrobe.recipe(self.book, who), "rules": rules or wardrobe.rules()}
        (wardrobe.OUT / who / "built.json").write_text(json.dumps(made))

    def test_only_the_changed_person_goes_stale(self):
        self.built("381")
        self.built("383")
        self.book["people"]["383"]["body"] = "man"
        self.assertEqual("built", wardrobe.state(self.book, "381"))
        self.assertEqual("recipe changed", wardrobe.state(self.book, "383"))

    def test_a_body_sculpted_again_makes_whoever_has_it_stale(self):
        self.built("381")
        self.built("383")
        self.sculpt(man=0.3, stout=0.7)
        self.assertEqual("built", wardrobe.state(self.book, "381"))
        self.assertEqual("recipe changed", wardrobe.state(self.book, "383"))

    def test_a_shared_dye_makes_everyone_stale(self):
        self.built("381")
        self.book["dyes"]["teal"] = "#000000"
        self.assertEqual("recipe changed", wardrobe.state(self.book, "381"))

    def test_changed_rules_and_missing_builds_are_told_apart(self):
        self.built("381", rules="older")
        self.assertEqual("rules changed", wardrobe.state(self.book, "381"))
        self.assertEqual("not built", wardrobe.state(self.book, "383"))


if __name__ == "__main__":
    unittest.main()
