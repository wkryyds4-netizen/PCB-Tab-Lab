"""Use the same BridgeLab geometry on a mask derived from the dominant solder mask hue."""
from evidence07 import *

def material(im):
    # Separate predominant solder-mask colour from achromatic or differently coloured cutouts.
    h,s,v=cv2.split(cv2.cvtColor(im,cv2.COLOR_BGR2HSV))
    ok=(s>=90)&(v>=65)
    if ok.mean()<.10:return
    hist=np.bincount(h[ok],minlength=180)
    peak=sum(np.roll(hist,n) for n in range(-10,11)).argmax()
    delta=abs((h.astype(int)-peak+90)%180-90)
    if (ok&(delta<=18)).mean()<.085:return
    raw=np.uint8((delta>24)|(s<65)|(v<29))*255
    n=max(3,int(min(im.shape[:2])*.005))|1
    cleaned=cv2.morphologyEx(raw,cv2.MORPH_OPEN,cv2.getStructuringElement(cv2.MORPH_ELLIPSE,(n,n)))
    return isolate(cleaned)

def colour(im):
    plane=material(im)
    return [] if plane is None else propose(plane,'colour')

def evidence(im):
    rec,_=raw_entry(im)
    rec['extra']+=colour(im)
    return rec
