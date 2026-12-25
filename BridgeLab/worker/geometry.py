"""Find straight tab hypotheses from slot and visibility masks, in image pixels."""

from bisect import bisect_right
from dataclasses import dataclass
import math

import cv2
import numpy as np


# Eight neighbours clockwise from north. The centre is deliberately excluded.
_KERNEL = np.array([[128, 1, 2], [64, 0, 4], [32, 16, 8]], np.float32)
_STEPS = ((0, -1), (1, -1), (1, 0), (1, 1),
          (0, 1), (-1, 1), (-1, 0), (-1, -1))


def _thinning_tables():
    """Guo-Hall two-pass thinning, expressed as two 8-bit lookup tables."""
    p = np.arange(256)
    n, ne, e, se, s, sw, w, nw = [(p & (1 << i)) != 0 for i in range(8)]
    transitions = np.sum([~n & (ne | e), ~e & (se | s),
                          ~s & (sw | w), ~w & (nw | n)], axis=0)
    degree = np.minimum(np.sum([nw | n, ne | e, se | s, sw | w], axis=0),
                        np.sum([n | ne, e | se, s | sw, w | nw], axis=0))
    remove = (transitions == 1) & (degree >= 2) & (degree <= 3)
    return tuple((~remove | protect).astype(np.uint8)
                 for protect in ((s | sw | ~nw) & w, (n | ne | ~se) & e))


_KEEP = _thinning_tables()


def _neighbours(binary):
    return cv2.filter2D(binary, -1, _KERNEL, borderType=cv2.BORDER_CONSTANT)


def _thin(binary):
    size = cv2.countNonZero(binary)
    while size:
        for keep in _KEEP:
            binary &= cv2.LUT(_neighbours(binary), keep)
        remaining = cv2.countNonZero(binary)
        if remaining == size:
            break
        size = remaining
    return binary


def _skeleton(slots, warnings):
    """Keep small compact components for drill evidence, outside the slot graph."""
    _, labels, stats, centroids = cv2.connectedComponentsWithStats(slots)
    w, h, area = stats[:, 2:].astype(float).T
    size = np.maximum(w, h)
    compact = (np.minimum(w, h) >= .64 * size) & (area >= .52 * w * h)
    body = ~compact & (area >= 20) & (area < slots.size) & (size >= 8)
    body[0] = False
    dots = compact & (area >= 3) & ((area < 20) | (area <= .92 * w * h))
    dots[0] = False
    holes = np.column_stack((centroids[dots], np.sqrt(4 * area[dots] / np.pi)))
    binary = body.astype(np.uint8)[labels]
    # Suppress pixel-scale teeth before thinning. At a rounded end a single
    # notch can split the skeleton into two spurs. Never measure on this blur.
    smooth = cv2.GaussianBlur(binary * 255, (9, 9), 1.5)
    skeleton = _thin((smooth >= 128).astype(np.uint8))
    del smooth
    distance = cv2.distanceTransform(binary, cv2.DIST_L2, 5)
    codes = _neighbours(skeleton)
    terminal = (skeleton != 0) & (codes != 0) & ((codes & (codes - 1)) == 0)

    # A serrated solid patch can thin to a comb with many apparent endpoints.
    # Suppress it only when the many branches ALSO have very disparate radii.
    # Shared slots with similar widths can have arbitrarily many branches.
    ys, xs = np.nonzero(skeleton)
    ids = labels[ys, xs]
    radii = distance[ys, xs].astype(float)
    n = len(stats)
    length = np.bincount(ids, minlength=n)
    count = np.bincount(labels[terminal], minlength=n)
    mean = np.bincount(ids, radii, minlength=n) / np.maximum(length, 1)
    var = np.bincount(ids, (radii - mean[ids])**2, minlength=n) / np.maximum(length, 1)
    irregular = body & (count >= 5) & (var > (.4 * mean)**2)
    tiny = body & (length < 2.3 * mean)
    reject = irregular | tiny
    if np.any(irregular):
        warnings.append(f"跳过 {int(irregular.sum())} 个宽度起伏大且分叉密集的区域，请检查原图")
    bad = reject[ids]
    skeleton[ys[bad], xs[bad]] = 0
    tips = np.argwhere(terminal & (skeleton != 0))
    return skeleton, tips, codes, distance, holes


@dataclass
class _End:
    center: np.ndarray
    outward: np.ndarray
    width: float
    rounded: bool
    error: float


def _trace(x, y, codes, distance):
    """Follow a single unbranched path inwards, stopping at a local scale."""
    start = np.array([x, y], float)
    back = 0
    radii = [distance[y, x]]
    travel = 0.0
    target = max(4.0, 2.8 * float(radii[0]))
    while travel < target:
        forward = int(codes[y, x]) & ~back
        if forward.bit_count() != 1:
            break
        i = forward.bit_length() - 1
        dx, dy = _STEPS[i]
        x, y = x + dx, y + dy
        back = 1 << ((i + 4) % 8)
        travel += math.hypot(dx, dy)
        radii.append(distance[y, x])
        target = max(target, 2.8 * float(radii[-1]))
    width = 2 * float(np.median(radii))
    delta = start - (x, y)
    length = math.hypot(*delta)
    # Compare with the shortest *pixel* path. A straight digital line at 22.5°
    # already walks about 8% farther than its Euclidean chord.
    dx, dy = sorted(abs(delta))
    shortest = dy + (math.sqrt(2) - 1) * dx
    if width < 3 or length < max(3, .78 * width) or travel > 1.12 * shortest + 1:
        return None
    return start, delta / length, width


def _runs(mask, origins, direction, length):
    """First continuous foreground runs. Interpolate the half-intensity crossing."""
    t = np.linspace(0, length, max(4, math.ceil(length * 2) + 1), dtype=np.float32)
    grid = origins[:, None, :] + t[None, :, None] * direction
    values = cv2.remap(mask, grid.astype(np.float32), None, cv2.INTER_LINEAR)
    stops = (values < 128).argmax(axis=1)
    rows = np.arange(len(stops))
    a = values[rows, stops - 1].astype(float)
    b = values[rows, stops]
    result = t[stops - 1] + (a - 127.5) * (t[1] / np.maximum(a - b, 1))
    result[stops == 0] = np.nan  # No crossing or invalid starting point.
    return result


def _normal(d):
    return np.array([-d[1], d[0]])


def _measure(mask, start, axis, scale):
    # Refine the direction from *both* slot walls, not from the last skeleton pixel.
    normal = _normal(axis)
    t = np.linspace(-1.5, -.16, 21) * scale
    origins = start + t[:, None] * axis
    left = _runs(mask, origins, normal, 1.1 * scale)
    right = _runs(mask, origins, -normal, 1.1 * scale)
    spans = left + right
    mids = (left - right) * .5
    valid = (spans > .65 * scale) & (spans < 1.4 * scale)
    if valid.sum() < 12:
        return None
    median = np.median(spans[valid])
    valid &= np.abs(spans - median) < max(1.2, .16 * median)
    if valid.sum() < 12:
        return None
    x, y = t[valid], mids[valid]
    dx = x - x.mean()
    slope = (dx @ (y - y.mean())) / (dx @ dx)
    offset = y.mean() - slope * x.mean()
    residual = np.sqrt(np.mean((y - offset - slope * x)**2))
    if abs(slope) > .38 or residual > max(.55, .055 * median):
        return None
    norm = math.hypot(1, slope)
    width = float(median / norm)
    axis = (axis + slope * normal) / norm
    origin = start + offset * normal

    # At each lateral offset v the front of a circular cap projects to
    # center + sqrt(radius**2 - v**2). Use the central rays for position
    # and the shoulders as an independent check against flat occlusions.
    v = np.linspace(-.9, .9, 19)
    origins = origin + v[:, None] * (.5 * width) * _normal(axis) - .55 * width * axis
    front = _runs(mask, origins, axis, 1.8 * width) - .55 * width
    core = np.abs(v) <= .6
    if np.isfinite(front[core]).sum() < 9:
        return None
    centers = front - .5 * width * np.sqrt(1 - v*v)
    shift = np.nanmedian(centers[core])
    if abs(shift) > .6 * width:
        return None
    center = origin + shift * axis
    if np.any(center < 0) or np.any(center > np.array(mask.shape[::-1]) - 1):
        return None
    cap_error = np.nanmedian(np.abs(centers - shift))
    shoulders = front[np.abs(v) >= .79]
    rounded = (np.isfinite(shoulders).sum() >= 3 and np.isfinite(front[8:11]).all()
               and np.nanmedian(front[8:11]) - np.nanmedian(shoulders) > .065 * width
               and cap_error < max(.77, .07 * width))
    return _End(center, axis, width, bool(rounded), float((residual + cap_error) / width))


def _hole_row(holes, midpoint, axis, gap, width):
    """Seek at least three similarly sized, regularly spaced isolated openings."""
    if len(holes) < 3:
        return 0
    delta = holes[:, :2] - midpoint
    x, y, d = delta @ axis, delta @ _normal(axis), holes[:, 2]
    keep = ((abs(x) <= .5 * gap + .12 * width) & (abs(y) <= .88 * width)
            & (d <= .57 * width) & (d >= .08 * width))
    x, y, d = x[keep], y[keep], d[keep]
    if len(x) < 3:
        return 0
    best = 0
    for yc in y:
        row = np.flatnonzero(abs(y - yc) <= max(.9, .09 * width))
        if len(row) < 3:
            continue
        row = row[np.argsort(x[row])]
        pitch = np.diff(x[row])
        if (np.ptp(x[row]) + np.mean(d[row]) >= .38 * gap
                and np.max(d[row]) < 1.6 * np.min(d[row])
                and np.min(pitch) > .76 * np.mean(d[row])
                and np.max(pitch) < 1.65 * np.min(pitch)):
            best = max(best, len(row))
    return best


def _profile(mask, midpoint, axis, gap, width):
    # A grid in the local slot frame.
    u = np.linspace(-.45, .45, max(5, math.ceil(gap))) * gap
    v = np.linspace(-.44, .44, max(5, math.ceil(width))) * width
    grid = midpoint + u[None, :, None]*axis + v[:, None, None]*_normal(axis)
    return cv2.remap(mask, grid.astype(np.float32), None, cv2.INTER_NEAREST)


def _pair(a, b, slots, unknown, holes, limit):
    delta = b.center - a.center
    length = math.hypot(*delta)
    width = .5 * (a.width + b.width)
    gap = length - width
    if gap < 1 or gap > (limit or 4.5 * width):
        return None
    axis = delta / length
    mismatch = abs(a.width - b.width) / width
    facing = min(a.outward @ axis, -b.outward @ axis)
    normal = _normal(delta)
    offset = max(abs(a.outward @ normal), abs(b.outward @ normal))
    lateral = .5 * abs((a.outward - b.outward) @ normal)
    if (mismatch > .27 or facing < .978 or a.outward @ b.outward > -.98
            or offset > .34 * width + .03 * length + .65
            or lateral > .24 * width + .015 * length + .5):
        return None
    midpoint = (a.center + b.center) * .5
    count = _hole_row(holes, midpoint, axis, gap, width)
    opened = _profile(slots, midpoint, axis, gap, width)
    if np.mean(opened != 0) > (.42 if count else .15) or np.any(
            np.mean(opened != 0, axis=0) > .77):
        return None
    # Include both end caps in the visibility check, even for a tiny gap.
    unseen = _profile(unknown, midpoint, axis, length, width)
    obscured = np.mean(unseen != 0) > .03 or np.max(np.mean(unseen != 0, axis=0)) > .42
    reasons = [f"两端相向，槽宽约 {width:.1f} px，估计净跨度 {gap:.1f} px"]
    kind = "perforated" if count else "solid"
    if count:
        reasons.append(f"沿槽方向有 {count} 个大小和间距相近的孔")
    doubt = []
    if obscured:
        doubt.append("断口有未知区域，可能受治具或遮挡影响")
    if not (a.rounded and b.rounded):
        doubt.append("圆头轮廓证据不足，需排除槽内遮挡")
    if lateral > .12 * width + .012 * length + .4:
        doubt.append("两槽中心线横向偏移，直筋假设较弱")
    if gap < .24 * width:
        doubt.append("断口很窄，需排除分割断裂")
    if not count and np.mean(opened != 0) > .035:
        doubt.append("断口有零散开口，未确认规则孔列")
    score = (.97 - .65 * mismatch - .38 * offset / length - .55 * (a.error + b.error)
             - .025 * gap / width + .04 * bool(count))
    if doubt:
        kind = "uncertain"
        score = min(.55, score * .58)
    elif kind == "solid":
        reasons.append("圆头轮廓相符，未见规则孔列，暂按实筋复核")
    p, q = sorted([a.center.tolist(), b.center.tolist()])
    if q[0] - p[0] < .01:
        p[0] = q[0] = float(midpoint[0])
        if p[1] > q[1]:
            p, q = q, p
    return {"p": p, "q": q, "width": width, "type": kind,
            "score": round(float(np.clip(score, 0., 1.)), 4), "reasons": reasons + doubt}


def detect(slots, unknown, *, max_gap_px=0) -> dict:
    """Return slot skeleton, one-to-one tab hypotheses, unused ends and warnings.

    max_gap_px limits free span, excluding both cap radii. Zero uses local width.
    Inputs are never modified. No image files, design data or metadata are read.
    """
    if slots.ndim != 2 or slots.shape != unknown.shape or not slots.size:
        raise ValueError("槽与未知区域必须是同尺寸的非空二维掩膜")
    limit = float(max_gap_px)
    if not math.isfinite(limit) or limit < 0:
        raise ValueError("净筋最大跨度必须是非负有限数")
    slots = (slots != 0).astype(np.uint8) * 255
    unknown = (unknown != 0).astype(np.uint8)
    warnings, ends, unmatched = [], [], []
    skeleton, tips, codes, distance, holes = _skeleton(slots, warnings)
    if not cv2.countNonZero(skeleton):
        warnings.append("没有可追踪的槽骨架，请复核分割与采样尺度")
    elif not len(tips):
        warnings.append("未发现开口槽端，闭环或连通区域仍需复核")
    if len(tips):
        for y, x in tips.tolist():
            trace = _trace(x, y, codes, distance)
            end = _measure(slots, *trace) if trace is not None else None
            if end is None:
                unmatched.append([x, y])
            else:
                ends.append(end)
    if unmatched:
        warnings.append(f"{len(unmatched)} 个端点直段不足或端形异常，未拟合为直筋")

    # Same-component pairs are intentional: a loop may have just one tab.
    pairs = []
    ends.sort(key=lambda end: end.center[0])
    xs = [end.center[0] for end in ends]
    for i, a in enumerate(ends):
        # Width mismatch <= .27 of the mean implies mean < 1.16 * either width.
        bound = 1.16 * a.width
        reach = bound + (limit or 4.5 * bound)
        for j in range(i + 1, bisect_right(xs, xs[i] + reach)):
            if abs(a.center[1] - ends[j].center[1]) > reach:
                continue
            candidate = _pair(a, ends[j], slots, unknown, holes, limit)
            if candidate:
                pairs.append((candidate, i, j))
    candidates, used = [], set()
    for candidate, i, j in sorted(pairs, key=lambda item: -item[0]["score"]):
        if i in used or j in used:
            continue
        candidates.append(candidate)
        used.update((i, j))
    if len(used) < len(ends):
        warnings.append(f"{len(ends)-len(used)} 个槽端无可靠直线配对，请核查错位、弯槽、遮挡或跨度上限")
    unmatched.extend(end.center.tolist() for i, end in enumerate(ends) if i not in used)
    if any(c["type"] == "uncertain" for c in candidates):
        warnings.append("有断口尚待确认，请复核原图或补拍")
    return {"skeleton": skeleton * 255, "candidates": candidates,
            "unmatched": unmatched, "warnings": warnings}
