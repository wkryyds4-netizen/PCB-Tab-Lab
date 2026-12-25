"""Two independent sources of pixel candidates. No machine or design interface."""
import sys,math,hashlib,json,time
from pathlib import Path
import numpy as np,cv2
HOME=Path(__file__).resolve().parent
LAB=HOME.parent/'BridgeLab'/'worker'
sys.path.insert(0,str(LAB))
def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def digest(im):
    return hashlib.sha256(im.tobytes()).hexdigest()
from imaging import segment
from geometry import detect
from openings import suggest,channel_array
cv2.setNumThreads(1)
SURVEY=['imaging.py','geometry.py','openings.py']
def dependencies():
    return {f:sha(LAB/f) for f in SURVEY}
def baseline(im):
    layers=segment(im,None,mode='top',sensitivity=0)
    slots=detect(layers['slots'],layers['unknown'],max_gap_px=0)
    p=slots['candidates']
    if 'openings' in layers:
        q=suggest(im,p,layers['openings'],0.)
    else:
        q,mask=channel_array(im,p,0.,0)
        if mask is not None:layers['openings']=mask
    out=[]
    for r in p+q:
        x,y=r['p'];a,b=r['q']
        out.append(dict(center=[(x+a)/2,(y+b)/2],angle=math.degrees(math.atan2(b-y,a-x))%180,
                     **({'method':'slot'}|r)))
    return dict(points=sorted(out,key=lambda z:-z['score']),unmatched=slots['unmatched'],
                warnings=layers['warnings']+slots['warnings']),layers
