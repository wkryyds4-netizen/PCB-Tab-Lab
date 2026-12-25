"""End-to-end checks with the same worker used by the Windows app."""
from pathlib import Path
import json
import sys
import tempfile
import unittest

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(ROOT / "worker"), str(ROOT / "lab")]
from analyze import analyze
from benchmark import evaluate
from openings import channel_array


def demo(name="01-panel"):
    return str(ROOT / "samples" / name / "top.png")


class Integration(unittest.TestCase):
    def test_uncalibrated_outputs_no_paths(self):
        with tempfile.TemporaryDirectory() as loc:
            out = Path(loc) / "中文 空格"
            r = analyze({"image": demo()}, out)
            self.assertEqual(16, len(r["candidates"]))
            self.assertTrue(all(x["edges"] and not x["paths"] for x in r["candidates"]))
            self.assertEqual(r, json.loads((out / "analysis.json").read_text(encoding="utf-8")))
            for key in ("raw", "network", "slots", "unknown", "skeleton", "response"):
                self.assertTrue((out / (key+".png")).is_file())

    def test_fixture_keeps_uncertain_regions(self):
        r = analyze({"image": demo("04-fixture"), "scale": .1, "tool": 1.2})
        self.assertGreater(r["unknownFraction"], 0)
        suspect = [x for x in r["candidates"] if x["kind"] == "uncertain"]
        self.assertEqual(len(suspect), 2)
        self.assertFalse(any(x["paths"] for x in suspect))
        self.assertEqual(sum(len(x["paths"]) for x in r["candidates"]), 6)

    @unittest.skipUnless(all((ROOT / "real" / "R03" / f).is_file()
                             for f in ("top.jpg", "partial.json")),
                         "Optional local R03 photo and annotations are not in this source release")
    def test_real_positions_remain_unverified_with_scale(self):
        folder = ROOT / "real" / "R03"
        job = {"image": str(folder / "top.jpg"), "scale": .1, "tool": 1}
        got = analyze(job)["candidates"]
        no_extra = analyze(dict(job, checkOpenings=False))["candidates"]
        labels = json.loads((folder / "partial.json").read_text(encoding="utf-8"))["tabs"]
        self.assertEqual(2, len(evaluate(got, labels)))
        self.assertEqual(0, len(evaluate(no_extra, labels)))
        self.assertTrue(all(x["kind"]=="uncertain" and x["method"]=="opening"
                            and not x["paths"] for x in got))

    def test_repeated_gaps_against_tinted_background(self):
        a = np.full((300,500,3), (20,69,4), np.uint8)
        for y in (65,155,234):
            a[y:y+10,48:232] = a[y:y+10,248:460] = [145,178,192]
        for m in [a, np.ascontiguousarray(a.transpose(1,0,2))]:
            guesses, mask = channel_array(m, [])
            self.assertEqual(3, len(guesses))
            self.assertEqual(m.shape[:2], mask.shape)
            self.assertFalse(channel_array(m, [], limit=9)[0])
            self.assertTrue(all(x["type"]=="uncertain" for x in guesses))
        a[170:] = [20,69,4]
        self.assertFalse(channel_array(a, [])[0])

    def test_reject_bad_settings_and_missing_directions(self):
        for job in (dict(mode="multi"), dict(mode="multi", lights=dict.fromkeys(
                ("left", "right", "top", "bottom"), demo())), dict(mode="arbitrary"),
                dict(tool=float("nan")), dict(scale=-1), dict(sensitivity=31)):
            with self.assertRaises(ValueError):
                analyze(dict(image=demo(), **job))

    def test_one_to_one_augmenting_assignment(self):
        ref = [dict(center=[0,0]),dict(center=[10,0])]
        c = [dict(id=str(i), center=[x,0], angle=0, kind="solid") for i,x in enumerate((3,-10))]
        self.assertEqual(2,len(evaluate(c,ref)))
        self.assertEqual(1,len(evaluate(c[:1],ref)))
        self.assertEqual(0,len(evaluate(c,ref,2)))
        self.assertEqual(1,len(evaluate(c[:1],ref,3)))


if __name__=="__main__":
    unittest.main()
