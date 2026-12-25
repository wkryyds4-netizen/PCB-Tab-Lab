"""Independent raster geometry tests for the local planner. No images required."""

import json
import math
from pathlib import Path
import sys
import unittest

import cv2
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "worker"))
from routes import plan


def _pair(angle=0, *, width=18, gap=32, step=0, bend=0, turn=0, length=80):
    """Sample two open straight strips and their circular caps at pixel centres."""
    mid = np.array([140.25, 140.25])
    a = math.radians(angle)
    u = np.array([math.cos(a), math.sin(a)])
    n = np.array([-u[1], u[0]])
    half = (gap + width) / 2
    y, x = np.ogrid[:280, :280]
    t = (x - mid[0]) * u[0] + (y - mid[1]) * u[1]
    v = (x - mid[0]) * n[0] + (y - mid[1]) * n[1]
    away = np.abs(t) - half
    d = np.maximum(away, 0)
    shift = (t > 0) * step + d * math.tan(math.radians(turn)) + bend * d**2
    inside = np.minimum(away, 0)**2 + (v - shift)**2 <= (.5 * width)**2
    slots = np.where(inside & (away < length), 255, 0).astype(np.uint8)
    c = dict(p=(mid - half * u).tolist(), q=(mid + half * u + step * n).tolist(),
             width=float(width), type="solid", score=.9, reasons=[])
    return slots, c, mid, u, n


def _run(slots, c, tool=12, unknown=None):
    if unknown is None:
        unknown = np.zeros_like(slots)
    return plan(slots, unknown, [c], tool_px=tool)[0]


class RouteTests(unittest.TestCase):
    def test_measured_edges_and_compensation(self):
        for angle in (0, 23, -67, 90, -43, 178):
            with self.subTest(angle=angle):
                slots, c, mid, u, n = _pair(angle)
                # Deliberately wrong nominal width and centres, including axis tilt.
                c.update(width=15., p=(c["p"] + 1.3*n).tolist(), q=(c["q"] - .8*n).tolist())
                r = _run(slots, c)
                self.assertEqual(set(r["paths"]), {"minus", "plus"}, r["notes"])
                for side, sign in (("minus", -1), ("plus", 1)):
                    edge = np.array(r["edges"][side])
                    path = np.array(r["paths"][side])
                    np.testing.assert_allclose((edge - mid) @ n, sign * 9, atol=.4)
                    np.testing.assert_allclose((path - mid) @ n, sign * 3, atol=.4)
                    np.testing.assert_allclose(np.linalg.norm(path - edge, axis=1), 6, atol=1e-8)
                    np.testing.assert_allclose((path - edge) @ (edge[1] - edge[0]), 0, atol=1e-8)
                    start, end = (path - mid) @ u
                    self.assertLess(start, -25)
                    self.assertGreater(end, 25)
                    for x, y in np.rint(path).astype(int):
                        self.assertTrue(slots[y, x])

    def test_unset_tool_and_oversize_by_measured_width(self):
        slots, c, *_ = _pair()
        c["width"] = 22
        for diameter in (0, -1, math.nan, math.inf, 19):
            r = _run(slots, c, tool=diameter)
            self.assertEqual(len(r["edges"]), 2, r["notes"])
            self.assertEqual(r["paths"], {})
            self.assertIn("刀径", "".join(r["notes"]))

    def test_equal_diameter_and_marginal_clearance(self):
        slots, c, *_ = _pair()
        equal = _run(slots, c, tool=18)
        np.testing.assert_allclose(equal["paths"]["minus"], equal["paths"]["plus"], atol=1e-5)
        self.assertIn("重合", "".join(equal["notes"]))
        oversized = _run(slots, c, tool=18.01)
        self.assertFalse(oversized["paths"])
        self.assertIn("净空", "".join(oversized["notes"]))

    def test_raster_staircases_and_scale(self):
        # In particular ±3 degrees from a principal axis can put much of one
        # arm on a single row. Its short neighbouring steps must still count.
        for width in (6, 8, 12, 16, 18, 24, 32):
            for angle in range(-90, 90, 3):
                with self.subTest(width=width, angle=angle):
                    slots, c, mid, _, n = _pair(angle, width=width, gap=2 * width)
                    c.update(width=.95 * width, p=c["p"] + .05 * width * n,
                             q=c["q"] - .05 * width * n)
                    r = _run(slots, c, tool=.65 * width)
                    self.assertEqual(len(r["paths"]), 2, r["notes"])
                    for key, sign in (("minus", -1), ("plus", 1)):
                        edge = np.array(r["edges"][key])
                        path = np.array(r["paths"][key])
                        self.assertLess(max(abs((edge - mid) @ n - sign * .5 * width)), .5)
                        self.assertLess(max(abs((path - mid) @ n - sign * .175 * width)), .5)

    def test_perforations_and_local_outliers(self):
        slots, c, *_ = _pair()
        for x in range(128, 154, 6):
            cv2.circle(slots, (x, 140), 2, 255, -1)
        c["type"] = "perforated"
        slots[131:136, 89:91] = 0
        slots[149:154, 184:187] = 255
        r = _run(slots, c)
        self.assertEqual(len(r["paths"]), 2, r["notes"])
        for key, y in (("minus", 131.5), ("plus", 149.5)):
            np.testing.assert_allclose(np.array(r["edges"][key])[:, 1], y, atol=.1)

    def test_occlusion_in_web_or_on_one_measured_wall(self):
        slots, c, *_ = _pair()
        unknown = np.zeros_like(slots)
        unknown[139:142, 139:142] = 255
        r = _run(slots, c, unknown=unknown)
        self.assertEqual(len(r["edges"]), 2)
        self.assertFalse(r["paths"])
        self.assertIn("遮挡", "".join(r["notes"]))
        unknown.fill(0)
        unknown[130:134, 65:115] = 255
        r = _run(slots, c, unknown=unknown)
        self.assertEqual(set(r["edges"]), {"plus"}, r["notes"])
        self.assertFalse(r["paths"])

    def test_unknown_near_only_one_swept_disk(self):
        slots, c, *_ = _pair()
        unknown = np.zeros_like(slots)
        unknown[132, 140] = 255
        r = _run(slots, c, tool=8, unknown=unknown)
        self.assertEqual(set(r["paths"]), {"plus"}, r["notes"])

    def test_obstacle_inside_landing_away_from_centre(self):
        slots, c, *_ = _pair()
        slots[133:135, 103:105] = 0
        r = _run(slots, c, tool=8)
        self.assertEqual(len(r["edges"]), 2)
        self.assertEqual(set(r["paths"]), {"plus"}, r["notes"])
        self.assertIn("落入", "".join(r["notes"]))

    def test_incompatible_arms_and_insufficient_evidence(self):
        for params in (dict(step=3), dict(turn=3), dict(bend=.004), dict(length=11)):
            for angle in range(-90, 90, 3):
                with self.subTest(params=params, angle=angle):
                    slots, c, *_ = _pair(angle, **params)
                    r = _run(slots, c)
                    self.assertFalse(r["paths"], r["notes"])
                    self.assertFalse(r["edges"], r["notes"])
                    self.assertTrue(r["notes"])

    def test_absent_web_and_missing_arm(self):
        slots, c, *_ = _pair()
        slots[132:150, 115:166] = 255
        r = _run(slots, c)
        self.assertFalse(r["paths"])
        self.assertFalse(r["edges"])
        slots[:, 150:] = 0
        self.assertFalse(_run(slots, c)["edges"])

    def test_order_rejections_json_and_input_preservation(self):
        slots, c, *_ = _pair()
        unknown = np.zeros_like(slots)
        before = slots.copy()
        candidates = [{}, c, dict(c, q=c["p"]), dict(c, type="uncertain"),
                      dict(c, p=[-2, 2]), dict(c, width=math.nan), dict(c, p=c["q"], q=c["p"])]
        original = json.dumps(candidates)
        result = plan(slots, unknown, candidates, tool_px=12)
        self.assertEqual(len(result), len(candidates))
        self.assertEqual([len(r["paths"]) for r in result], [0, 2, 0, 0, 0, 0, 2])
        self.assertTrue(all(r["notes"] for r in result))
        self.assertEqual(len(result[3]["edges"]), 2)
        np.testing.assert_allclose(result[1]["paths"]["plus"], result[-1]["paths"]["minus"][::-1])
        json.dumps(result, allow_nan=False)
        self.assertEqual(original, json.dumps(candidates))
        np.testing.assert_array_equal(slots, before)
        self.assertFalse(unknown.any())
        self.assertEqual(plan(slots, unknown, []), [])
        with self.assertRaises(ValueError):
            plan(slots, unknown[:-1], [c])


if __name__ == "__main__":
    unittest.main()
