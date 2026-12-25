"""Check the published sensor rasters independently of the recognition worker."""
import json
import sys
import unittest
from math import cos, radians, sin
from pathlib import Path

import cv2
import numpy as np


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "lab"))
import make_samples as samples


# Expected (tabs, perforated tabs, pieces including the outer rail after all cuts).
EXPECTED = {
    "01-panel": (16, 8, 5),
    "02-loop": (1, 0, 2),
    "03-rotated": (3, 1, 2),
    "04-fixture": (3, 1, 2),
    "05-negative": (0, 0, 1),
    "06-shared": (6, 1, 3),
    "07-light": (4, 1, 2),
}


def truth(case):
    return json.loads((ROOT / "samples" / case / "truth.json").read_text(encoding="utf-8"))


def frame(case, light):
    data = (ROOT / "samples" / case / f"{light}.png").read_bytes()
    return cv2.imdecode(np.frombuffer(data, np.uint8), cv2.IMREAD_UNCHANGED)


def probe(plane, center, deg, along, across):
    a = radians(deg)
    x = center[0] + along * cos(a) - across * sin(a)
    y = center[1] + along * sin(a) + across * cos(a)
    points = np.column_stack((x, y)).astype(np.float32).reshape(1, -1, 2)
    return cv2.remap(plane, points, None, cv2.INTER_LINEAR)[0]


class TestSamples(unittest.TestCase):
    def test_inventory(self):
        self.assertEqual(set(samples.CASES), set(EXPECTED))
        size = 0
        for case, (count, perforated, _) in EXPECTED.items():
            with self.subTest(case=case):
                data = truth(case)
                self.assertEqual(data["scale"], .1)
                self.assertTrue(data["name"])
                self.assertEqual(len(data["tabs"]), count)
                self.assertEqual(sum(t["kind"] == "perforated" for t in data["tabs"]), perforated)
                shape = frame(case, "top").shape
                self.assertEqual(shape[2], 3)
                if case == "01-panel":
                    self.assertEqual(shape[:2], (900, 1440))
                lights = ["top", "back"]
                if case in ("01-panel", "04-fixture"):
                    lights += ["left", "right", "up", "down"]
                for light in lights:
                    img = frame(case, light)
                    self.assertEqual(img.shape, shape)
                    self.assertEqual(img.dtype, np.uint8)
                size += sum(p.stat().st_size for p in (ROOT / "samples" / case).iterdir())
        self.assertLess(size, 20_000_000)

    def test_gap_drills_width_and_round_ends(self):
        # Probe the stored backlit images, without using the generator's masks.
        for case in EXPECTED:
            back = frame(case, "back")[:, :, 1]
            top = cv2.cvtColor(frame(case, "top"), cv2.COLOR_BGR2GRAY)
            for tab in truth(case)["tabs"]:
                center, deg = tab["center"], tab["angle"]
                with self.subTest(case=case, center=center):
                    self.assertIn(tab["kind"], ("solid", "perforated"))
                    self.assertTrue(0 <= deg < 180)
                    gap, w = tab["gap_px"], tab["slot_px"]
                    s = np.arange(-gap/2 - 9, gap/2 + 9, .25)
                    bright = probe(back, center, deg, s, 0) > 128
                    self.assertTrue(bright[0] and bright[-1])
                    changes = s[1:][bright[1:] != bright[:-1]]
                    self.assertGreaterEqual(len(changes), 2)
                    self.assertAlmostEqual(changes[0], -gap/2, delta=1.25)
                    self.assertAlmostEqual(changes[-1], gap/2, delta=1.25)
                    if tab["kind"] == "solid":
                        self.assertEqual(len(changes), 2)
                    else:
                        holes = changes[1:-1].reshape(-1, 2)
                        self.assertGreaterEqual(len(holes), 3)
                        self.assertTrue(np.all(np.abs(np.diff(holes.mean(axis=1)) - 7) < 1.5))
                    normal = np.arange(-w, w, .25)
                    for sign in (-1, 1):
                        shoulder = sign * (gap/2 + w/8)
                        body = sign * (gap/2 + w/2 + 7)
                        head = probe(back, center, deg, shoulder, normal) > 128
                        slot = probe(back, center, deg, body, normal) > 128
                        self.assertAlmostEqual(.25 * slot.sum(), w, delta=1.5)
                        self.assertAlmostEqual(.25 * head.sum(), .66 * w, delta=2.0)
                        strip = probe(top, center, deg, body, np.array([-w, 0, w]))
                        contrast = float(strip[1]) - strip[[0, 2]].mean()
                        self.assertGreater(contrast if case == "07-light" else -contrast, 25)

    def test_virtual_separation(self):
        for case, (_, _, pieces) in EXPECTED.items():
            with self.subTest(case=case):
                material = (frame(case, "back")[:, :, 1] < 128).astype(np.uint8)
                self.assertEqual(cv2.connectedComponents(material, connectivity=4)[0] - 1, 1)
                cuts = []
                for tab in truth(case)["tabs"]:
                    c = np.array(tab["center"])
                    a = radians(tab["angle"])
                    vec = (tab["gap_px"] + tab["slot_px"]) / 2 * np.array([cos(a), sin(a)])
                    p, q = np.rint([c - vec, c + vec]).astype(int)
                    cuts.append((tuple(p), tuple(q), 0, tab["slot_px"] + 1))
                # Leaving any single labelled tab in place must join two pieces.
                for kept in range(-1, len(cuts)):
                    after = material.copy()
                    for i, cut in enumerate(cuts):
                        if i != kept:
                            cv2.line(after, *cut)
                    actual = cv2.connectedComponents(after, connectivity=4)[0] - 1
                    self.assertEqual(actual, pieces - int(kept >= 0), f"Kept tab {kept}")

    def test_single_slot_and_false_interruptions(self):
        back = (frame("02-loop", "back")[:, :, 1] > 128).astype(np.uint8)
        _, _, stats, _ = cv2.connectedComponentsWithStats(back)
        # The exterior is also bright, and touches the upper left corner.
        self.assertEqual(sum(x > 0 and area > 500 for x, _, _, _, area in stats[1:]), 1)
        data = truth("04-fixture")
        self.assertEqual(len(data["occlusions"]), 2)
        for obj in data["occlusions"]:
            x, y = map(round, obj["center"])
            self.assertLess(int(frame("04-fixture", "top")[y, x-30, 1]), 55)
            self.assertGreater(int(frame("04-fixture", "top")[y, x, 1]), 100)
            self.assertGreater(frame("04-fixture", "back")[y, x-30:x+31, 1].min(), 200)

    def test_shadow_direction(self):
        # Top and left sides of the first daughterboard, away from holes/tabs.
        for first, other, y, x, dy, dx in [
            ("left", "right", 155, 101, 0, 9),
            ("up", "down", 86, 212, 9, 0),
        ]:
            a = frame("01-panel", first)[:, :, 1].astype(float)
            b = frame("01-panel", other)[:, :, 1].astype(float)
            self.assertLess(a[y, x] - b[y, x], -10)
            self.assertGreater(a[y+dy, x+dx] - b[y+dy, x+dx], 10)

    def test_reproduction(self):
        # Render directly in memory. Do not overwrite any published frame.
        for case, (name, build, directional) in samples.CASES.items():
            with self.subTest(case=case):
                scene = build()
                data = truth(case)
                self.assertEqual(name, data["name"])
                self.assertEqual(scene.tabs, data["tabs"])
                self.assertEqual(scene.occlusions, data.get("occlusions", []))
                lights = ("top", "back", *samples.DIRECTIONS) if directional else ("top", "back")
                for light in lights:
                    # Allow one intensity level for platform-dependent float rounding.
                    delta = cv2.absdiff(samples.capture(scene, light), frame(case, light))
                    self.assertLessEqual(int(delta.max()), 1, light)

    def test_invalid_design(self):
        with self.assertRaises(ValueError):
            samples.Tab("W", 20, 12, "perforated")
        scene = samples.Scene(480, 350)
        before = scene.material.copy()
        for tabs in ([samples.Tab("N", 134, 34)],
                     [samples.Tab("S", 30, 30), samples.Tab("S", 51, 32)]):
            with self.assertRaises(ValueError):
                scene.route(239, 174, 320, 210, tabs)
        self.assertEqual(scene.tabs, [])
        np.testing.assert_array_equal(before, scene.material)


if __name__ == "__main__":
    unittest.main()
