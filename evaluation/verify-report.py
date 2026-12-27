"""Check dn2cpp --measure tables against the associated compiler census."""
import csv
import sys
from pathlib import Path

def validate(folder):
    p=Path(folder)
    def table(stem):
        with (p/('s0-'+stem+'.tsv')).open(encoding='utf-8-sig') as stream:
            rows=list(csv.DictReader(stream, delimiter='\t', quoting=csv.QUOTE_NONE))
        assert all(None not in r and None not in r.values() for r in rows),stem
        return rows
    counts=dict(line.split('\t') for line in (p/'s0-measure.tsv').read_text(encoding='utf-8-sig').splitlines())
    modules=table("assemblies")
    bodies=table("bodies")
    types=table("runtime-types")
    routes=table("boundaries")
    assert counts['runStatus']=='completed',counts['runStatus']
    assert len(bodies)==int(counts['successfulBodyCount'])
    assembly_names={m['assembly'] for m in modules}
    assert all(m['version'] and len(m['mvid'])==36 for m in modules)
    assert all(m['assembly'] in assembly_names and m['symbol'] for m in bodies)
    assert all(m['assembly'] in assembly_names and m['runtimeType'] for m in types)
    assert all(m['callerAssembly'] in assembly_names and m['callerSymbol'] for m in routes)
    for stem, rows in [('boundaries',routes),('runtime-types',types)]:
        assert len(set(tuple(r.values()) for r in rows))==len(rows),stem
    unique={(r['kind'],r['owner'],r['member']) for r in routes}
    print(p.name, len(modules),'modules,',len(bodies),'bodies,',len(unique),'unique boundaries,',
          sum(k.startswith('bounded') for k,_,_ in unique),'bounded members,',counts['recordedGapCount'],'observed gaps')

if __name__=='__main__':
    if len(sys.argv)==1:
        raise SystemExit('Pass one or more --measure output directories.')
    for folder in sys.argv[1:]:
        validate(folder)
