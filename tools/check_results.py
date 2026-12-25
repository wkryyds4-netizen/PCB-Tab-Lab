"""Reconcile the released counts, without importing vision code or loading private photos."""
import csv
from pathlib import Path
from statistics import mean

DATA = Path(__file__).resolve().parents[1] / "results" / "lesson07"
SEEDS = (2412, 2413, 2414)
CASES = {
    "extra8": "P003 P093 W212 W217 W370 W438 W445 W465",
    "dev11": "P001 P008 P012 P018 P096 W014 W065 W155 W185 W213 W251",
    "old5": "U002 U004 U005 U018 U024",
    "add4": "U006 U010 U014 U020",
    "prior3": "R22 R23 R24",
    "negative3": "R28 R33 R34",
    "R08": "R08", "R23": "R23", "R05": "R05", "other": "U001 U003 P063"
}
TOP = "student bridge intersection basic geometry joint".split()
VARIABLE = "cut40 cut70 same_count priority".split()


def indexed(file, keys):
    table = {}
    with (DATA / file).open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            key = tuple(row[k] for k in keys)
            if key in table:
                raise ValueError(f"Duplicate row in {file}: {key}")
            table[key] = row
    return table


def check():
    panels = indexed("panels.csv", ["seed", "id", "method"])
    runs = indexed("runs.csv", ["group", "method", "seed"])
    means = indexed("means.csv", ["group", "method"])
    if len(runs) != 300 or len(means) != 100 or len(panels) != 1230:
        raise ValueError("Unexpected number of records")
    for group, cases in CASES.items():
        for method in TOP + VARIABLE:
            actual = []
            for seed in map(str, SEEDS):
                selected = [panels[seed, panel, method] for panel in cases.split()]
                record = {k: sum(int(r[k]) for r in selected) for k in ("proposed", "hit12", "hit6")}
                refs = [int(r["refs"]) for r in selected]
                record["ceiling"] = sum(min(n, 12) if method in TOP else n for n in refs)
                for k, n in record.items():
                    if n != int(runs[group, method, seed][k]):
                        raise ValueError((group, method, seed, k, n))
                actual.append(record)
            for k in actual[0]:
                val = mean(r[k] for r in actual)
                if abs(val - float(means[group, method][k])) > 0.000001:
                    raise ValueError((group, method, k, val))
    for group in ("extra8", "dev11"):
        values = means[group, "joint"]
        print(f"{group} | maximum {values['ceiling']} | 12 px / 6 px")
        for method in TOP:
            r = means[group, method]
            print(f"  {method:<14} {float(r['hit12']):6.1f} / {float(r['hit6']):6.1f}")
    print("OK: 300 run totals and 100 group means agree with the per-image counts.")


if __name__ == "__main__":
    check()
