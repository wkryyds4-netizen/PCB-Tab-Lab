"""Local straight-edge and cutter-centre hypotheses, in image pixels."""

import math

import cv2
import numpy as np


_SIDES = ((-1, "minus", "负侧"), (1, "plus", "正侧"))


def _sample(mask, xy, outside):
    """Bilinear samples of a binary mask. Work on the local crop only."""
    h, w = mask.shape
    x0, y0 = np.maximum(np.floor(xy.min(axis=(0, 1))).astype(int) - 1, 0)
    x1, y1 = np.minimum(np.ceil(xy.max(axis=(0, 1))).astype(int) + 2, (w, h))
    crop = (mask[y0:y1, x0:x1] != 0).astype(np.float32)
    return cv2.remap(crop, (xy - (x0, y0)).astype(np.float32), None,
                     cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT,
                     borderValue=outside)


def _sections(slots, unknown, ends, u, n, width):
    # Walk *away* from the rounded tips. For each half-profile use the first
    # transition out of the opening containing the axis, never a nearby hole.
    depth = np.linspace(max(1., .18 * width), max(10., 2.1 * width),
                        min(96, max(10, math.ceil(2 * width))))
    base = np.vstack((ends[0] - depth[:, None] * u, ends[1] + depth[:, None] * u))
    count = min(512, max(10, math.ceil(2.2 * width)))
    offsets = np.linspace(-1.1 * width, 1.1 * width, 2 * count + 1)
    xy = base[:, None, :] + offsets[:, None] * n
    opening = _sample(slots, xy, 0)
    hidden = _sample(unknown, xy, 1) > 0
    rows = np.arange(len(base))
    for sign, key, label in _SIDES:
        profile = opening[:, count::sign]
        first = np.argmax(profile < .5, axis=1)
        a = profile[rows, np.maximum(first - 1, 0)].astype(float)
        b = profile[rows, first].astype(float)
        distance = (first - 1 + (a - .5) / np.maximum(a - b, 1e-6)) * offsets[count + 1]
        blocked = np.logical_or.accumulate(hidden[:, count::sign], axis=1)[rows, first]
        ok = (first > 0) & ~blocked & (distance > .10 * width) & (distance < width)
        yield key, label, depth, np.where(ok, sign * distance, np.nan).reshape(2, -1)


def _fit(x, y):
    """Median initialisation, then trim isolated nicks before least squares."""
    mid = len(x) // 2
    slope = ((np.median(y[mid:]) - np.median(y[:mid])) /
             (np.median(x[mid:]) - np.median(x[:mid])))
    intercept = np.median(y - slope * x)
    for _ in range(2):
        residual = np.abs(y - (intercept + slope * x))
        # At shallow angles a true wall can step by a full pixel. Trimming
        # below that scale can lock the fit to the longest horizontal tread.
        keep = residual <= max(1.05, 3 * np.median(residual))
        xx, yy = x[keep], y[keep]
        dx = xx - xx.mean()
        slope = (dx @ (yy - yy.mean())) / (dx @ dx)
        intercept = yy.mean() - slope * xx.mean()
    return slope, intercept


def _edge(depth, traces, half, width):
    # A joint fit alone can bridge a step or a V-shaped pair of slots.
    # Demand independent support and compatible tangents on BOTH arms.
    arms = []
    tol = max(.85, .055 * width)
    for direction, trace in zip((-1, 1), traces):
        visible = np.isfinite(trace)
        d = depth[visible]
        if (len(d) < 5 or d[0] > max(2.5, .48 * width) or
                d[-1] - d[0] < max(4., .78 * width)):
            return None, "两端的可见直槽段不足，可能有遮挡或拐角"
        x = direction * (half + d)
        y = trace[visible]
        m, b = _fit(x, y)
        good = np.abs(y - (m * x + b)) <= tol
        if (good.sum() < .68 * len(depth) or good.mean() < .8 or
                d[good][0] > max(2.5, .48 * width)):
            return None, "槽缘不连续或弯曲"
        arms.append((x[good][::direction], y[good][::direction], m, b))

    (x0, y0, m0, b0), (x1, y1, m1, b1) = arms
    # Compare independent extrapolations at the middle of the gap. Even a
    # small residual on a joint line can hide substantially displaced walls.
    if abs(b1 - b0) > max(1.75, .07 * width):
        return None, "两端槽缘向筋中部延伸后错位"
    x, y = np.concatenate((x0, x1)), np.concatenate((y0, y1))
    m, b = _fit(x, y)
    error = np.abs(y - (m * x + b))
    if (abs(m) > .27 or abs(m0 - m1) > max(.085, .95 / width)
            or np.mean(error <= tol) < .90
            or max(abs(m0 - m), abs(m1 - m)) * (half + width) > max(1.6, .11 * width)):
        return None, "两端槽缘错位、弯曲或切向不一致"
    residual = np.median(error)
    value = "小于 0.1" if residual < .1 else f"约 {residual:.1f}"
    return (m, b), f"两端共 {len(x)} 个有效截面，残差中位数{value} px"


def _check_web(slots, unknown, mid, u, n, half, fits, width):
    """Return whether to keep the inferred edges and any reason to stop."""
    m0, b0 = fits["minus"]
    m1, b1 = fits["plus"]
    along = np.linspace(-half, half, max(5, math.ceil(2 * half) + 1))
    centre = .5 * ((m0 + m1) * along + b0 + b1)
    across = np.linspace(-.2 * width, .2 * width, min(257, max(5, math.ceil(.4 * width) + 1)))
    band = mid + along[:, None, None] * u + (centre[:, None] + across)[:, :, None] * n
    if np.any(_sample(unknown, band, 1) > 0):
        return True, "跨筋区域有遮挡或未知像素，仅保留推断边"
    opened = (_sample(slots, band, 0) >= .5).mean(axis=1)
    if min(opened[0], opened[-1]) < .6:
        return True, "未在候选两端核实槽口"
    if np.count_nonzero(opened <= .4) < max(1, .2 * (2 * half - width)):
        return False, "两端之间缺少实体断口证据"
    return True, None


def _hits(mask, line, radius, *, invert=False):
    """Any pixel centre of the indicated class within the swept disk?"""
    lo = np.maximum(np.floor(line.min(axis=0) - radius - 1).astype(int), 0)
    hi = np.ceil(line.max(axis=0) + radius + 2).astype(int)
    crop = mask[lo[1]:hi[1], lo[0]:hi[0]]
    ys, xs = np.nonzero(crop == 0 if invert else crop)
    if not len(xs):
        return False
    v = line[1] - line[0]
    delta = np.column_stack((xs, ys)) + lo - line[0]
    t = np.clip((delta @ v) / (v @ v), 0., 1.)
    return bool(np.any(np.sum((delta - t[:, None] * v) ** 2, axis=1) <= radius ** 2))


def _landing(slots, line, radius, overlap):
    """Check both end disks plus a short run into each observed opening."""
    if np.any(line < radius) or np.any(line > np.array(slots.shape[::-1]) - 1 - radius):
        return False
    step = line[1] - line[0]
    step *= overlap / np.linalg.norm(step)
    for point, delta in zip(line, (step, -step)):
        # Allow tangency to a rasterised wall. For very small cutters retain a
        # centre pixel test even if the interior of the disk contains no pixel.
        if not slots[round(point[1]), round(point[0])]:
            return False
        if _hits(slots, np.array([point, point + delta]), max(0., radius - .65), invert=True):
            return False
    return True


def _one(slots, unknown, candidate, tool):
    edges, paths, notes = {}, {}, []
    result = {"edges": edges, "paths": paths, "notes": notes}
    try:
        ends = np.asarray((candidate["p"], candidate["q"]), dtype=float)
        width = float(candidate["width"])
    except (KeyError, TypeError, ValueError, OverflowError):
        notes.append("缺少有效的槽端或槽宽")
        return result
    h, w = slots.shape
    if (ends.shape != (2, 2) or not np.isfinite(ends).all() or
            np.any(ends < 0) or np.any(ends > (w - 1, h - 1)) or
            not 3 <= width <= min(h, w)):
        notes.append("槽端越界或槽宽不足以量边")
        return result
    delta = ends[1] - ends[0]
    half = .5 * np.linalg.norm(delta)
    if half < .44 * width:
        notes.append("两槽端中心间距过小，无法核实断口")
        return result
    u = delta / (2 * half)
    n = np.array([-u[1], u[0]])
    mid = ends.mean(axis=0)
    reach = half + max(2., .6 * width)
    span = np.array([-reach, reach])
    fits = {}
    for key, label, depth, trace in _sections(slots, unknown, ends, u, n, width):
        fit, reason = _edge(depth, trace, half, width)
        notes.append(label + reason)
        if fit is None:
            continue
        m, b = fit
        points = mid + span[:, None] * u + (m * span + b)[:, None] * n
        if np.any(points < 0) or np.any(points > (w - 1, h - 1)):
            notes.append(label + "延伸超出视野")
            continue
        fits[key] = (m, b)
        edges[key] = points.tolist()
    if len(fits) < 2:
        notes.append("缺少完整双边证据，无法核实刀具净空")
        return result

    m0, b0 = fits["minus"]
    m1, b1 = fits["plus"]
    widths = ((m1 - m0) * span + b1 - b0) / math.hypot(1., max(abs(m0), abs(m1)))
    if (widths.min() < .60 * width or widths.max() > 1.5 * width or
            np.ptp(widths) > max(1.5, .12 * width) or abs(m1 - m0) > .065):
        notes.append("实测槽宽与候选不符或两边不平行，需复核")
        return result
    notes.append(f"拟合槽宽约 {widths.mean():.1f} px")

    keep_edges, problem = _check_web(slots, unknown, mid, u, n, half, fits, widths.mean())
    if problem:
        notes.append(problem)
        if not keep_edges:
            edges.clear()
        return result
    if not math.isfinite(tool) or tool <= 0:
        notes.append("未标定或刀径未知，仅保留推断边")
        return result
    if candidate.get("type") == "uncertain":
        notes.append("连接筋类型待确认，仅保留推断边")
        return result
    spare = widths.min() - tool
    if spare < -1e-5:  # permit numerical round-off only
        notes.append("刀径大于实测槽宽" if spare <= -.5 else
                     "刀径接近槽宽，最窄处无法确认净空，仅保留推断边")
        return result
    if spare < .5:
        notes.append("刀径接近槽宽，两侧刀心可能重合，需复核净空")
    radius = .5 * tool
    for sign, key, label in _SIDES:
        slope, _ = fits[key]
        inward = -sign * (n - slope * u) / math.hypot(1., slope)
        line = np.asarray(edges[key]) + radius * inward
        if _hits(unknown, line, radius + math.sqrt(.5)):
            notes.append(label + "刀具扫掠区存在遮挡或未知像素")
        elif not _landing(slots, line, radius, .28 * width):
            notes.append(label + "刀具端部无法完整落入实测槽内")
        else:
            paths[key] = line.tolist()
    if paths:
        notes.append("刀心按同名侧保留分别推断，保留侧待复核")
    return result


def plan(slots, unknown, candidates, *, tool_px=0.0) -> list[dict]:
    """Return independent minus/plus edge and path hypotheses in input order.

    The positive normal to p -> q is (-uy, ux). tool_px is a diameter in
    original image pixels. Zero leaves paths empty even for well-fitted edges.
    """
    if slots.ndim != 2 or unknown.shape != slots.shape or not slots.size:
        raise ValueError("槽和未知区必须为同尺寸的非空二维掩膜")
    tool = float(tool_px)
    return [_one(slots, unknown, candidate, tool) for candidate in candidates]
