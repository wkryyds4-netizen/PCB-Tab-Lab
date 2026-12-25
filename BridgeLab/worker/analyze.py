"""BridgeLab offline worker. A single call receives pixels and settings, never annotations."""
import argparse
import json
import math
import os
import sys
import time
from pathlib import Path

# Apply decode limits before OpenCV is initialized.
os.environ.setdefault("OPENCV_IO_MAX_IMAGE_PIXELS", str(32_000_000))
import cv2 as cv
import numpy as np
from imaging import segment
from geometry import detect
from routes import plan
from openings import suggest, channel_array

VERSION = "0.1.0"
DIRECTIONS = ("left", "right", "top", "bottom")


def load_photo(name):
    path = Path(name)
    if path.suffix.lower() not in (".png", ".bmp", ".jpg", ".jpeg", ".tiff", ".tif"):
        raise ValueError("仅支持 PNG / JPEG / BMP / TIFF")
    if not path.is_file() or path.stat().st_size > 100 * 1024 * 1024:
        raise ValueError(f"请检查文件是否存在且不超过 100 MB · {path.name}")
    # Preserve camera-native pixel coordinates, including on phones that set EXIF rotation.
    im = cv.imdecode(np.fromfile(path, dtype=np.uint8), cv.IMREAD_COLOR | cv.IMREAD_IGNORE_ORIENTATION)
    if im is None or min(im.shape[:2]) < 48 or max(im.shape[:2]) > 16000 or im.shape[0] * im.shape[1] > 32_000_000:
        raise ValueError(f"无法读取图像或尺寸超出范围（短边 ≥ 48，长边 ≤ 16000，总像素 ≤ 3200 万）· {path.name}")
    return im


def bounded(value, low, high, name):
    number = float(value)
    if not low <= number <= high:
        raise ValueError(f"{name}超出范围 {low} – {high}")
    return number


def write_png(path, image):
    success, data = cv.imencode(".png", image, [cv.IMWRITE_PNG_COMPRESSION, 2])
    if not success:
        raise OSError("图层编码失败")
    data.tofile(path)


def checked_point(point, w, h):
    x, y = point
    return [bounded(x, 0, w - 1, "横坐标"), bounded(y, 0, h - 1, "纵坐标")]


def analyze(job, destination=None):
    start = time.perf_counter()
    mode = job.get("mode", "top")
    if mode not in ("top", "back", "multi"):
        raise ValueError("未知光源模式")
    scale = bounded(job.get("scale", 0), 0, 100, "尺度")
    tool = bounded(job.get("tool", 1.6), 0.01, 100, "刀径")
    sensitivity = int(bounded(job.get("sensitivity", 0), -30, 30, "灵敏度"))
    max_gap = bounded(job.get("maxGap", 0), 0, 16000, "最大净跨度")
    ref = load_photo(job["image"])
    h, w = ref.shape[:2]
    lights = None
    if mode == "multi":
        names = job.get("lights", {})
        if set(names) != set(DIRECTIONS) or len({Path(s).resolve() for s in [job["image"], *names.values()]}) != 5:
            raise ValueError("需要漫射、左、右、上、下五张独立照片")
        lights = {key: load_photo(names[key]) for key in DIRECTIONS}
        if any(im.shape != ref.shape for im in lights.values()):
            raise ValueError("光向图的像素尺寸与漫射参考图不匹配")
    read = time.perf_counter()
    rendered = segment(ref, lights, mode="back" if mode == "back" else "top", sensitivity=sensitivity)
    del lights
    masks = {key: rendered[key] for key in ("slots", "unknown", "response")}
    if any(arr.dtype != np.uint8 or arr.shape != (h, w) for arr in masks.values()):
        raise ValueError("图层格式错误")
    seg = time.perf_counter()
    slots, unknown = masks["slots"], masks["unknown"]
    found = detect(slots, unknown, max_gap_px=max_gap)
    masks["skeleton"] = found["skeleton"]
    warnings = [*rendered["warnings"], *found["warnings"]]
    if mode != "back" and job.get("checkOpenings", True):
        if "openings" in rendered:
            extra = suggest(ref, found["candidates"], rendered["openings"], max_gap)
        else:
            extra, light = channel_array(ref, found["candidates"], max_gap, sensitivity)
            if light is not None:
                rendered["openings"] = light
        if extra:
            warnings.append(f"亮区补查发现 {len(extra)} 处待查窄颈，无可靠槽端证据，不能据此生成刀心。")
            if len(extra)==120:
                warnings.append("亮区补查已达 120 处显示上限，建议分区复核。")
            found["candidates"].extend(extra)
    items = sorted(found["candidates"], key=lambda c: (round((c["p"][1]+c["q"][1])/16), c["p"][0]+c["q"][0]))
    if len(items) > 4096:
        raise ValueError("候选超过 4096 条，请分视野检查图像或调整分割")
    paired = time.perf_counter()
    px = tool / scale if scale else 0
    if px > max(w, h):
        raise ValueError("刀径换算后大于图像范围，请检查尺度")
    primary = [c for c in items if c.get("method") != "opening"]
    solutions = iter(plan(slots, unknown, primary, tool_px=px))
    paths = [dict(edges={},paths={},notes=[]) if c.get("method")=="opening" else next(solutions) for c in items]
    results = []
    for i, (cand, path) in enumerate(zip(items, paths, strict=True)):
        x, y = p = checked_point(cand["p"], w, h)
        u, v = q = checked_point(cand["q"], w, h)
        length = math.hypot(x-u, y-v)
        width = bounded(cand["width"], 0.01, math.hypot(w, h), "槽宽")
        item = dict(id=f"B{i+1:03d}", p=p, q=q, center=[(x+u)/2, (y+v)/2],
                    angle=math.degrees(math.atan2(v-y, u-x)), width=width, gap=max(0., length-width),
                    score=bounded(cand["score"], 0, 1, "几何评分"), kind=cand["type"],
                    method=cand.get("method", "slot"),
                    notes=list(dict.fromkeys([*cand["reasons"], *path["notes"]])))
        for key in ("edges", "paths"):
            item[key] = {}
            for side, line in path[key].items():
                if side not in ("minus", "plus") or len(line) != 2:
                    raise ValueError("候选边界格式错误")
                if key == "paths" and (not px or item["kind"] == "uncertain" or side not in item["edges"]):
                    continue
                item[key][side] = [checked_point(point, w, h) for point in line]
        results.append(item)
    done = time.perf_counter()
    miss = [checked_point(p, w, h) for p in found["unmatched"]]
    if not items:
        warnings.append("未找到符合条件的筋，不能据此认定全板没有连接筋。")
    if not scale:
        warnings.append("尺度未知，仅报告像素与推断板边。标定后可计算候选刀心。")
    if miss:
        warnings.append(f"共 {len(miss)} 个未配对端点，请检查盲区和断槽。")
    meta = dict(version=VERSION, width=w, height=h, mode=mode, scale=scale, tool=tool,
                sensitivity=sensitivity, maxGap=max_gap, checkOpenings=mode!="back" and bool(job.get("checkOpenings", True)),
                candidates=results, unmatched=miss,
                unknownFraction=float(np.count_nonzero(unknown))/unknown.size,
                slotFraction=float(np.count_nonzero(slots))/slots.size,
                warnings=list(dict.fromkeys(warnings)), coordinateFrame="image-pixels-top-left-y-down",
                timingsMs={key:round(1000*(b-a), 2) for key, a, b in [
                    ("decode", start, read), ("segment", read, seg), ("detect", seg, paired),
                    ("fit", paired, done), ("total", start, done)]})
    if destination:
        out = Path(destination)
        out.mkdir(exist_ok=True, parents=True)
        write_png(out/"raw.png", ref)
        for key, mat in masks.items():
            write_png(out/(key+".png"), mat)
        if "openings" in rendered:
            write_png(out/"openings.png", rendered["openings"])
        # Full-resolution inspection layer. Keep the unmodified binary masks as well.
        overlay = (ref * np.float32(.49)).astype(np.uint8)
        overlay[slots > 0] = (106, 80, 43)
        overlay[unknown > 0] = (124, 74, 180)
        overlay[cv.dilate(masks["skeleton"], np.ones((3, 3), np.uint8)) > 0] = (227, 223, 58)
        write_png(out/"network.png", overlay)
        (out/"analysis.json").write_text(json.dumps(meta, ensure_ascii=False, allow_nan=False, indent=2), encoding="utf8")
    return meta


def main():
    parser = argparse.ArgumentParser(description="BridgeLab • 单次离线分析")
    parser.add_argument("job", type=Path)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    try:
        if args.directory.exists() and any(args.directory.iterdir()):
            raise ValueError("输出目录必须为空，避免混用历史结果")
        cv.setNumThreads(min(6, os.cpu_count() or 1))
        job = json.loads(args.job.read_text(encoding="utf-8-sig"))
        analyze(job, args.directory)
    except Exception as exc:
        if isinstance(exc, cv.error):
            msg = "图像解码或计算异常。请检查格式、曝光和尺寸。 " + str(exc)[:320]
        else:
            msg = str(exc)[:460] or type(exc).__name__
        sys.stderr.buffer.write(msg.encode("utf8"))
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
