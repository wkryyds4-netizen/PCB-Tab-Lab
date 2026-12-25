"""Rank a single image from frozen student and BridgeLab evidence. No panel ID or answers."""
import math
from evidence07 import diff

def dist(p,q):
    return math.dist(p['center'],q['center'])

def align(p,q):
    broad=q['kind']=='broad'
    return (dist(p,q)<=max(6.,min(10.,.65*q['width']+3)) and diff(p['angle'],q['angle'])<=(40. if broad else 24.))

def clean(points,r=9.0):
    out=[]
    for p in sorted(points,key=lambda z:-z['rank']):
        if all(dist(p,q)>r for q in out):out.append(p)
    return out

def segment(q):
    plain='method' in q
    kind=q['method'] if plain else q['kind']
    w=q['width']
    span=math.dist(q['p'],q['q'])
    qual=.70+.27*q['score'] if plain else q['quality']
    return dict(center=q['center'],angle=q['angle'],width=w,span=round(span,3),
                kind=kind,p=q['p'],q=q['q'],quality=round(qual,5),plain=plain)

def repeats(p,peers):
    # The same location seen on two masks is only one observation.
    return sum(dist(p,r)>max(14.,p['width']*2.) and
               abs((p['angle']-r['angle']+45)%90-45)<=13 and
               .70<r['width']/p['width']<1.43 and .70<r['span']/p['span']<1.43
               for r in peers)

def geo(rec,extended):
    shapes=[segment(p) for i,p in enumerate(rec['plain']+(rec['extra'] if extended else []))
            if not extended or i not in rec['void']]
    for q in shapes:
        q['rank']=q['quality']+.035*q['plain']+.03*(q['kind']=='light')
    unique=clean([p for p in shapes if p['quality']>=.70])
    for q in shapes:
        peers=repeats(q,unique)
        # Wide gaps have a lower continuity score; require multiple repetitions.
        repeated=peers>=3 and q['quality']>=(.72 if q['span']>6*q['width'] else .82)
        q['peers']=peers
        q['strong']=bool(repeated and (q['plain'] or q['kind']=='light'))
        q['rank']=round(.20+.27*q['quality']+.04*q['plain']+.012*min(4,peers)+.33*q['strong'],6)
    return shapes

def merge(student,shapes):
    # Independent repeated gaps are useful when the student has no matching centres.
    # On boards with good anchors, require a similar span before promoting a new one.
    anchors=clean([q for q in shapes if q['kind']!='broad' and q['quality']>=.74 and
                   any(p['score']>=.64 and align(p,q) for p in student)])
    anchored=len(anchors)>=3
    def suitable(q):
        return q['strong'] and (not anchored or repeats(q,anchors)>=2)
    fallback=sum(p['score']>=.70 for p in student)>2*max(len(anchors),len(clean([q for q in shapes if suitable(q)])))
    out=[]
    for i,p in enumerate(student):
        options=[q for q in shapes if q['quality']>=.7 and align(p,q)]
        q=max(options,key=lambda z:z['rank']-.012*dist(z,p)) if options else None
        score=p['score']
        if q:
            bonus=.12+.29*q['quality']+.012*min(4,q['peers'])-.012*dist(p,q)
            if q['kind']=='broad':bonus*=.22 if anchored else .8
            if q['peers']==0 and p['score']<.56:bonus*=.35
            score+=bonus
            # Interpolate with the measured centre, retaining the original student estimate.
            xy=[round(.4*x+.6*y,3) for x,y in zip(p['center'],q['center'])]
            priority=suitable(q) or (q['quality']>=.74 and (p['score']>=.55 or q['peers']>=2 or q['plain']))
            if anchored and q['kind']=='broad':priority=p['score']>=.70
            if anchored and p['score']<.64 and repeats(q,anchors)<2:priority=False
        else:
            xy=p['center']
            priority=bool(fallback and score>=.73 and sum(r['score']>=.70 and diff(p['angle'],r['angle'])<=12.
                          and dist(p,r)>15. for r in student)>=5)
        out.append(dict(center=xy,angle=q['angle'] if q else p['angle'],rank=round(score,6),
                        source='both' if q else 'student',sid=i,geom=q,priority=priority))
    for q in shapes:
        promote=suitable(q)
        rank=q['rank'] if promote else min(q['rank'],.52)
        out.append(dict(center=q['center'],angle=q['angle'],rank=rank,source='geometry',
                        geom=q,sid=None,priority=promote))
    return clean(out)

def combine(rec,student):
    plain=geo(rec,False)
    all_shapes=geo(rec,True)
    joint=merge(student,all_shapes)
    return dict(student=student,bridge=rec['plain'],intersection=[p for p in student if any(align(p,q) for q in plain)],
                basic=merge(student,plain),geometry=clean(all_shapes),joint=joint,
                priority=[p for p in joint if p['priority']])
