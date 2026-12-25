"""Image-space evidence for routed PCB openings. No recipes or scale required."""

from collections.abc import Mapping
from numbers import Integral

import cv2
import numpy as np


_CROSS = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
_LIGHTS = ("left", "right", "top", "bottom")


def _bgr(frame):
    return (isinstance(frame, np.ndarray) and frame.dtype == np.uint8
            and frame.ndim == 3 and frame.shape[2] == 3 and frame.size > 0)


def _directional(gray, lights, radius, warnings):
    """Check geometry before using the opposing pairs to support diffuse edges."""
    if lights is None:
        return None, None

    def fallback(reason):
        warnings.append(reason + "，已退回单张顶光。")
        return None, None

    h, w = gray.shape
    if (not isinstance(lights, Mapping)
            or any(not _bgr(lights.get(k)) or lights[k].shape[:2] != (h, w)
                   for k in _LIGHTS)):
        return fallback("四向斜光不完整或图像规格不一致")
    scale = min(1., 960 / max(h, w))
    size = (int(w * scale) // 2 * 2, int(h * scale) // 2 * 2)
    if min(size) < 16:
        return fallback("视野过小，无法核对四向斜光的配准")
    window = cv2.createHanningWindow(size, cv2.CV_32F)

    def texture(frame):
        small = cv2.resize(frame, size, interpolation=cv2.INTER_AREA).astype(np.float32)
        return (small - cv2.GaussianBlur(small, (0, 0), 3)) * window

    reference = texture(gray)
    frames = []
    means = []
    valid = np.ones_like(gray, bool)
    for name, label in zip(_LIGHTS, ("左", "右", "上", "下")):
        frame = cv2.cvtColor(lights[name], cv2.COLOR_BGR2GRAY)
        mean, std = cv2.meanStdDev(frame)
        if std.item() < 2:
            return fallback(f"{label}光几乎没有明暗变化")
        (dx, dy), quality = cv2.phaseCorrelate(reference, texture(frame))
        if not np.isfinite(quality) or quality < .09:
            return fallback(f"{label}光与漫射图配准不可靠")
        shift = np.hypot(dx, dy) / scale
        if not np.isfinite(shift) or shift > max(1.5, .95 / scale):
            return fallback(f"{label}光相对漫射图疑似错位 {shift:.1f} 像素")
        frames.append(frame)
        means.append(mean.item())
        valid &= frame < 250
    if np.array_equal(frames[0], frames[1]) and np.array_equal(frames[2], frames[3]):
        return fallback("相对方向的斜光图重复，缺少换向证据")
    if any(np.array_equal(f, g) for i, f in enumerate(frames) for g in frames[:i]):
        warnings.append("有斜光图重复，请核对灯位。重复的对向图不提供换向证据。")
    if min(means) < .5 * max(means):
        return fallback("各方向平均亮度差异过大")
    left, right, top, bottom = [cv2.convertScaleAbs(f, alpha=min(means) / m)
                               for f, m in zip(frames, means)]

    # Normal component of the illumination change. An edge that responds only
    # along its tangent provides little evidence of a wall. Never move the edge.
    peak = cv2.max(cv2.max(left, right), cv2.max(top, bottom))
    gx = cv2.Sobel(gray, cv2.CV_32F, 1, 0)
    gy = cv2.Sobel(gray, cv2.CV_32F, 0, 1)
    dx = cv2.subtract(left, right, dtype=cv2.CV_32F)
    dy = cv2.subtract(top, bottom, dtype=cv2.CV_32F)
    alignment = np.abs(gx * dx + gy * dy) / (cv2.magnitude(gx, gy) + 20)
    denom = peak.astype(np.float32) + 8
    valid &= peak >= 14
    support = np.minimum(alignment * 48 / denom, 16)
    support[~valid] = 0
    changing = (cv2.max(np.abs(dx), np.abs(dy)) > .38 * denom) & valid
    # A weak groove may have a flat centre. Extend edge support inward only
    # where the illumination actually changes, to avoid two artificial rails.
    edge = cv2.dilate(support.astype(np.uint8), _CROSS, iterations=2)
    core = _near(edge, radius * .5)
    edge[changing] = core[changing]
    edge[~valid] = 0
    return edge, changing.astype(np.uint8) * 255


def _bright_openings(low, chroma, sensitivity):
    """Independent bright regions, including narrow arms on much wider cutouts.

    The local contrast used for slots vanishes in a broad, uniformly bright
    opening. Do not let its maximum width disqualify the adjoining narrow arms.
    """
    short = min(low.shape)
    neutral = cv2.addWeighted(low, 1, chroma, -.9, 0)
    threshold, light = cv2.threshold(neutral, 0, 255, cv2.THRESH_BINARY | cv2.THRESH_OTSU)
    hi = cv2.mean(neutral, mask=light)[0]
    lo = cv2.mean(neutral, mask=~light)[0]
    if hi < 150 or hi - lo < 58:
        return None
    cutoff = max(105, min(threshold + 5, (hi + lo) * .5 + 8)) - .45 * sensitivity
    raw = cv2.compare(neutral, cutoff, cv2.CMP_GE) & cv2.compare(chroma, 20, cv2.CMP_LE)
    if cv2.countNonZero(raw) < .01 * raw.size:
        return None

    # Reject the outside of the panel but retain channels that run out of the
    # photo between two visible board edges. A border flood fill loses these.
    radius = max(3, min(7, round(.005 * short)))
    substrate = cv2.morphologyEx(~raw, cv2.MORPH_OPEN, _CROSS, iterations=radius)
    contours, _ = cv2.findContours(substrate, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    bodies = [c for c in contours if cv2.contourArea(c) > .002 * short ** 2]
    if not bodies:
        return None
    hull = cv2.convexHull(np.vstack(bodies))
    envelope = cv2.fillConvexPoly(np.zeros_like(raw), hull, 255)
    raw &= envelope

    # Select thick, extended cores BEFORE restoring the lip. Thin lettering,
    # individual plated holes and pads touching via a glint then stay separate.
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (2 * radius + 1,) * 2)
    inner = cv2.erode(raw, kernel)
    n, labels, stats, _ = cv2.connectedComponentsWithStats(inner)
    size_ok = ((stats[:, 4] >= max(95, .0015 * short ** 2))
               & (np.maximum(stats[:, 2], stats[:, 3]) >= max(36, .15 * short)))
    size_ok[0] = False
    if not np.any(size_ok):
        return None
    distance = cv2.distanceTransform(inner, cv2.DIST_L2, 5)
    selected = np.zeros(n, np.uint8)
    selected[labels[distance >= max(3, .006 * short)]] = 255
    selected[~size_ok] = 0
    if not np.any(selected):
        return None
    core = cv2.dilate(selected[labels], kernel) & raw
    # Allow a one-pixel transition through colour fringing, never a gap fill.
    rim = cv2.addWeighted(low, 1, chroma, -.35, 0)
    rim = cv2.compare(rim, cutoff, cv2.CMP_GE) & cv2.compare(chroma, 70, cv2.CMP_LE)
    return cv2.dilate(core, _CROSS) & rim & envelope


def _top_scores(image, radius, support, sensitivity):
    # A coloured solder mask can be quite dim in grayscale. Measure darkening
    # using the brightest channel and whitening using the dimmest one.
    b, g, r = cv2.split(image)
    high = cv2.max(b, cv2.max(g, r))
    low = cv2.min(b, cv2.min(g, r))
    chroma = cv2.subtract(high, low)
    h, w = high.shape
    side = 2 * radius + 1
    kernel = cv2.getStructuringElement(cv2.MORPH_RECT, (side, side))
    small_size = (max(1, w * 12 // side), max(1, h * 12 // side))

    def contrast(field, polarity):
        op = cv2.MORPH_CLOSE if polarity > 0 else cv2.MORPH_OPEN
        surround = cv2.morphologyEx(cv2.blur(field, (3, 3)), op, kernel,
                                    borderType=cv2.BORDER_REPLICATE)
        spread = cv2.addWeighted(surround, polarity, field, -polarity, 0)
        # A row of gold pads can inflate the closing even on bare solder mask.
        # Bound its influence with a coarse local median, at original pixel centres.
        small = cv2.resize(field, small_size, interpolation=cv2.INTER_AREA)
        median = cv2.resize(cv2.medianBlur(small, 17), (w, h))
        base = cv2.addWeighted(median, polarity, field, -polarity, 0)
        score = cv2.min(spread, cv2.addWeighted(base, 1.1, spread, .07, 0))
        score = cv2.addWeighted(score, 1, chroma, -.37, 0)
        # Reduce spill over the lip of a high-contrast slot, especially at holes.
        peak = cv2.dilate(score, np.ones((9, 9), np.uint8))
        score = cv2.addWeighted(score, 1, cv2.subtract(peak, 50), -.22, 0)
        if support is not None:
            score = cv2.add(score, cv2.min(score, support))
        return score

    return contrast(high, 1), contrast(low, -1), _bright_openings(low, chroma, sensitivity)


def _back_score(gray, warnings):
    # Otsu's threshold can sit right on the dark mode for a two-tone image.
    # Use the midpoint of the two populations for a repeatable edge location.
    _, light = cv2.threshold(gray, 0, 255, cv2.THRESH_BINARY | cv2.THRESH_OTSU)
    hi = cv2.mean(gray, mask=light)[0]
    lo = cv2.mean(gray, mask=cv2.bitwise_not(light))[0]
    if not 0 < cv2.countNonZero(light) < gray.size or hi - lo < 16:
        warnings.append("背光明暗分离不足，请检查曝光、遮挡和透光条件。")
        return np.zeros_like(gray)
    gain = 200 / (hi - lo)
    return cv2.addWeighted(gray, gain, gray, 0, 128 - gain * (hi + lo) * .5)


def _shapes(mask):
    """Keep narrow paths of arbitrary curvature and separate small round drills."""
    h, w = mask.shape
    minimum_length = max(15, min(h, w) * .038)
    cleaned = cv2.morphologyEx(mask, cv2.MORPH_OPEN, _CROSS)
    n, labels, stats, _ = cv2.connectedComponentsWithStats(cleaned)
    distance = cv2.distanceTransform(cleaned, cv2.DIST_L2, 5)
    paths = []
    holes = np.zeros(n, np.uint8)
    for i in np.flatnonzero(stats[:, 4] >= 5):
        x, y, bw, bh, area = map(int, stats[i])
        if not i or x == 0 or y == 0 or x + bw == w or y + bh == h:
            continue
        if min(bw, bh) >= .70 * max(bw, bh) and .52 <= area / (bw * bh) <= .96:
            holes[i] = 255
        if max(bw, bh) < minimum_length:
            continue
        roi = np.s_[y:y + bh, x:x + bw]
        region = cv2.compare(labels[roi], int(i), cv2.CMP_EQ)
        width = 2 * cv2.minMaxLoc(distance[roi], mask=region)[1]
        # Area / thickness still measures length on a bent or closed slot.
        # In a uniform strip the mean interior distance is about width / 4.
        # A bulky component with fine leads gives a much smaller ratio.
        if (width >= 3.5 and area >= 3.3 * width ** 2 and max(bw, bh) >= 3.3 * width
                and cv2.mean(distance[roi], mask=region)[0] >= .21 * width):
            paths.append((i, width, area))
            holes[i] = 0
    selected = np.zeros(n, np.uint8)
    width = 0.
    if paths:
        width = max(paths, key=lambda item: item[2])[1]
        for i, thickness, _ in paths:
            if thickness >= .38 * width:
                selected[i] = 255
    holes[np.maximum(stats[:, 2], stats[:, 3]) > .70 * width] = 0
    return selected[labels], holes[labels], width


def _near(mask, radius):
    k = int(round(radius)) * 2 + 1
    return cv2.dilate(mask, cv2.getStructuringElement(cv2.MORPH_RECT, (k, k)))


def _adjacent(evidence, paths, width):
    """Flag local obstructions without labelling the exterior of a panel."""
    evidence = cv2.morphologyEx(evidence, cv2.MORPH_OPEN, _CROSS, iterations=2)
    n, labels, stats, _ = cv2.connectedComponentsWithStats(evidence)
    touching = np.zeros(n, np.uint8)
    touching[labels[_near(paths, .45 * width) != 0]] = 255
    touching[stats[:, 4] < .20 * width ** 2] = 0
    touching[0] = 0
    return cv2.bitwise_and(touching[labels], _near(paths, 3 * width))


def segment(image, lights=None, *, mode="top", sensitivity=0) -> dict:
    """Return slots, unknown, response, warnings and optional bright openings.

    openings is a separate original-size uint8 mask for local gap checks. It
    never substitutes for slots or overrides visibility warnings on its own.
    """
    if not _bgr(image):
        raise ValueError("输入需为非空的 H×W×3 uint8 BGR 图像。")
    if mode not in ("top", "back"):
        raise ValueError("mode 必须是 top 或 back。")
    if not isinstance(sensitivity, Integral) or not -30 <= sensitivity <= 30:
        raise ValueError("sensitivity 必须是 -30 到 30 之间的整数。")
    sensitivity = int(sensitivity)
    warnings = []
    gray = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
    unknown = np.zeros_like(gray)
    openings = None
    if min(gray.shape) < 5:
        return dict(slots=unknown.copy(), unknown=unknown, response=unknown.copy(),
                    warnings=["图像尺寸过小，无法分辨槽口。"])
    if mode == "back":
        response = _back_score(gray, warnings)
        mask = cv2.compare(response, 128 - 2 * sensitivity, cv2.CMP_GE)
        slots, holes, width = _shapes(mask)
    else:
        # Leave room for a full-width channel even on a tight field crop.
        radius = max(14, round(min(gray.shape) * .045))
        support, changing = _directional(gray, lights, radius, warnings)
        dark, bright, openings = _top_scores(image, radius, support, sensitivity)
        threshold = round(26 - .55 * sensitivity)
        mask = cv2.compare(dark, threshold, cv2.CMP_GE)
        slots, holes, width = _shapes(mask)
        light_mask = cv2.compare(bright, threshold + 9, cv2.CMP_GE)
        pale, pale_holes, pale_width = _shapes(light_mask)
        if width:
            unknown = _adjacent(light_mask & ~slots, slots, width)
            if cv2.countNonZero(unknown):
                warnings.append("暗槽旁出现局部亮区，可能有支撑或反光，已标记待查。")
        if pale_width >= max(4.5, .6 * width):
            warnings.append("顶光下有浅色长条，可能是亮槽、丝印或治具反光，请复核。")
            slots |= pale & ~unknown
            holes |= pale_holes
            width = max(width, pale_width)
        if width and changing is not None:
            shadow = _adjacent(changing & ~slots & ~holes, slots, width)
            if cv2.countNonZero(shadow):
                # Shadow sides can swap across a narrow zero-difference line.
                shadow = cv2.morphologyEx(shadow, cv2.MORPH_CLOSE, _CROSS,
                                          iterations=max(1, round(.12 * width)))
                unknown |= shadow & ~slots & ~holes
                warnings.append("槽旁有随光向显著变化的阴影，可能存在遮挡或同色治具，已标记待查。")
        response = cv2.addWeighted(cv2.max(dark, bright), 2., gray, 0, 0)
    if width:
        slots |= holes & _near(slots, 3 * width) & ~unknown
    else:
        warnings.append("未提取到清晰的长槽，请核对光照、视野和采样分辨率。")
    result = dict(slots=slots, unknown=unknown, response=response, warnings=warnings)
    if openings is not None:
        result["openings"] = openings
    return result
