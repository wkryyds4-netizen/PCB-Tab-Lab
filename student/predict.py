"""Offline, single-image entry point for the frozen lesson 07 ranking rule."""
import argparse
import json
from pathlib import Path

import cv2
import numpy as np
import torch
from PIL import Image, ImageOps

from bridge07 import dependencies, sha
from channels07 import observe
from fusion07 import combine
from scaling import Scaled
from student import locate
from viewer import link, pack, page

ROOT = Path(__file__).resolve().parents[1]
DEFAULT = ROOT / "models" / "student-synthetic-2412.pt"
DEFAULT_SHA = "42b1d276a632ec3cfcedde1758cbde6efe5fcf8d45efd49faba373bff728b857"


def load_model(path, device):
    fingerprint = sha(path)
    if path.resolve() == DEFAULT.resolve() and fingerprint != DEFAULT_SHA:
        raise ValueError("The bundled synthetic checkpoint has changed.")
    checkpoint = torch.load(path, map_location="cpu", weights_only=True)
    if checkpoint["width"] != "wide":
        raise ValueError("Expected the 1,057,287 parameter wide architecture.")
    model = Scaled(1.5)
    model.load_state_dict(checkpoint["weights"], strict=True)
    model.phase("eval")
    label = f"wide / {checkpoint['stage']} / {int(checkpoint['seed'])}"
    return model.to(device), label, fingerprint


def read_image(path):
    with Image.open(path) as original:
        rgba = ImageOps.exif_transpose(original).convert("RGBA")
        bg = Image.new("RGB", rgba.size, "white")
        bg.paste(rgba, mask=rgba.getchannel("A"))
        return cv2.cvtColor(np.asarray(bg), cv2.COLOR_RGB2BGR)


@torch.inference_mode()
def predict(photo, out, weights, device):
    if out.exists():
        raise FileExistsError(f"Choose a new output directory: {out}")
    if device == "auto":
        device = "cuda" if torch.cuda.is_available() else "cpu"
    if device == "cuda" and not torch.cuda.is_available():
        raise RuntimeError("CUDA is unavailable. Try --device cpu.")
    torch.set_num_threads(3)
    torch.backends.cudnn.benchmark = False
    torch.backends.cudnn.deterministic = True
    model, label, fingerprint = load_model(weights, device)
    image = read_image(photo)
    h, w = image.shape[:2]
    if min(w, h) < 64:
        raise ValueError("The shorter side must be at least 64 pixels.")
    found = locate(model, image, .10, device)
    raw = [p for i, p in enumerate(found) if i < 12 or p["score"] >= .40]
    geometry = observe(image)
    result = combine(geometry, raw)
    info = dict(photo=sha(photo), model=label, weights=fingerprint,
                device=device, worker=dependencies(), width=w, height=h,
                coordinates="pixels after EXIF orientation, origin upper left, x right, y down")
    data = dict(study=False, start="image", model=label, labels={"local": "自选图片"},
                boards={"image": dict(w=w, h=h, url=link(photo.resolve(), out.resolve()),
                                      group="local", pts=None)},
                models={"one": {"image": pack(result)}})
    html = page(data)
    payload = json.dumps(dict(info=info, geometry=geometry, results=result),
                         ensure_ascii=False, allow_nan=False, indent=1)
    out.mkdir(parents=True, exist_ok=False)
    (out / "prediction.json").write_text(payload, encoding="utf8")
    (out / "compare.html").write_text(html, encoding="utf8")
    print(f"{label} | {device} | {w} x {h} px")
    print(f"student {len(raw)}, BridgeLab {len(result['bridge'])}, "
          f"joint top {len(result['joint'][:12])}, priority {len(result['priority'])}")
    print(out / "compare.html")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--photo", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--weights", type=Path, default=DEFAULT)
    parser.add_argument("--device", choices=["auto", "cpu", "cuda"], default="auto")
    predict(**vars(parser.parse_args()))
