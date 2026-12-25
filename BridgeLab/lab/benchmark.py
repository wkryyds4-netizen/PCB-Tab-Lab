"""Run the shipped cases from pixels. Read all annotations only after processing."""
from pathlib import Path
import argparse
import csv
import json
import math
import sys

ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'worker'))
from analyze import analyze


def evaluate(candidates, references, radius=12):
    dist=[[math.dist(t['center'], c['center']) for c in candidates] for t in references]
    choices=[sorted([i for i,x in enumerate(row) if x<=radius],key=lambda i: row[i]) for row in dist]
    paired={}
    def augment(i,visited):
        for j in choices[i]:
            if j in visited:continue
            visited.add(j)
            if j not in paired or augment(paired[j],visited):
                paired[j]=i
                return True
        return False
    for i in range(len(references)):augment(i,set())
    return [{'id':candidates[j]['id'],'ref':i+1,'errorPx':round(dist[i][j],3),
             'detectedKind':candidates[j]['kind'],'trueKind':references[i].get('kind'),
             'angleError':round(abs((candidates[j]['angle']-references[i]['angle']+90)%180-90),2)
                           if 'angle' in references[i] else None} for j,i in paired.items()]


def entries(root):
    for d in sorted((root/'samples').glob('[0-9]*')):
        for mode in ('top','back','multi'):
            if mode=='multi' and not (d/'left.png').is_file():continue
            job=dict(mode=mode,image=str(d/('back.png' if mode=='back' else 'top.png')),scale=.1,tool=1.6)
            if mode=='multi':
                job['lights']={k:str(d/(v+'.png')) for k,v in zip(('left','right','top','bottom'),('left','right','up','down'))}
            yield d,job
    for d in sorted((root/'real').glob('R[0-9]*')):
        image=next(d.glob('top.*'),None)
        if image is not None:yield d,dict(mode='top',image=str(image),scale=0,tool=1.6)


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('output',type=Path)
    args=parser.parse_args()
    args.output.mkdir(exist_ok=True,parents=True)
    out=[]
    for folder,job in entries(ROOT):
        r=analyze(job)
        # Separately record which additional detections come from wide openings.
        c=r['candidates']
        path=folder/'truth.json'
        if not path.exists():path=folder/'partial.json'
        known=path.exists()
        scope='full' if path.name=='truth.json' else 'partial' if known else 'none'
        ref=json.loads(path.read_text(encoding='utf-8-sig'))['tabs'] if known else []
        pairs=evaluate(c,ref)
        idx={m['id'] for m in pairs}
        strict=evaluate([x for x in c if x['kind']!='uncertain'],ref)
        row={'case':folder.name,'mode':job['mode'],'scope':scope,'references':len(ref) if known else None,
             'all_proposals':len(c),'matched_12px':len(pairs) if known else None,
             'matched_not_uncertain':len(strict) if known else None,
             'uncertain_total':sum(x['kind']=='uncertain' for x in c),
             'extra_proposals':len(c)-len(pairs) if scope=='full' else None,
             'type_matches':sum(p['detectedKind']==p['trueKind'] for p in pairs) if known else None,
             'matched_with_any_path':sum(x['id'] in idx and bool(x['paths']) for x in c) if known else None,
             'hypotheses':sum(len(x['paths']) for x in c),
             'unmatched_ends':len(r['unmatched']),
             'max_center_error_px':max((p['errorPx'] for p in pairs),default=None)}
        out.append(row)
        print(' / '.join(str(v) if v is not None else '-' for v in row.values()))
        (args.output/(folder.name+'-'+job['mode']+'.json')).write_text(json.dumps(
            dict(row=row,pairs=pairs,analysis=r),indent=2,allow_nan=False,ensure_ascii=False),encoding='utf8')
        assert job['scale'] or not row['hypotheses']
        assert not any(x['paths'] for x in c if x['kind']=='uncertain')
    with (args.output/'summary.csv').open('w',encoding='utf-8-sig',newline='') as f:
        writer=csv.DictWriter(f,fieldnames=out[0].keys())
        writer.writeheader()
        writer.writerows(out)

if __name__=='__main__':main()
