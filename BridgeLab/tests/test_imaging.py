"""Mask-level checks independent of the geometry and routing workers."""

import json
from pathlib import Path
import sys
import unittest

import cv2
import numpy as np


LAB = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(LAB / "worker"))
from imaging import segment


def _board(colour, opening, angle=0):
    """Two round-ended slots, four drills, a package, pads and silkscreen."""
    frame = np.full((320, 480, 3), (19, 20, 19), np.uint8)
    cv2.rectangle(frame, (36, 70), (445, 250), colour, -1)
    mask = np.zeros(frame.shape[:2], np.uint8)
    for left, right in ((57, 215), (264, 420)):
        cv2.line(mask, (left, 160), (right, 160), 255, 12)
    for x in range(227, 252, 8):
        cv2.circle(mask, (x, 160), 2, 255, -1)
    frame[mask != 0] = opening
    cv2.rectangle(frame, (120, 189), (176, 235), (28, 27, 23), -1)
    cv2.rectangle(frame, (209, 189), (306, 236), (240, 241, 237), 2)
    cv2.line(frame, (80, 102), (327, 102), (210, 215, 206), 1)
    for x in range(92, 170, 10):
        cv2.rectangle(frame, (x, 117), (x + 4, 124), (120, 150, 207), -1)
    if angle:
        matrix = cv2.getRotationMatrix2D((240, 160), angle, 1)
        frame = cv2.warpAffine(frame, matrix, (480, 320), borderValue=(19, 20, 19))
        mask = cv2.warpAffine(mask, matrix, (480, 320), flags=cv2.INTER_NEAREST)
    frame = cv2.GaussianBlur(frame, (5, 5), .7)
    grain = np.random.default_rng(18).normal(0, 1, frame.shape)
    frame = np.clip(frame + grain, 0, 255).astype(np.uint8)
    return frame, mask


def _weak():
    frame = np.full((200, 320, 3), 90, np.uint8)
    groove = np.zeros(frame.shape[:2], np.uint8)
    cv2.line(groove, (50, 90), (245, 90), 255, 10)
    frame[groove != 0] = 69
    # Static features for an independent registration check.
    cv2.circle(frame, (280, 50), 10, (140,) * 3, -1)
    cv2.rectangle(frame, (121, 126), (158, 173), (44,) * 3, -1)
    lights = {}
    for name, value in (("left", 55), ("right", 50), ("top", 30), ("bottom", 81)):
        lights[name] = frame.copy()
        lights[name][groove != 0] = value
    return frame, groove, lights


def _iou(a, b):
    return cv2.countNonZero(a & b) / max(1, cv2.countNonZero(a | b))


class ImagingTests(unittest.TestCase):
    def test_contract_and_no_input_mutation(self):
        frame, _, lights = _weak()
        originals = [f.copy() for f in [frame, *lights.values()]]
        result = segment(frame, lights)
        self.assertEqual(set(result), {"response", "slots", "unknown", "warnings"})
        self.assertIsInstance(result["warnings"], list)
        for key in ("response", "slots", "unknown"):
            plane = result[key]
            self.assertEqual(plane.shape, frame.shape[:2])
            self.assertEqual(plane.dtype, np.uint8)
            if key != "response":
                self.assertTrue(np.isin(plane, (0, 255)).all())
        self.assertFalse((result["slots"] & result["unknown"]).any())
        for original, after in zip(originals, [frame, *lights.values()]):
            np.testing.assert_array_equal(original, after)

    def test_invalid_and_featureless_images(self):
        image = np.zeros((64, 80, 3), np.uint8)
        for invalid in (None, image[:, :, 0], image.astype(float), image[:0]):
            with self.assertRaises(ValueError):
                segment(invalid)
        for options in ({"mode": "other"}, {"sensitivity": 31}, {"sensitivity": -31},
                        {"sensitivity": 1.5}):
            with self.assertRaises(ValueError):
                segment(image, **options)
        for mode in ("top", "back"):
            for blank in (image, 255 - image, image[:1, :1]):
                result = segment(blank, mode=mode)
                self.assertFalse(result["slots"].any())
                self.assertFalse(result["unknown"].any())
                self.assertTrue(result["warnings"])

    def test_top_colours_polarity_and_drill_separation(self):
        for colour in ((67, 115, 38), (154, 69, 20), (18, 45, 137), (126,) * 3, (62,) * 3):
            for opening in (8, 220):
                with self.subTest(colour=colour, opening=opening):
                    image, mask = _board(colour, opening)
                    result = segment(image)
                    slots = result["slots"]
                    self.assertGreater(_iou(slots, mask), .96)
                    self.assertEqual(cv2.connectedComponents(slots)[0] - 1, 6)
                    self.assertTrue(np.all(slots[160, 227:252:8] == 255))
                    self.assertFalse(slots[160, 231:252:8].any())
                    self.assertFalse(result["unknown"][:60].any())
                    if opening == 220:
                        self.assertTrue(any("浅色" in s for s in result["warnings"]))

    def test_rotation_and_background(self):
        for angle in (17, 33, 45):
            with self.subTest(angle=angle):
                image, mask = _board((67, 115, 38), (24, 25, 21), angle)
                out = segment(image)
                self.assertGreater(_iou(out["slots"], mask), .94)
                self.assertLess(cv2.countNonZero(out["unknown"]), mask.size * .01)

    def test_wide_slot_on_tight_crop(self):
        image = np.full((128, 384, 3), (46, 128, 57), np.uint8)
        mask = np.zeros(image.shape[:2], np.uint8)
        cv2.line(mask, (38, 64), (345, 64), 255, 20)
        image[mask > 0] = (20, 18, 15)
        self.assertGreater(_iou(segment(image)["slots"], mask), .97)

    def test_broad_openings_preserve_arms_without_silkscreen(self):
        cut = np.zeros((260, 390), np.uint8)
        cv2.rectangle(cut, (0, 92), (49, 220), 255, -1)
        cv2.rectangle(cut, (170, 92), (264, 220), 255, -1)
        cv2.line(cut, (37, 100), (77, 100), 255, 16)
        cv2.line(cut, (129, 100), (185, 100), 255, 16)
        for colour in ((44, 94, 62), (185, 77, 133), (55, 56, 56)):
            image = np.full((*cut.shape, 3), colour, np.uint8)
            image[cut != 0] = (229, 232, 236)
            cv2.putText(image, "LABEL", (60, 61), cv2.FONT_HERSHEY_SIMPLEX,
                        1.25, (247,) * 3, 3, cv2.LINE_AA)
            cv2.rectangle(image, (291, 65), (365, 177), (236,) * 3, 2)
            for x in (88, 118, 148):
                cv2.circle(image, (x, 177), 8, (227, 232, 232), -1)
            frame = cv2.GaussianBlur(image, (3, 3), .62)
            for turn in (0, 1):
                with self.subTest(colour=colour, turn=turn):
                    outcome = segment(np.ascontiguousarray(np.rot90(frame, turn)))
                    m = np.rot90(outcome["openings"], -turn)
                    self.assertEqual(m.dtype, np.uint8)
                    self.assertTrue(np.isin(m, (0, 255)).all())
                    self.assertGreater(_iou(m, cut), .98)
                    self.assertTrue(m[100, 0] and m[100, 77] and m[100, 129])
                    self.assertFalse(m[100, 103])
                    self.assertFalse(m[:70].any())
                    self.assertFalse(m[177, 88:149].any())
                    self.assertFalse(m[:, 285:].any())

    def test_bright_patch_intersecting_dark_channel(self):
        image, _ = _board((67, 115, 38), 8)
        cv2.rectangle(image, (105, 154), (139, 166), (236, 229, 234), -1)
        result = segment(image)
        self.assertTrue(result["unknown"][160, 122])
        self.assertFalse(result["slots"][160, 122])
        self.assertTrue(result["slots"][160, 90])
        self.assertTrue(result["slots"][160, 169])
        self.assertTrue(any("支撑" in s for s in result["warnings"]))

    def test_back_exterior_and_round_holes(self):
        _, mask = _board((60, 112, 53), 8)
        image = np.full((*mask.shape, 3), 231, np.uint8)
        image[52:-52, 27:-27] = 23
        image[mask > 0] = 231
        result = segment(cv2.GaussianBlur(image, (5, 5), .75), mode="back")
        self.assertGreater(_iou(result["slots"], mask), .99)
        self.assertFalse(result["slots"][:52].any())
        self.assertFalse(result["unknown"].any())

    def test_sensitivity(self):
        frame, groove, _ = _weak()
        self.assertFalse(segment(frame, sensitivity=-30)["slots"].any())
        self.assertGreater(_iou(segment(frame, sensitivity=30)["slots"], groove), .99)

    def test_normal_light_pair_recovers_weak_core(self):
        frame, groove, lights = _weak()
        aligned = segment(frame, lights)
        swapped = {k: lights[other] for k, other in zip(
            lights, ("top", "bottom", "left", "right"))}
        along = segment(frame, swapped)
        self.assertFalse(segment(frame)["slots"].any())
        self.assertGreater(_iou(aligned["slots"], groove), .98)
        self.assertGreater(aligned["response"][90, 110], along["response"][90, 110])
        self.assertFalse(along["slots"][90, 110])

    def test_invalid_lights_return_single_frame_result(self):
        frame, _, lights = _weak()
        reference = segment(frame)
        for bad in ({"left": frame}, dict(lights, top=frame[1:]),
                    dict(lights, bottom=np.zeros_like(frame)),
                    dict.fromkeys(lights, frame), dict(lights, right=np.roll(frame, 6, axis=1))):
            result = segment(frame, bad)
            self.assertTrue(any("退回" in s for s in result["warnings"]))
            for k in ("slots", "unknown", "response"):
                np.testing.assert_array_equal(result[k], reference[k])


def _read(path):
    return cv2.imdecode(np.fromfile(path, dtype=np.uint8), cv2.IMREAD_COLOR)


class SampleTests(unittest.TestCase):
    @unittest.skipUnless(all((LAB / "real" / key / file).is_file()
                             for key in ("R03", "R04") for file in ("top.jpg", "partial.json")),
                         "未下载带局部标注的实拍图")
    def test_real_openings_flank_partial_labels(self):
        for key in ("R03", "R04"):
            folder = LAB / "real" / key
            frame = _read(folder / "top.jpg")
            result = segment(frame)
            self.assertIn("openings", result)
            mask = result["openings"]
            self.assertEqual(mask.shape, frame.shape[:2])
            _, labels = cv2.connectedComponents(mask)
            truth = json.loads((folder / "partial.json").read_text(encoding="utf-8"))
            span = int(.24 * min(mask.shape))
            for tab in truth["tabs"]:
                x, y = tab["center"]
                with self.subTest(sample=key, center=tab["center"]):
                    self.assertEqual(labels[y, x], 0)
                    left = np.flatnonzero(labels[y, :x])
                    right = np.flatnonzero(labels[y, x:]) + x
                    self.assertTrue(len(left) and len(right))
                    l, r = left[-1], right[0]
                    self.assertNotEqual(labels[y, l], labels[y, r])
                    self.assertLess(max(x - l, r - x), span)
                    self.assertLessEqual(abs((l + r) * .5 - x), 4)

    @unittest.skipUnless((LAB / "real" / "R05" / "top.jpg").is_file(), "未下载无筋实拍图")
    def test_single_board_exterior_excluded(self):
        result = segment(_read(LAB / "real" / "R05" / "top.jpg"))
        self.assertNotIn("openings", result)

    @unittest.skipUnless((LAB / "samples").is_dir(), "未生成 C 组样本")
    def test_slot_centres_and_supports(self):
        # Labels are read only here, after segment() returns. The two
        # exposures run independently and never share a mask or threshold.
        for folder in sorted((LAB / "samples").iterdir()):
            if not (folder / "truth.json").is_file():
                continue
            top = _read(folder / "top.png")
            results = {"top": segment(top)}
            if (folder / "back.png").is_file():
                results["back"] = segment(_read(folder / "back.png"), mode="back")
            if (folder / "left.png").is_file():
                sources = dict(left="left", right="right", top="up", bottom="down")
                lights = {k: _read(folder / (v + ".png")) for k, v in sources.items()}
                results["four"] = segment(top, lights)
            truth = json.loads((folder / "truth.json").read_text(encoding="utf-8"))
            for mode, result in results.items():
                with self.subTest(folder=folder.name, mode=mode):
                    slots, unknown = result["slots"], result["unknown"]
                    self.assertFalse((slots & unknown).any())
                    for tab in truth["tabs"]:
                        angle = np.deg2rad(tab["angle"])
                        tangent = np.array([np.cos(angle), np.sin(angle)])
                        radius = (tab["slot_px"] + tab["gap_px"]) / 2
                        for sign in (-1, 1):
                            xy = np.array(tab["center"]) + sign * radius * tangent
                            x, y = np.rint(xy).astype(int)
                            self.assertTrue(slots[y, x])
                        x, y = np.rint(tab["center"]).astype(int)
                        self.assertFalse(unknown[y, x])
                        if tab["kind"] == "solid":
                            self.assertFalse(slots[y, x])
                    for obstruction in truth.get("occlusions", []):
                        x, y = np.rint(obstruction["center"]).astype(int)
                        if mode == "four":
                            self.assertTrue(unknown[y, x])
                        elif mode == "back":
                            self.assertTrue(slots[y, x])


if __name__ == "__main__":
    unittest.main()
