"""Supplementary region-pair hypotheses for narrow gaps between wide bright cutouts.

These can be windows inside one PCB. Report them separately from measured slot ends.
All outputs are uncertain, with no route permission.
"""
from collections import defaultdict
import math

import cv2 as cv
import numpy as np


def _gap_runs(regions, board, areas):
    """Tracks of approximately stationary gap ends along consecutive scan lines."""
    h, w = regions.shape
    changes = regions > 0
    starts = np.flatnonzero((~changes[:, :-1] & changes[:, 1:]).ravel())
    stops = np.flatnonzero((changes[:, :-1] & ~changes[:, 1:]).ravel())
    if not starts.size or not stops.size:
        return
    k = np.searchsorted(starts, stops)
    k = k[k < len(starts)]
    a = stops[:len(k)]
    b = starts[k]
    rows, x = np.divmod(a, w-1)
    row2, z = np.divmod(b, w-1)
    x = x+1
    z = z+1
    side = max(5, int(min(h,w)*.019))
    idx = np.flatnonzero((rows==row2) & (z-x>=2) & (z-x<=.34*min(h,w)) & (x>=side) & (z<=w-side))
    lines = defaultdict(list)
    for i in idx:
        r,l,u = int(rows[i]),int(x[i]),int(z[i])
        first, second = regions[r,l-1],regions[r,u]
        if first==second or regions[r,l-side]!=first or regions[r,u+side-1]!=second:
            continue
        group = lines[int(first),int(second)]
        if not group or group[-1][-1][0] != r-1 or abs((l+u)-sum(group[-1][-1][1:])) > max(7, .42*(u-l)):
            group.append([])
        group[-1].append((r,l,u))
    for (left,right),tracks in lines.items():
        a0,a1=sorted([areas[left],areas[right]])
        if a0 < .005*min(h,w)**2 or a0 < .33*a1:continue
        for track in tracks:
            if len(track)<4:
                continue
            values = np.array(track)
            spans = values[:,2]-values[:,1]
            gap = float(np.min(spans))
            if gap<2 or gap>min(w,h)*.26:
                continue
            close = spans<=gap+max(.30*gap,2.25)
            groups = np.split(values[close],np.where(np.diff(values[close,0])>1)[0]+1)
            for g in groups:
                thick=len(g)
                if not (3<=thick<=.15*min(w,h) and .29*thick<=gap<=5.8*thick):
                    continue
                y=(g[0,0]+g[-1,0])/2
                l,r=np.median(g[:,1:],axis=0)
                if np.std(g[:,1]+g[:,2])>max(2,.32*thick):continue
                # There should be board material on both sides of the opening.
                x=(l+r-1)/2
                ext=round(.82*thick)
                lo,hi=int(l)-ext,int(r)+ext
                if lo<0 or hi>w or y-thick<0 or y+thick>=h:continue
                def support(x1,x2,cy,dy):
                    return float(np.mean(board[max(0,int(cy-dy)):min(h,int(cy+dy)+1),max(0,int(x1)):min(w,int(x2))]))
                band=[support(lo,hi,y+sign*.92*thick,.2*thick) for sign in (-1,1)]
                core=support(l,r,y,.36*thick)
                flanks=[support(lo,l,y,.29*thick),support(r,hi,y,.29*thick)]
                # At low sampling, two holes and a solder pad can occupy almost
                # every pixel of a real neck. Retain only for array cross-check.
                if (thick<=7 and gap<=2*thick and max(band)>.44 and core>.16 and
                        max(flanks)<.22 and (thick<4 or min(band)<.36 or core<.67)):
                    yield (x,y,float(r-l),thick,.28)
                    continue
                if thick<4 or min(band)<.36 or max(band)<.59 or core<.67 or max(flanks)>.085:continue
                if support(x-.35*gap,x+.35*gap,y,.29*thick)<.45:continue
                quality=.32+.08*(sum(band)-sum(flanks))+.05*core
                yield (x,y,float(r-l),thick,quality)


def _long_arms(mask, ref, limit):
    """Look for continuations of long, thin bright channels at arbitrary angles.

    A flared branch at one end can pull the fitted axis sideways. Only fit the
    middle part, then measure near the actual tips on the original exposure.
    """
    ends=[]
    h,w=mask.shape
    contours,_=cv.findContours(mask,cv.RETR_EXTERNAL,cv.CHAIN_APPROX_NONE)
    for contour in contours:
        (x,y),sides,theta=cv.minAreaRect(contour)
        span=max(sides)
        if span<max(40,.07*min(h,w)) or span<2.6*min(sides):
            continue
        width=cv.contourArea(contour)/span
        if width<4 or width*7>span:continue
        theta=math.radians(theta+(90 if sides[1]>sides[0] else 0))
        direction=np.array([math.cos(theta),math.sin(theta)])
        xy=contour[:,0].astype(float)
        central=xy[np.abs((xy-[x,y])@direction)<.30*span]
        if len(central)<12:continue
        origin=np.mean(central,axis=0)
        axis=np.linalg.eigh(np.cov(central.T))[1][:,-1]
        perp=np.array([-axis[1],axis[0]])
        lateral=(central-origin)@perp
        slot=float(np.percentile(lateral,90)-np.percentile(lateral,10))
        if not (.38*width<slot<1.6*width):continue
        for u in (axis,-axis):
            loc=(xy-origin)@u
            end=xy[loc>loc.max()-.43*slot]
            if not len(end) or np.ptp(end@perp)>1.4*slot:continue
            tip=np.median(end,axis=0)
            if abs((tip-origin)@perp)>.48*slot:continue
            ends.append((tip,u,slot))
    low=ref.min(axis=2)
    for i,(a,u,wa) in enumerate(ends):
        for b,v,wb in ends[i+1:]:
            slot=(wa+wb)*.5
            if abs(wa-wb)>.38*slot or u@v>-.97:continue
            d=np.linalg.norm(b-a)
            if d<.45*slot or d>(limit or 5*slot):continue
            axis=(b-a)/d
            if min(axis@u,-axis@v)<.94:continue
            tangent=(u-v)/np.linalg.norm(u-v)
            if abs((b-a)@np.array([-tangent[1],tangent[0]]))>.49*slot:continue
            # Revisit the reflected-light transition, including pixels eroded
            # by opening extraction. Ignore small holes inside the bridge.
            def lip(start,unit):
                t=np.arange(-.65*slot,.84*d,.5)
                p=np.rint(start+unit*t[:,None]).astype(int)
                x,y=p.T
                if min(x)<0 or min(y)<0 or max(x)>=w or max(y)>=h:return start
                z=low[y,x].astype(float)
                dark=z<max(78,.58*np.median(z[:max(3,int(.5*slot))]))
                stable=np.where(np.convolve(dark.astype(int),[1,1,1],"valid")==3)[0]
                return start+unit*t[stable[0]] if len(stable) else start
            aa,bb=lip(a,u),lip(b,v)
            gap=float((bb-aa)@tangent)
            if gap<.29*slot or gap>(limit or 4.5*slot):continue
            if tangent[0]<0:tangent=-tangent
            center=(aa+bb)*.5
            arm=tangent*(gap+slot)*.5
            p,q=center-arm,center+arm
            if any(np.any(pt<0) or np.any(pt>[w-1,h-1]) for pt in (p,q)):continue
            yield p,q,slot


def suggest(image, existing, openings, limit=0):
    if openings is None:return []
    h,w=image.shape[:2]
    # Bound work on full-sheet photographs, map centers back to the original grid.
    ratio=min(1.,1750/max(h,w))
    ref=cv.resize(image,None,fx=ratio,fy=ratio,interpolation=cv.INTER_AREA) if ratio<1 else image
    channels=cv.split(ref)
    lo=cv.min(channels[0],cv.min(channels[1],channels[2]))
    hi=cv.max(channels[0],cv.max(channels[1],channels[2]))
    # Neutral, light through-openings. Do not infer height from this mask.
    light=cv.resize(openings, (ref.shape[1],ref.shape[0]),interpolation=cv.INTER_NEAREST)
    n,ids,stats,_=cv.connectedComponentsWithStats(cv.morphologyEx(light,cv.MORPH_OPEN,
        cv.getStructuringElement(cv.MORPH_ELLIPSE,(3,3))))
    keep=(stats[:,4]>=max(220,.003*min(ids.shape)**2)) & (stats[:,2]>=10) & (stats[:,3]>=10)
    keep[0]=False
    broad=(stats[:,4] >= .13*np.maximum(stats[:,2],stats[:,3]).astype(float)**2)
    groups=ids*(keep & broad)[ids]
    pigment=(light==0)&(hi-lo>=25)
    hits=[]
    for p,q,slot in _long_arms(light,ref,limit*ratio):
        hits.append(dict(p=((p+.5)/ratio-.5).tolist(),q=((q+.5)/ratio-.5).tolist(),
                    width=slot/ratio,type="uncertain",score=.53,method="opening",
                    reasons=["两段长亮槽在局部主轴方向相向，按原图亮度变化估计断口",
                             "分叉或透视可能使槽端偏移，未核实圆头，需复拍，不生成刀心"]))
    for vertical in (False,True):
        tracks=list(_gap_runs(groups.T if vertical else groups,pigment.T if vertical else pigment, stats[:,4]))
        for x,y,gap,thick,score in tracks:
            repeated=score<=.28
            if repeated:
                peers=sorted(px for px,py,pg,pt,_ in tracks if abs(py-y)<max(3,.85*thick)
                             and .5<=gap/pg<=2 and .5<=thick/pt<=2)
                within=False
                for a,b,c in zip(peers,peers[1:],peers[2:]):
                    if (x in (a,b,c) and 2*thick < min(b-a,c-b) and
                            max(b-a,c-b)<40*thick and .78<(b-a)/(c-b)<1.27):
                        within=True
                        break
                if not within:continue
            if limit and gap>limit*ratio:continue
            if vertical:x,y=y,x
            cx,cy=(x+.5)/ratio-.5,(y+.5)/ratio-.5
            half=(gap+thick)*.5/ratio
            dx,dy=(0.,half) if vertical else (half,0.)
            if cx-dx<0 or cy-dy<0 or cx+dx>w-1 or cy+dy>h-1:continue
            hits.append(dict(p=[float(cx-dx),float(cy-dy)],q=[float(cx+dx),float(cy+dy)],
                width=float(thick/ratio),type="uncertain",score=round(float(score),3),
                method="opening",reasons=["同排多个窄颈近似等距，但局部采样不足，需放大复查" if repeated
                else "相邻大亮开口之间有连续板色窄颈，需确认是否为板内开窗",
                "沿水平或垂直截面估计跨度，未核实槽宽、圆头或保留侧，不生成刀心"]))
    selected=[]
    for item in sorted(hits,key=lambda c:-c["score"]):
        def center(c):return [(a+b)/2 for a,b in zip(c["p"],c["q"])]
        if all(math.dist(center(item),center(c))>max(5,.8*max(c["width"],item["width"])) for c in existing+selected):
            selected.append(item)
        if len(selected)==120:break
    return selected


def _chords(mask, board):
    """Pairs of collinear, long through-opening chords enclosing a short interruption."""
    h,w = mask.shape
    a = np.flatnonzero((mask[:,:-1] & ~mask[:,1:]).ravel())
    b = np.flatnonzero((~mask[:,:-1] & mask[:,1:]).ravel())
    if not len(a) or not len(b):return
    k = np.searchsorted(b,a)
    k = k[k<len(b)]
    a = a[:len(k)]
    y,x = np.divmod(a,w-1)
    row,r = np.divmod(b[k],w-1)
    x,r=x+1,r+1
    g=r-x
    idx=np.flatnonzero((row==y)&(g>=3)&(g<min(h,w)*.09)&(x>=g+2)&(r+g+2<w))
    gaps=np.zeros(mask.shape,np.uint8)
    for i in idx:
        v,l,u,span=map(int,(y[i],x[i],r[i],g[i]))
        if not mask[v,l-span-2:l].all() or not mask[v,u:u+span+2].all():continue
        gaps[v,l:u]=255
    n,labels,stats,_=cv.connectedComponentsWithStats(gaps)
    for j in range(1,n):
        x,y,gap,t,area=map(int,stats[j])
        if t<3 or not (.42*t<gap<4.8*t) or area<.63*t*gap:continue
        mid=x+gap*.5
        cx,cy=mid-.5,y+(t-1)*.5
        # Measure both channel widths on either side of the interruption.
        widths=[]
        valid=True
        for sign in (-1,1):
            col=int(mid+sign*gap)
            if col<0 or col>=w or not mask[round(cy),col]:
                valid=False
                break
            upper=lower=round(cy)
            while upper>0 and mask[upper-1,col]:upper-=1
            while lower<h-1 and mask[lower+1,col]:lower+=1
            width=lower-upper+1
            if abs((lower+upper)/2-cy)>.46*t or not (.64*t<=width<=1.9*t):
                valid=False
                break
            widths.append(width)
        if not valid or max(widths)>1.6*min(widths):continue
        slot=sum(widths)*.5
        if not .52*slot<=gap<=4.5*slot:continue
        if y<slot or y+t+slot>h:continue
        core=board[y:y+t,x:x+gap].mean()
        if core<.42:continue
        # Reject L-shaped channels bending away from each other at the tips.
        shoulders = slice(max(0,int(cx-gap*.5-slot*.5)),int(cx+gap*.5+slot*.5)+1)
        plane = [round(cy+s*slot*1.18) for s in (-1,1)]
        if min(plane)<0 or max(plane)>=h:continue
        if max(mask[row,shoulders].mean() for row in plane)>.09:continue
        if max(board[row,shoulders].mean() for row in plane)<.55:continue
        span=float(np.median((labels[y:y+t,x:x+gap]==j).sum(1)))
        yield cx,cy,span,slot


def channel_array(image, existing, limit=0, sensitivity=0):
    """Secondary test for repeated collinear gaps against a tinted bright background."""
    h,w=image.shape[:2]
    ratio=min(1.,1750/max(h,w))
    ref=cv.resize(image,None,fx=ratio,fy=ratio,interpolation=cv.INTER_AREA) if ratio<1 else image
    low=ref.min(axis=2)
    val,_=cv.threshold(low,0,255,cv.THRESH_OTSU)
    val=max(15,val-.45*sensitivity)
    raw=cv.compare(low,val,cv.CMP_GT)
    raw=cv.morphologyEx(raw,cv.MORPH_OPEN,cv.getStructuringElement(cv.MORPH_ELLIPSE,(3,3)))
    _,ids,stats,_=cv.connectedComponentsWithStats(raw)
    short=min(low.shape)
    keep=(stats[:,4]>max(120,.0007*short**2)) & (stats[:,2:4].max(axis=1)>.085*short)
    keep[0]=False
    mask=keep[ids]
    if mask.mean()<.035 or mask.mean()>.76 or low[mask].mean()-low[~mask].mean()<70:
        return [],None
    board=(low<=val)&(ref.max(axis=2)-low>16)
    hits=[]
    for vertical in (False,True):
        group=list(_chords(mask.T if vertical else mask,board.T if vertical else board))
        for x,y,gap,slot in group:
            if limit and gap>limit*ratio:continue
            if sum(.67<=gap/g<=1.5 and .67<=slot/s<=1.5 for _,_,g,s in group)<3:continue
            if vertical:x,y=y,x
            cx,cy=(x+.5)/ratio-.5,(y+.5)/ratio-.5
            half=(gap+slot)*.5/ratio
            dx,dy=(0.,half) if vertical else (half,0.)
            if cx-dx<0 or cy-dy<0 or cx+dx>w-1 or cy+dy>h-1:continue
            if any(math.dist([cx,cy],[(a+b)/2 for a,b in zip(c["p"],c["q"])]) <=
                   max(5,.8*max(c["width"],slot/ratio)) for c in existing+hits):continue
            hits.append(dict(p=[cx-dx,cy-dy],q=[cx+dx,cy+dy],width=slot/ratio,
                type="uncertain",score=.46,method="opening",
                reasons=["多处近似等宽的亮通道被板色区域截断，需核对阴影及同色支撑",
                         "按亮暗截面估计位置，未确认圆头及孔型，不生成刀心"]))
            if len(hits)>=120:break
        if len(hits)>=120:break
    if not hits:return [],None
    return hits,cv.resize(mask.astype(np.uint8)*255,(w,h),interpolation=cv.INTER_NEAREST)
