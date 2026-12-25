"""Finite PCB lab. Geometry writes the answer key; it is never input to the student."""
from __future__ import annotations
import json
import math
from pathlib import Path
import cv2
import numpy as np

SIZE = 160
STEP = 4
cv2.setNumThreads(1)


def lesson(seed, shifted=False):
    """Generate one training tensor and its hidden set of centre/tangent targets."""
    rng = np.random.default_rng(seed)
    u = rng.uniform
    def rand(a, b):
        return int(rng.integers(a, b + 1))
    def choose(seq):
        return seq[rand(0, len(seq)-1)]
    def color(c, noise):
        return tuple(int(t) for t in np.clip(np.array(c) + rng.normal(0, noise, 3), 0, 255))

    n = SIZE
    board = color(choose([(38,105,31), (64,134,24), (72,103,53), (57,40,100),
                          (158,77,26), (35,30,175), (50,50,43), (55,133,68)]), 16)
    bright = u() < (.96 if shifted else .44)
    bg = color([rand(174, 254) if bright else rand(7, 52)] * 3, 7)
    metal = color((94,166,204), 25)
    ink = color((205,220,217), 16)
    dark = color((36,34,32), 9)
    im = np.full((n,n,3), board, np.uint8)
    # Decoys: traces, ICs, pad rows, unpaired drills, printed runs and mounting holes.
    for _ in range(rand(6,30)):
        x, y = rand(0,n), rand(0,n)
        end = (x+rand(-43,43), y+rand(-43,43))
        cv2.line(im, (x,y), end, color(board, 14), rand(1,2))
    for _ in range(rand(0,4)):
        x,y = rand(-10,n),rand(-10,n)
        w,h = rand(7,30),rand(6,24)
        for j in range(x+2,x+w,5):
            cv2.line(im,(j,y-3),(j,y+h+3),ink,2)
        cv2.rectangle(im,(x,y),(x+w,y+h),dark,-1)
    for _ in range(rand(0,6)):
        x,y = rand(-12,n),rand(-12,n)
        r = rand(2,7)
        for j in range(rand(1,9)):
            off = j*(2*r+rand(1,3))
            pt = (x+off,y) if x%2 else (x,y+off)
            cv2.circle(im,pt,r,metal if y%2 else ink,-1)
            cv2.circle(im,pt,max(1,r-2),bg if x%3 else dark,-1)
    for _ in range(rand(0,4)):
        cv2.putText(im, choose(["R10","C7","VCC","88","+","A2"]),
                    (rand(-10,n),rand(0,n)),0,u(.2,.6),ink,rand(1,2),cv2.LINE_AA)
    # Slots have varying contrast, end separation, orientation and occluding side walls.
    rot = u(-22,22) if u()<.8 else u(-44,44)
    rot += 90*rand(0,1)
    matrix = cv2.getRotationMatrix2D((n/2,n/2), -rot, 1.)
    layer = np.zeros((n,n),np.uint8)
    refs = []
    rows = [rand(52,108)] if u()<.6 else [rand(25,58),rand(100,132)]
    if u() < .09:
        rows = []
    for y in rows:
        w = rand(5,16) if not shifted else rand(4,13)
        x = rand(37,123)
        gap = int(np.clip(w*u(1.25,5.5) if shifted else w*u(.62,3.1), 5,57))
        kind = choose(["solid","perf","perf","solid","solid","perf","continuous",
                       "single","isolated","wide"])
        if kind=="wide":
            gap = rand(80,122)
        left = int(x - gap/2 - w/2)
        right = 2*x-left
        l = rand(-10, max(-9,left-16))
        r = rand(min(n+9,right+16), n+10)
        if u() < .62:
            l,r = -5,n+5
        if kind=="continuous":
            cv2.line(layer,(l,y),(r,y),255,w)
        elif kind=="single":
            cv2.line(layer,(l,y),(left,y),255,w)
        elif kind=="isolated":
            for j in range(rand(2,12)):
                cv2.circle(layer,(x+j*7,y),rand(1,2),255,-1)
        else:
            cv2.line(layer,(l,y),(left,y),255,w)
            cv2.line(layer,(right,y),(r,y),255,w)
            if kind=="wide":
                continue
            if kind=="perf":
                m = rand(3,7)
                for delta in np.linspace(-.38*gap,.38*gap,m):
                    cv2.circle(layer,(int(x+delta+.5),y),max(1,int(min(w*.14,.31*gap/m))),255,-1)
            refs.append((x,y,rot%180))

    im = cv2.warpAffine(im,matrix,(n,n),borderValue=board)
    layer = cv2.warpAffine(layer,matrix,(n,n),flags=cv2.INTER_NEAREST)
    if u() < .68:
        shadow = cv2.warpAffine(layer,np.float32([[1,0,rand(-3,3)],[0,1,rand(1,4)]]),(n,n))
        im[shadow>0] = color(dark,10)
    im[layer>0] = bg
    if u()<.35:
        edge = cv2.morphologyEx(layer,cv2.MORPH_GRADIENT,np.ones((2,2),np.uint8))
        im[edge>0] = color(choose([dark,ink]),14)
    sim = im.astype(np.float32)
    sim *= np.linspace(u(.76,1.07),u(.83,1.19),n,dtype=np.float32)[None,:,None]
    sim += rng.normal(0,u(1,7),(n,n,1)).astype(np.float32)
    im = cv2.GaussianBlur(sim.clip(0,255).astype(np.uint8),(5,5),u(.35,1.25 if shifted else .9))
    truth = []
    for x,y,angle in refs:
        xy = matrix @ np.array([x,y,1])
        if np.all((xy>=4)&(xy<n-4)):
            truth.append(dict(center=xy.round(4).tolist(),angle=round(angle,3)))
    return im, truth


def example_id(seed, shifted):
    return f"{'B' if shifted else 'A'}-{seed}"


def message(key, truth, scope="full", origin="geometry"):
    # The complete supervision packet is JSON, never model weights or hidden activations.
    return dict(schema="pcb.tab.v1", key=key, scope=scope, source=origin,
                targets=[dict(center=list(x["center"]),angle=x.get("angle",0.)) for x in truth])


def targets(packet, h=SIZE, w=SIZE):
    if packet["schema"]!="pcb.tab.v1" or packet["scope"] not in ("full","partial"):
        raise ValueError("unverified, unknown or unlabelled case")
    if packet["source"] not in ("geometry","BridgeLab.reference"):
        raise ValueError("student outputs cannot be teacher labels")
    y,x = np.mgrid[:h:STEP,:w:STEP]
    target = np.zeros((4,*x.shape),np.float32)
    for ref in packet["targets"]:
        i,j = ref["center"]
        a = math.radians(2*ref["angle"])
        if not (0<=i<w and 0<=j<h and math.isfinite(a)):
            raise ValueError("invalid centre or angle")
        blob = np.exp(-((x-i)**2+(y-j)**2)/(2*3.65**2)).astype(np.float32)
        stronger = blob>target[0]
        target[0,stronger] = blob[stronger]
        target[1,stronger] = math.cos(a)
        target[2,stronger] = math.sin(a)
    target[3] = 1 if packet["scope"]=="full" else (target[0]>=.32)
    return target


def photo(folder: Path):
    path = next(folder.glob("top.*"))
    pixels = cv2.imdecode(np.fromfile(path,dtype=np.uint8),cv2.IMREAD_COLOR|cv2.IMREAD_IGNORE_ORIENTATION)
    if pixels is None:
        raise ValueError(path)
    return pixels


def key_for(folder: Path):
    for name,scope in (("truth.json","full"),("partial.json","partial")):
        if (folder/name).is_file():
            refs = json.loads((folder/name).read_text(encoding="utf-8-sig"))["tabs"]
            return message(folder.name,refs,scope,"BridgeLab.reference")
    raise ValueError(f"{folder} has no reference labels")


def match(pred, truth, radius=12):
    """Maximum cardinality one-to-one centre match, with a deterministic distance order."""
    pairs = {}
    def assign(i, seen):
        ds = [math.dist(truth[i]["center"],p["center"]) for p in pred]
        for j in sorted(range(len(pred)),key=ds.__getitem__):
            if j in seen or ds[j]>radius:
                continue
            seen.add(j)
            if j not in pairs or assign(pairs[j],seen):
                pairs[j]=i
                return True
        return False
    for i in range(len(truth)):
        assign(i,set())
    return [dict(pred=j,ref=i,dx=round(math.dist(pred[j]["center"],truth[i]["center"]),3),
                 da=round(abs((pred[j]["angle"]-truth[i].get("angle",0)+90)%180-90),2))
            for j,i in sorted(pairs.items())]
