"""Use unittest for isolated geometry, --stress for noisy masks, --samples for A+B."""

from collections import Counter
import json
import math
from pathlib import Path
import sys
import unittest

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "worker"))
from geometry import detect


def pair(angle=0., width=16., gap=32., offset=0., holes=()):
    """Analytical raster of two capsules. No skeleton or fitted geometry involved."""
    axis = np.array([math.cos(math.radians(angle)), math.sin(math.radians(angle))])
    size = math.ceil(gap + width * 8)
    center = np.array([size * .5 + .3, size * .5 + .4])
    y, x = np.indices((size, size), dtype=float) - center[::-1, None, None]
    u, v = x * axis[0] + y * axis[1], y * axis[0] - x * axis[1]
    end = (gap + width) * .5
    along = np.maximum(0., np.maximum(end - abs(u), abs(u) - end - 2.7 * width))
    mask = np.hypot(along, v - np.sign(u) * offset * .5) <= width * .5
    for pos, row, radius in holes:
        mask |= np.hypot(u - pos, v - row) <= radius
    return mask.astype(np.uint8) * 255, center, axis


def find(mask, **kw):
    return detect(mask, np.zeros_like(mask), **kw)


def angle_error(p, q, reference):
    angle = math.degrees(math.atan2(q[1] - p[1], q[0] - p[0]))
    return abs((angle - reference + 90.) % 180. - 90.)


class GeometryTests(unittest.TestCase):
    def test_rotation_scale_and_cap_centers(self):
        for angle in (0, 8, 15, 22.5, 37, 45, 63, 90, 112, 137, 155, 174):
            for width in (10, 16, 27):
                with self.subTest(angle=angle, width=width):
                    mask, center, axis = pair(angle, width, 2 * width)
                    result = find(mask)
                    self.assertEqual(len(result["unmatched"]), 2)
                    candidate, = result["candidates"]
                    p, q = candidate["p"], candidate["q"]
                    self.assertLess(p, q)
                    self.assertEqual(candidate["type"], "solid")
                    self.assertAlmostEqual(candidate["width"], width, delta=.7)
                    for point in (p, q):
                        self.assertLess(min(math.dist(point, center + sign * 1.5 * width * axis)
                                            for sign in (-1, 1)), 1.)
                    self.assertLess(angle_error(p, q, angle), 1.5)

    def test_same_component_single_tab(self):
        mask = np.zeros((176, 274), np.uint8)
        path = np.array([[111, 24], [24, 24], [24, 151], [249, 151],
                         [249, 24], [156, 24]], np.int32)
        cv2.polylines(mask, [path], False, 255, 14)
        self.assertEqual(cv2.connectedComponents(mask)[0], 2)
        result = find(mask)
        candidate, = result["candidates"]
        self.assertEqual(candidate["type"], "solid")
        self.assertEqual(result["unmatched"], [])
        self.assertLess(math.dist(candidate["p"], path[0]), 1.)
        self.assertLess(math.dist(candidate["q"], path[-1]), 1.)
        cv2.line(mask, path[0], path[-1], 255, 14)
        self.assertFalse(find(mask)["candidates"])

    def test_perforations_and_incidental_holes(self):
        row = [(x, -5, 2.1) for x in (-12, -6, 0, 6, 12)]
        for angle in (0, 24, 90, 145):
            with self.subTest(angle=angle):
                mask, _, _ = pair(angle, holes=row)
                c, = find(mask)["candidates"]
                self.assertEqual(c["type"], "perforated")
                self.assertIn("5", c["reasons"][-1])
        irregular = [(-10, 2, 2), (0, -3, 2), (10, 5, 2)]
        for holes in (irregular, row[:2], [(x, -17, r) for x, _, r in row]):
            c, = find(pair(holes=holes)[0])["candidates"]
            self.assertNotEqual(c["type"], "perforated")

    def test_visibility_at_gap_or_cap(self):
        mask, center, _ = pair()
        clear, = find(mask)["candidates"]
        for dx in (0, 20):
            unknown = np.zeros_like(mask)
            x, y = center.astype(int)
            unknown[y-6:y+7, x+dx-2:x+dx+3] = 255
            result = detect(mask, unknown)
            c, = result["candidates"]
            self.assertEqual(c["type"], "uncertain")
            self.assertLess(c["score"], clear["score"])
            self.assertIn("未知", "".join(c["reasons"]))
            self.assertTrue(result["warnings"])

    def test_flat_occlusion_never_a_solid(self):
        mask = np.zeros((160, 240), np.uint8)
        mask[24:136, 24:216] = 255
        mask[34:126, 34:206] = 0
        openings = [np.s_[24:34, 110:130], np.s_[126:136, 110:130],
                    np.s_[70:90, 24:34], np.s_[70:90, 206:216]]
        for i, roi in enumerate(openings, start=1):
            mask[roi] = 0
            result = find(mask)
            self.assertEqual(len(result["candidates"]), i)
            self.assertTrue(all(c["type"] == "uncertain" for c in result["candidates"]))

    def test_limit_is_net_gap_not_center_distance(self):
        mask = pair(28, gap=32)[0]
        self.assertFalse(find(mask, max_gap_px=30)["candidates"])
        c, = find(mask, max_gap_px=34)["candidates"]
        self.assertGreater(math.dist(c["p"], c["q"]), 34.)
        wide = pair(gap=90)[0]
        self.assertFalse(find(wide)["candidates"])
        self.assertEqual(len(find(wide, max_gap_px=92)["candidates"]), 1)

    def test_reject_offsets_different_widths_and_intervening_slots(self):
        staggered = pair(31, offset=8)[0]
        different = np.zeros((120, 244), np.uint8)
        cv2.line(different, (14, 60), (100, 60), 255, 8)
        cv2.line(different, (138, 60), (226, 60), 255, 16)
        crossing = pair()[0]
        cv2.line(crossing, (80, 12), (80, 148), 255, 8)
        for mask in (staggered, different, crossing):
            result = find(mask)
            self.assertFalse(result["candidates"])
            self.assertTrue(result["unmatched"])
            self.assertTrue(result["warnings"])

    def test_reject_bent_and_curved_ends(self):
        mask = np.zeros((194, 196), np.uint8)
        cv2.ellipse(mask, (98, 97), (68, 68), 0, 18, 342, 255, 14)
        result = find(mask)
        self.assertEqual(result["candidates"], [])
        self.assertGreaterEqual(len(result["unmatched"]), 2)
        self.assertIn("直", "".join(result["warnings"]))

    def test_multiple_tabs_and_distinct_local_widths(self):
        mask = np.zeros((215, 412), np.uint8)
        for y, thickness in ((52, 10), (148, 20)):
            for a, b in ((22, 108), (146, 247), (297, 388)):
                cv2.line(mask, (a, y), (b, y), 255, thickness)
        result = find(mask)
        widths = sorted(round(c["width"]) for c in result["candidates"])
        self.assertEqual(widths, [11, 11, 21, 21])
        self.assertEqual(len(result["unmatched"]), 4)
        ends = [tuple(c[key]) for c in result["candidates"] for key in ("p", "q")]
        self.assertEqual(len(set(ends)), len(ends))

    def test_binary_contract_no_mutation_and_serialization(self):
        mask = pair(120)[0][:, ::-1]
        unknown = np.zeros_like(mask)
        before = mask.copy()
        result = detect(mask, unknown)
        np.testing.assert_array_equal(mask, before)
        self.assertFalse(unknown.any())
        skeleton = result.pop("skeleton")
        self.assertEqual(skeleton.dtype, np.uint8)
        self.assertEqual(skeleton.shape, mask.shape)
        self.assertEqual(np.unique(skeleton).tolist(), [0, 255])
        self.assertLess(np.count_nonzero(skeleton), .2 * np.count_nonzero(mask))
        c, = result["candidates"]
        self.assertTrue(0 <= c["score"] <= 1)
        self.assertIs(type(c["score"]), float)
        self.assertIs(type(c["width"]), float)
        self.assertTrue(c["reasons"])
        json.dumps(result, allow_nan=False)

    def test_no_foreground_no_slot_and_invalid_input(self):
        for shape in ((1, 1), (4, 90), (192, 210)):
            for value in (0, 255):
                result = find(np.full(shape, value, np.uint8))
                self.assertFalse(result["candidates"])
                self.assertTrue(result["warnings"])
        dots = np.zeros((120, 300), np.uint8)
        for x in range(10, 270, 12):
            cv2.circle(dots, (x, 60), 4, 255, -1)
        self.assertFalse(find(dots)["unmatched"])
        with self.assertRaises(ValueError):
            detect(dots, dots[:-1])
        for bad in (-1, float("nan"), float("inf")):
            with self.assertRaises(ValueError):
                find(dots, max_gap_px=bad)


def stress_report():
    """Independent reproducible edge jitter. Pending cases are not successes."""
    rng = np.random.default_rng(73450)
    kernel = cv2.getStructuringElement(cv2.MORPH_CROSS, (3, 3))
    counts = Counter()
    errors = []
    for _ in range(180):
        width = rng.uniform(8., 28.)
        gap = rng.uniform(.75, 3.75) * width
        angle = rng.uniform(-90., 90.)
        mask, center, _ = pair(angle, width, gap)
        rim = cv2.morphologyEx(mask, cv2.MORPH_GRADIENT, kernel)
        y, x = np.nonzero(rim)
        flip = rng.random(len(x)) < .2
        mask[y[flip], x[flip]] ^= 255
        items = find(mask)["candidates"]
        if len(items) != 1:
            counts["multiple" if items else "miss"] += 1
            continue
        item, = items
        err = (math.dist(center, np.mean([item["p"], item["q"]], axis=0)),
               angle_error(item["p"], item["q"], angle), abs(width - item["width"]))
        if err[0] > 5 or err[1] > 5:
            counts["misplaced"] += 1
        else:
            counts[item["type"]] += 1
            if item["type"] == "solid":
                errors.append(err)
    print(dict(counts))
    if errors:
        print("Accepted only, rows p50/p95/max, columns center_px angle_deg width_px")
        print(np.percentile(errors, [50, 95, 100], axis=0).round(3))


def sample_report():
    """Evaluate optional C fixtures after inference. No file writes."""
    from imaging import segment

    print("sample mode truth match correct_type miss extra pending unused max_px max_deg")
    for folder in sorted((ROOT / "samples").glob("*/")):
        for mode in ("top", "back", "multi"):
            frame = folder / ("back.png" if mode == "back" else "top.png")
            if not frame.is_file() or not (folder / "truth.json").is_file():
                continue
            lights = None
            if mode == "multi":
                paths = dict(left="left", right="right", top="up", bottom="down")
                if not all((folder / (name + ".png")).is_file() for name in paths.values()):
                    continue
                lights = {k: cv2.imread(str(folder / (v + ".png"))) for k, v in paths.items()}
            masks = segment(cv2.imread(str(frame)), lights, mode="back" if mode == "back" else "top")
            result = detect(masks["slots"], masks["unknown"])
            truth = json.loads((folder / "truth.json").read_text("utf-8-sig"))["tabs"]
            errors = []
            used = set()
            correct = pending = extra = 0
            for c in result["candidates"]:
                if c["type"] == "uncertain":
                    pending += 1
                    continue
                midpoint = np.mean([c["p"], c["q"]], axis=0)
                possible = [(math.dist(midpoint, t["center"]),
                             angle_error(c["p"], c["q"], t["angle"]), i)
                            for i, t in enumerate(truth) if i not in used]
                match = min((m for m in possible if m[0] <= 5 and m[1] <= 5), default=None)
                if match is None:
                    extra += 1
                    continue
                distance, angle, index = match
                errors.append((distance, angle))
                used.add(index)
                correct += int(truth[index]["kind"] == c["type"])
            maxima = np.max(errors, axis=0).round(3) if errors else ("-", "-")
            print(folder.name, mode, len(truth), len(used), correct, len(truth)-len(used),
                  extra, pending, len(result["unmatched"]), *maxima)


if __name__ == "__main__":
    if sys.argv[1:] == ["--samples"]:
        sample_report()
    elif sys.argv[1:] == ["--stress"]:
        stress_report()
    else:
        unittest.main()
