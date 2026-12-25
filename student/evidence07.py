"""BridgeLab narrow-channel evidence on alternate contrast masks, with relaxed curved and wide gap proposals."""
from bridge07 import *
from geometry import _skeleton,_trace,_measure
from scipy.spatial import cKDTree

def diff(a,b):
    return abs((a-b+90)%180-90)
def masks(im,ly):
    h,w=im.shape[:2]
    gray=cv2.cvtColor(im,cv2.COLOR_BGR2GRAY)
    b,g,r=cv2.split(im)
    low=cv2.min(b,cv2.min(g,r))
    high=cv2.max(b,cv2.max(g,r))
    t,_=cv2.threshold(low,0,255,cv2.THRESH_OTSU)
    u,_=cv2.threshold(gray,0,255,cv2.THRESH_OTSU)
    yield 'native',ly['slots']
    if 'openings' in ly:yield 'opening',ly['openings']
    yield 'light',np.uint8((low>=np.clip(t+13,105,196)) & (high-low<=92))*255
    yield 'shadow',np.uint8((gray<=np.clip(.56*u,25,73)) & (high-low<65))*255
def isolate(raw):
    # Suppress large flat areas without discarding channels that reach the edge.
    h,w=raw.shape
    n=max(13,int(min(w,h)*.041))|1
    mask=cv2.subtract(raw,cv2.morphologyEx(raw,cv2.MORPH_OPEN,np.ones((n,n),np.uint8)))
    if min(w,h)>480:mask=cv2.medianBlur(mask,3)
    _,ids,stats,_=cv2.connectedComponentsWithStats(mask)
    a=stats[:,4]
    m=stats[:,2:4].max(axis=1)
    keep=(m>=max(15,.036*min(h,w)))&(a>=max(36,min(h,w)*.08))&(a<=.34*raw.size)
    keep[0]=False
    return (np.uint8(keep)*255)[ids]
def tips(imask):
    # Reuse the actual thinning, tip tracing and cross-sectional estimates of BridgeLab.
    s,idx,codes,dist,_=_skeleton(np.uint8(imask>0),[])
    out=[]
    for y,x in idx.tolist():
        tr=_trace(x,y,codes,dist)
        if tr is None:continue
        m=_measure(imask,*tr)
        if m is not None:
            p,a,w=m.center,m.outward,m.width
        else:p,a,w=tr
        if w<2.5:continue
        n=np.array([-a[1],a[0]])
        pts=np.array([p-t*w*a+f*w*n for t in [1.,1.6,2.2,2.8,3.4,4.] for f in [0,-.45,.45,-1,1]])
        i,j=np.rint(pts).astype(int).T
        good=(i>=0)&(i<imask.shape[1])&(j>=0)&(j<imask.shape[0])
        v=np.zeros(len(i),float)
        v[good]=imask[j[good],i[good]]>0
        v=v.reshape(-1,5)
        length=float(v[:,:3].max(1).mean())
        side=float(v[:,3:].mean())
        out.append((p,a,w,length,side))
    return out
def propose(mask,kind):
    pts=tips(mask)
    if len(pts)<2:return []
    xy=np.array([p[0] for p in pts])
    tree=cKDTree(xy)
    proposals=[]
    for i,(a,u,w,l,side) in enumerate(pts):
        for j in sorted(tree.query_ball_point(a,min(20*w,.22*min(mask.shape)))):
            if i>=j:continue
            b,v,h,m,other=pts[j]
            width=(h+w)*.5
            size_err=abs(h-w)/width
            if size_err>.55:continue
            dx,dy=b-a
            d=math.hypot(dx,dy)
            if not 1.17*width<=d<=17*width:continue
            ax=(b-a)/d
            alignment=min(float(ax@u),float(-ax@v))
            long=d>6*width
            if alignment<(.955 if long else .82):continue
            if long and min(l,m)<.48:continue
            z=np.rint(a+np.linspace(.15,.85,15)[:,None]*(b-a)).astype(int)
            free=float(np.mean(mask[z[:,1],z[:,0]]>0))
            if free>.59:continue
            if d>=2.4*width and free>.34:continue
            quality=.32+.23*min(l,m)+.12*max(l,m)+.17*(1-size_err)+.16*(1-2.5*(1-alignment))
            quality-=.12*(side+other)+.12*free
            if long:quality-=.14
            proposals.append((i,j,dict(center=((a+b)*.5).round(3).tolist(),angle=round(math.degrees(math.atan2(dy,dx))%180,3),
                      p=a.round(2).tolist(),q=b.round(2).tolist(),kind=kind,width=round(float(width),3),
                      quality=round(float(quality),5),ratio=round(d/width-1,3),long=bool(long))))
    used=set();ans=[]
    for i,j,c in sorted(proposals,key=lambda z:-z[2]['quality']):
        if i in used or j in used:continue
        used.update([i,j]);ans.append(c)
    return ans

def collect(im,ly):
    layers={}
    out=[]
    for kind,mask in masks(im,ly):
        plane=isolate(mask)
        if cv2.countNonZero(plane)==0:continue
        layers[kind]=plane
        out.extend(propose(plane,kind))
    return out,layers
def raw_entry(im):
    b,ly=baseline(im)
    other,m=collect(im,ly)
    return dict(plain=b['points'],warnings=b['warnings'],extra=other,pixels=digest(im),shape=list(im.shape[:2])),m
