"""Generate synthetic PCB sensor frames with independent, design-space tab labels."""
from __future__ import annotations

import argparse
import json
from dataclasses import dataclass
from math import cos, radians, sin
from pathlib import Path

import cv2
import numpy as np


SAMPLES = Path(__file__).resolve().parents[1] / "samples"
DIRECTIONS = {"left": (-1, 0), "right": (1, 0), "up": (0, -1), "down": (0, 1)}
GREEN = (79, 125, 26)  # BGR
INK = (195, 219, 207)
GOLD = (87, 184, 222)
TIN = (169, 180, 179)
PACKAGE = (48, 46, 40)
CERAMIC = (81, 117, 148)


@dataclass(frozen=True)
class Tab:
    side: str
    offset: int  # px from the side midpoint, along positive x or y
    gap: int     # narrowest distance between two circular ends
    kind: str = "solid"

    def __post_init__(self):
        if self.side not in ("N", "S", "E", "W", "M"):
            raise ValueError("Expected N, S, E, W or M (middle)")
        if self.kind not in ("solid", "perforated"):
            raise ValueError("Expected a solid or perforated tab")
        if self.gap <= 0 or (self.kind == "perforated" and self.gap < 21):
            raise ValueError("Insufficient gap for this tab type")


class Scene:
    """Albedo, material occupancy and relief share the same pixel centre grid."""

    def __init__(self, width, height, mask=GREEN, margin=(35, 27)):
        self.color = np.full((height, width, 3), mask, np.uint8)
        self.floor = np.full_like(self.color, (38, 34, 29))
        self.z = np.zeros((height, width), np.uint8)
        self.material = np.zeros_like(self.z)
        self.tabs = []
        self.occlusions = []
        x, y = margin
        a, b = width - x - 1, height - y - 1
        cv2.rectangle(self.material, (x + 12, y), (a - 12, b), 255, -1)
        cv2.rectangle(self.material, (x, y + 12), (a, b - 12), 255, -1)
        for u in (x + 12, a - 12):
            for v in (y + 12, b - 12):
                cv2.circle(self.material, (u, v), 12, 255, -1)

    def drill(self, x, y, radius):
        cv2.circle(self.material, (x, y), radius, 0, -1)

    @staticmethod
    def interrupt(cut, u, v, horizontal, tab, slot):
        """Retain the material between two round ends in this channel only."""
        r = slot / 2
        end = (tab.gap + slot) / 2
        # Work locally so a gap cannot affect another side of the panel.
        d = int(end + r + 2)
        x0, y0 = int(u) - d, int(v) - d
        if x0 < 0 or y0 < 0 or y0 + 2*d > cut.shape[0] or x0 + 2*d > cut.shape[1]:
            raise ValueError("Tab too close to sensor border")
        local = cut[y0:y0 + 2*d, x0:x0 + 2*d]
        y, x = np.ogrid[y0:y0 + 2*d, x0:x0 + 2*d]
        along, across = (x - u, y - v) if horizontal else (y - v, x - u)
        outside_discs = (np.abs(along) - end) ** 2 + across ** 2 > r ** 2
        local &= ~((np.abs(along) < end) & (np.abs(across) <= r) & outside_discs)
        if tab.kind == "perforated":
            n = (tab.gap - 7) // 7 + 1
            for i in range(n):
                shift = (i - (n - 1) / 2) * 7
                local |= (along - shift) ** 2 + across ** 2 <= 2.3 ** 2
        return dict(center=[u, v], angle=0 if horizontal else 90,
                    kind=tab.kind, slot_px=slot, gap_px=tab.gap)

    def route(self, cx, cy, w, h, tabs, slot=18, corner=28):
        """Sweep a disc along a rounded rectangle interrupted at specified tabs."""
        # Half-pixel coordinates give both sides of an even-width channel equal weight.
        cx, cy = cx + 0.5, cy + 0.5
        a, b, r = w / 2, h / 2, slot / 2
        if not 0 < r < corner < min(a, b):
            raise ValueError("Invalid channel or corner radius")
        y, x = np.ogrid[:self.z.shape[0], :self.z.shape[1]]
        dx = np.abs(x - cx) - a + corner
        dy = np.abs(y - cy) - b + corner
        # Inside the inset box there is no slot (corner > r).
        distance = np.hypot(np.maximum(dx, 0), np.maximum(dy, 0)) - corner
        cut = np.abs(distance) <= r
        ends = {}
        labels = []
        for tab in tabs:
            if tab.side == "M":
                raise ValueError("Middle tabs require a shared channel")
            horizontal = tab.side in ("N", "S")
            straight = (a if horizontal else b) - corner
            half = (tab.gap + slot) / 2
            if abs(tab.offset) + half >= straight:
                raise ValueError("Tab ends must be on a straight section")
            side = ends.setdefault(tab.side, [])
            if any(abs(tab.offset - offset) <= half + other for offset, other in side):
                raise ValueError("Overlapping tabs")
            side.append((tab.offset, half))
            if horizontal:
                u, v = cx + tab.offset, cy + (-b if tab.side == "N" else b)
            else:
                u, v = cx + (-a if tab.side == "W" else a), cy + tab.offset
            labels.append(self.interrupt(cut, u, v, horizontal, tab, slot))
        self.material[cut] = 0
        self.tabs.extend(labels)

    def rotate(self, degrees):
        h, w = self.material.shape
        pivot = ((w - 1) / 2, (h - 1) / 2)
        matrix = cv2.getRotationMatrix2D(pivot, -degrees, 1)
        for field in ("color", "z", "material"):
            view = cv2.warpAffine(getattr(self, field), matrix, (w, h), flags=cv2.INTER_NEAREST)
            setattr(self, field, view)
        # Transform labels analytically, without any image measurements.
        c, s = cos(radians(degrees)), sin(radians(degrees))
        for tab in self.tabs:
            x, y = tab["center"][0] - pivot[0], tab["center"][1] - pivot[1]
            tab["center"] = [round(pivot[0] + x*c - y*s, 6), round(pivot[1] + x*s + y*c, 6)]
            tab["angle"] = (tab["angle"] + degrees) % 180


def _print(face, text, x, y, scale=.36, color=INK):
    cv2.putText(face, text, (x, y), cv2.FONT_HERSHEY_SIMPLEX, scale, color, 1, cv2.LINE_AA)


def _body(face, relief, x, y, w, h, height, color):
    """Moulding or ceramic with a bevel and a height for side lighting."""
    p, q = (x, y), (x + w, y + h)
    cv2.rectangle(face, p, q, tuple(v-17 for v in color), -1)
    cv2.rectangle(face, p, (q[0]-1, q[1]-1), tuple(v+24 for v in color), -1)
    cv2.rectangle(face, (x+1, y+1), (q[0]-1, q[1]-1), color, -1)
    cv2.rectangle(relief, p, q, height, -1)


def _passive(face, relief, x, y, ceramic=False):
    cv2.rectangle(face, (x, y), (x+30, y+11), TIN, -1)
    for x1 in (x+3, x+27):
        cv2.line(face, (x1, y+1), (x1, y+10), (213, 223, 218), 2)
    _body(face, relief, x+6, y, 18, 11, 5, CERAMIC if ceramic else PACKAGE)


def draw_unit(scene, cx, cy):
    """Component coordinates are local to one daughterboard."""
    x0, y0 = cx - 260, cy - 134
    face = scene.color[y0:y0 + 268, x0:x0 + 520]
    relief = scene.z[y0:y0 + 268, x0:x0 + 520]
    base = face[0, 0].astype(int)
    track = tuple(int(v) + 15 for v in base)
    trench = tuple(int(v) - 11 for v in base)

    # Copper fan-outs under the solder mask. A narrow clearance borders each run.
    def trace(pts):
        line = [np.int32(pts)]
        cv2.polylines(face, line, False, trench, 4, cv2.LINE_AA)
        cv2.polylines(face, line, False, track, 2, cv2.LINE_AA)

    for i in range(10):
        y = 94 + i * 9
        for x, sign in ((190, -1), (310, 1)):
            k = 13 + min(i, 9 - i) * 7
            via = (x + sign * 113, y + i * 8 - 36)
            header = (21 if sign < 0 else 486, 44 + 20 * i)
            trace([(x, y), (x + sign*k, y), (x + sign*(k + abs(i*8-36)), via[1]),
                   via, (via[0] + sign*18, via[1]),
                   (via[0] + sign*(18 + abs(via[1] - header[1])), header[1]), header])
            cv2.circle(face, via, 4, trench, -1, cv2.LINE_AA)
            cv2.circle(face, via, 3, GOLD, -1, cv2.LINE_AA)
            scene.drill(x0 + via[0], y0 + via[1], 1)
        u = 209 + 9*i
        for v, sign in ((66, -1), (204, 1)):
            step = (i - 5) * 5
            end = (u + step, v + 39*sign)
            trace([(u, v), (u, v + sign*11), (u + step, v + sign*(11 + abs(step))), end])
            cv2.circle(face, end, 4, trench, -1, cv2.LINE_AA)
            cv2.circle(face, end, 2, track, -1, cv2.LINE_AA)
        for v in (73, 197):
            cv2.rectangle(face, (u-2, v - 10), (u+2, v + 10), TIN, -1)
            cv2.line(face, (u-1, v-9), (u-1, v+9), (226, 229, 220))
            cv2.line(face, (u-2, v), (u+2, v), (87, 100, 95), 2)
        for u in (188, 312):
            cv2.rectangle(face, (u - 10, y - 2), (u + 10, y + 2), TIN, -1)
            cv2.line(face, (u-9, y-1), (u+9, y-1), (226, 229, 220))
            cv2.line(face, (u, y-2), (u, y+2), (87, 100, 95), 2)
    _body(face, relief, 195, 80, 110, 110, 9, PACKAGE)
    for x, sx in ((186, 1), (314, -1)):
        for y, sy in ((71, 1), (199, -1)):
            cv2.polylines(face, [np.int32([(x+11*sx, y), (x, y), (x, y+11*sy)])],
                          False, INK, 1, cv2.LINE_AA)
    cv2.circle(face, (177, 81), 3, INK, -1, cv2.LINE_AA)
    cv2.circle(face, (208, 93), 5, (26, 25, 22), -1, cv2.LINE_AA)
    cv2.circle(face, (209, 94), 4, (70, 68, 63), -1, cv2.LINE_AA)
    _print(face, "MX40", 216, 130, .61, (166, 167, 164))
    _print(face, "AF  3B18", 217, 150, .38, (128, 129, 126))
    _print(face, "U1", 154, 80)
    for j, x in enumerate((21, 486), 1):
        _print(face, f"J{j}", x-7, 20)
        cv2.rectangle(face, (x-13, 30), (x+13, 258), INK, 1, cv2.LINE_AA)
        for y in range(44, 245, 20):
            if y == 44:
                cv2.rectangle(face, (x-7, y-7), (x+7, y+7), GOLD, -1)
            else:
                cv2.circle(face, (x, y), 7, GOLD, -1, cv2.LINE_AA)
            cv2.ellipse(face, (x, y), (6, 6), 0, 185, 315, (148, 226, 239), 1, cv2.LINE_AA)
            scene.drill(x0 + x, y0 + y, 4)
    for i, x in enumerate((96, 137, 334, 375)):
        for y in (37, 228):
            _passive(face, relief, x, y, i % 2 == 1)
        _print(face, ("R" if i % 2 == 0 else "C") + str(i+1), x+7, 29, .34)
    # A small secondary package, a metal can and nearby passives.
    for y in (114, 128, 142, 156):
        cv2.rectangle(face, (95, y-3), (153, y+3), TIN, -1)
        cv2.line(face, (96, y-2), (152, y-2), (214, 228, 222))
    _body(face, relief, 106, 105, 36, 60, 11, PACKAGE)
    cv2.circle(face, (113, 112), 3, (96, 93, 84), -1, cv2.LINE_AA)
    _print(face, "A52", 113, 141, .32, (142, 145, 140))
    _print(face, "U2", 105, 97, .34)
    cv2.rectangle(face, (345, 120), (402, 149), TIN, -1)
    _body(face, relief, 351, 117, 44, 35, 8, (155, 165, 163))
    cv2.rectangle(face, (355, 121), (391, 148), (191, 202, 200), -1)
    _print(face, "12M", 360, 139, .34, (93, 101, 99))
    _print(face, "Y1", 391, 110, .34)
    for y in (86, 172):
        _passive(face, relief, 358, y, True)
    for x in (111, 128, 145):
        cv2.circle(face, (x, 194), 5, GOLD, -1, cv2.LINE_AA)
    _print(face, "TP", 85, 198, .34)
    _print(face, "+", 40, 250, .44)
    _print(face, "-", 449, 250, .44)


def _rails(scene):
    f = scene.color
    for x in (68, 1371):
        for y in (57, 450, 842):
            cv2.circle(f, (x, y), 19, INK, 1, cv2.LINE_AA)
            cv2.circle(f, (x, y), 15, GOLD, -1, cv2.LINE_AA)
            scene.drill(x, y, 10)
    for x, y in ((700, 54), (739, 845), (720, 450), (68, 364), (1371, 535)):
        cv2.circle(f, (x, y), 13, (53, 91, 24), -1, cv2.LINE_AA)
        cv2.circle(f, (x, y), 7, GOLD, -1, cv2.LINE_AA)
        cv2.circle(f, (x, y), 15, INK, 1, cv2.LINE_AA)
    for x in (115, 125, 135):
        cv2.line(f, (x, 62), (x+8, 47), INK, 4, cv2.LINE_AA)
    _print(f, "MX40   I/O    REV  2.1", 158, 61, .55)
    _print(f, "L03   0247", 1094, 60, .46)
    # Silkscreen manufacturing marks. There is no machine-readable truth in them.
    start = 1215
    for width in (2, 4, 1, 3, 1, 1, 5, 1, 2, 2, 4, 1, 2, 1, 3, 3, 1, 1, 5, 2):
        cv2.rectangle(f, (start, 46), (start+width, 63), INK, -1)
        start += width + 3
    for column, x in enumerate((124, 783), 1):
        _print(f, f"A{column}", x, 456, .51)
        _print(f, f"B{column}", x, 850, .51)
        for y in (450, 844):
            for i in range(6):
                cv2.rectangle(f, (x+41+i*10, y-7), (x+46+i*10, y+7), GOLD, -1)
    for x in (660, 1319):
        for y in (450, 844):
            cv2.drawMarker(f, (x, y), INK, cv2.MARKER_CROSS, 19, 1, cv2.LINE_AA)
            cv2.circle(f, (x, y), 7, INK, 1, cv2.LINE_AA)


def panel():
    scene = Scene(1440, 900)
    _rails(scene)
    for cy in (250, 649):
        for cx in (390, 1049):
            scene.route(cx, cy, 570, 320, [
                Tab("N", -46, 36, "perforated"), Tab("E", 23, 28),
                Tab("S", 48, 34), Tab("W", -19, 32, "perforated")])
            draw_unit(scene, cx, cy)
    return scene


def single_loop():
    scene = Scene(800, 520, (155, 95, 31))
    scene.route(399, 259, 610, 350, [Tab("S", 82, 38)], slot=20, corner=46)
    draw_unit(scene, 399, 259)
    return scene


def rotated():
    scene = Scene(920, 740, (115, 73, 135), margin=(94, 161))
    scene.route(459, 369, 610, 332, [
        Tab("N", 103, 26), Tab("W", 1, 36, "perforated"), Tab("S", -76, 34)],
        slot=16, corner=36)
    draw_unit(scene, 459, 369)
    scene.rotate(23)
    return scene


def fixture():
    scene = Scene(800, 520)
    scene.route(399, 259, 610, 350, [
        Tab("E", -24, 30), Tab("W", 48, 36, "perforated"), Tab("S", -62, 38)])
    draw_unit(scene, 399, 259)
    # A colour-matched support and a shiny circular post BELOW unbroken channels.
    # Neither changes the material mask, the independent labels or the backlight.
    cv2.rectangle(scene.floor, (228, 62), (263, 106), (86, 140, 28), -1)
    cv2.circle(scene.floor, (566, 435), 23, (201, 205, 209), -1)
    cv2.circle(scene.floor, (566, 435), 18, (242, 244, 249), 3)
    scene.occlusions = [
        dict(center=[245.5, 84.5], kind="同色支撑块", span_px=36),
        dict(center=[566, 435], kind="亮金属柱", span_px=46)]
    return scene


def negative():
    # Functional cutouts, unrelated holes and flat printing, no severable tabs.
    scene = Scene(830, 536, (150, 110, 23))
    draw_unit(scene, 414, 267)
    cv2.line(scene.material, (129, 85), (454, 85), 0, 16)
    cv2.line(scene.material, (729, 152), (729, 349), 0, 16)
    cv2.rectangle(scene.material, (116, 437), (279, 473), 0, -1)
    for x in range(380, 525, 12):
        scene.drill(x, 451, 3)
    for x in (598, 659):
        cv2.circle(scene.material, (x, 86), 14, 0, -1)
    cv2.line(scene.color, (606, 454), (730, 454), INK, 8)
    return scene


def shared():
    scene = Scene(802, 840, (65, 123, 51))
    scene.route(400, 419, 610, 664, [Tab("N", -101, 26), Tab("S", 74, 30),
                                    Tab("W", 162, 28), Tab("E", -145, 32)], slot=16)
    # Two boards meet along the horizontal slot, with T junctions on both sides.
    y, x = np.ogrid[:840, :802]
    cut = (np.abs(y - 419.5) <= 8) & (np.abs(x - 400.5) <= 305)
    for tab in (Tab("M", -110, 36, "perforated"), Tab("M", 109, 30)):
        scene.tabs.append(scene.interrupt(cut, 400.5 + tab.offset, 419.5, True, tab, 16))
    scene.material[cut] = 0
    for cy in (253, 585):
        draw_unit(scene, 400, cy)
    return scene


def light_floor():
    scene = Scene(800, 520, (55, 57, 156))
    scene.floor[:] = (216, 222, 227)
    scene.route(399, 259, 610, 350, [
        Tab("N", 145, 26), Tab("N", -115, 32, "perforated"),
        Tab("S", 113, 28), Tab("S", -94, 24)], slot=14)
    draw_unit(scene, 399, 259)
    return scene


CASES = {
    "01-panel": ("绿油四联拼板", panel, True),
    "02-loop": ("蓝板单筋环槽", single_loop, False),
    "03-rotated": ("紫板旋转 23°", rotated, False),
    "04-fixture": ("同色治具与亮支撑柱", fixture, True),
    "05-negative": ("无筋对照 · 开窗与孔列", negative, False),
    "06-shared": ("双板共筋与 T 形槽", shared, False),
    "07-light": ("红板浅色槽底", light_floor, False),
}


def _shift(plane, dx, dy):
    return cv2.warpAffine(plane, np.float32([[1, 0, dx], [0, 1, dy]]),
                          plane.shape[::-1], flags=cv2.INTER_NEAREST)


def _blur(plane, sigma):
    return cv2.GaussianBlur(plane, (0, 0), sigma)


def capture(scene, light):
    """Approximate coaxial viewing of a matte PCB above a fixture."""
    if light == "back":
        # A separate backlit view taken with the fixture removed.
        frame = np.full_like(scene.color, (19, 23, 18))
        frame[scene.material == 0] = (237, 242, 240)
        return _blur(frame, .72)
    h, w = scene.z.shape
    y, x = np.ogrid[-1:1:complex(h), -1:1:complex(w)]
    x, y = x.astype(np.float32), y.astype(np.float32)
    rng = np.random.default_rng(7453)
    matte = scene.material.astype(np.float32) / 255
    solid = scene.material > 0
    parts = (scene.z > 0).astype(np.float32)
    gain = 1.08 - .077 * ((x + .18)**2 + (y + .12)**2)
    # Low frequency mask and illumination variation shared by all views.
    noise = rng.standard_normal((h // 11, w // 11), dtype=np.float32)
    gain += .012 * cv2.resize(noise, (w, h), interpolation=cv2.INTER_CUBIC)
    gain += .005 * matte * (np.cos(2.1 * w * x) + np.cos(2.02 * h * y))
    frame = np.where(solid[:, :, None], scene.color, scene.floor).astype(np.float32)
    if light == "top":
        gain *= 1 - .39 * _blur(parts, 2.5) * (1 - parts)
        gain *= 1 - .36 * _blur(matte, 6) * (1 - matte)
        glint = 22 * (matte - _blur(matte, 1.0)) + 35 * (parts - _blur(parts, 1.4))
    else:
        dx, dy = DIRECTIONS[light]
        gain *= .92 + .09 * (x * dx + y * dy)
        # Cast shadows on the fixture (16 px step at 60 degrees) and board.
        shade = _shift(matte, -9 * dx, -9 * dy) * (1 - matte)
        for z in np.unique(scene.z):
            if z > 0:
                d = round(int(z) / np.sqrt(3))
                silhouette = (scene.z == z).astype(np.float32)
                for k in range(1, d + 1):
                    shade = np.maximum(shade, _shift(silhouette, -k * dx, -k * dy))
        gain *= 1 - .65 * _blur(shade, 1.15) * (1 - parts)
        # Opposite signs at a recess and a raised package facing the same source.
        height = matte + .7 * parts
        glint = 31 * (_shift(height, dx, dy) - _shift(height, -dx, -dy))
        for metal in (GOLD, TIN):
            # Small specular highlights on the rounded sides of exposed pads.
            metal_mask = cv2.inRange(scene.color, metal, metal).astype(np.float32) / 255
            glint += 40 * metal_mask * matte * (1 - _shift(metal_mask, -2*dx, -2*dy))
    frame *= gain[:, :, None]
    frame += glint[:, :, None]
    frame = _blur(frame, .62)
    # Weak, correlated read noise, kept small so the PNG suite remains portable.
    sensor_rng = np.random.default_rng(1783 + ("top", *DIRECTIONS).index(light))
    grain = sensor_rng.standard_normal((h, w), dtype=np.float32)
    frame += .77 * grain[:, :, None]
    return np.clip(frame + .5, 0, 255).astype(np.uint8)


def write_case(root, key):
    name, build, directional = CASES[key]
    scene = build()
    target = Path(root) / key
    target.mkdir(exist_ok=True, parents=True)
    truth = dict(name=name, scale=.1, tabs=scene.tabs)
    if scene.occlusions:
        truth["occlusions"] = scene.occlusions
    (target / "truth.json").write_text(json.dumps(truth, indent=2, ensure_ascii=False) + "\n",
                                       encoding="utf-8")
    lights = ("top", "back", *DIRECTIONS) if directional else ("top", "back")
    for light in lights:
        ok, data = cv2.imencode(".png", capture(scene, light), [cv2.IMWRITE_PNG_COMPRESSION, 6])
        if not ok:
            raise OSError(f"Could not encode {light}")
        (target / f"{light}.png").write_bytes(data.tobytes())


def generate(root=SAMPLES, cases=None):
    for key in cases or CASES:
        write_case(root, key)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", default=SAMPLES, type=Path)
    parser.add_argument("--case", dest="cases", choices=CASES, action="append")
    args = parser.parse_args()
    generate(args.output, args.cases)
