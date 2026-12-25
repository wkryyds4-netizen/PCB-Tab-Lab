"""Reuse the side-by-side viewer for one unlabelled photo."""
import json, os
from pathlib import Path
from urllib.parse import quote
HOME=Path(__file__).resolve().parent
TOP=['student','bridge','intersection','basic','geometry','joint']

def lists(v):
    out={k:v[k][:12] for k in TOP}
    for t,c in [('cut40',.4),('cut70',.7)]:
        out[t]=[p for p in v['student'] if p['score']>=c]
    out['same_count']=v['student'][:len(v['priority'])]
    out['priority']=v['priority']
    return out

def link(p,folder):
    try:return quote(os.path.relpath(p,folder).replace('\\','/'),safe='./')
    except ValueError:return Path(p).resolve().as_uri()
def pack(row):
    picked=lists(row)
    picked.update(pool=row['joint'],raw=row['student'],plain=row['bridge'])
    result={}
    for m,pts in picked.items():
        points=[]
        for i,p in enumerate(pts):
            geom=p.get('geom',p if 'p' in p else None)
            who='both' if m=='intersection' else p.get('source','geometry' if geom else 'student')
            sid=p.get('sid')
            st=row['student'][sid] if sid is not None else p if who=='student' else None
            ss=round(st['score'],3) if st else None
            how=geom.get('kind',geom.get('method')) if geom else None
            seg=[*geom['p'],*geom['q']] if geom else []
            points.append([*p['center'],who,-1,-1,ss,how,seg,p.get('priority',False)])
        result[m]=dict(h=None,q=None,p=points)
    return result
def page(data):
    js=json.dumps(data,ensure_ascii=False,allow_nan=False,separators=(',',':')).replace('<','\\u003c')
    return (HOME/'template07.html').read_text(encoding='utf8').replace('/*PAYLOAD*/',js)
