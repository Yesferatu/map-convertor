"""Translate creator choices into a per-run file and verify the Unity setup receipt."""
import json
import re
from pathlib import Path

OPTIONS = Path(__file__).resolve().parents[2]/'Setup options.json'
SWITCHES = ('portalMarkers','flameParticles','pickupTestStation','buildPickupPrefabs')
STEPS = ('Sky','Spawn','Pickups','Inventory','HUD','Portals','Flames','Station','Prefabs','Scene')


def configure(logs, source=None):
    path=source or OPTIONS
    values=json.loads(path.read_text(encoding='utf-8-sig'))
    if not isinstance(values,dict) or set(values)!=set(SWITCHES+('playerStart',)):
        raise ValueError('Unexpected or missing fields in '+str(path))
    for key in SWITCHES:
        if type(values[key]) is not bool:
            raise ValueError('Use true or false for '+key+' in '+str(path))
    start=values['playerStart']
    if not isinstance(start,str) or not re.fullmatch(r'[a-zA-Z0-9_ -]{0,96}',start):
        raise ValueError('Use a PlayerStart name or an empty string in '+str(path))
    values['playerStart']=start.strip()
    dest=logs/'scene-options.json'
    dest.write_text(json.dumps(values,indent=2),encoding='utf-8')
    return dest


def verify_report(logs,scene,expected=None):
    path=logs/'setup-report.txt'
    if not path.is_file():
        raise RuntimeError('Unity did not produce its setup report. See '+str(logs/'BuildBatch.unity.log'))
    lines=path.read_text(encoding='utf-8-sig').splitlines()
    if ([line.partition(' | ')[0] for line in lines]!=list(STEPS) or
            any(not line.partition(' | ')[2].strip() for line in lines) or
            lines[-1]!='Scene | '+(expected or 'Assets/UT99Worlds/'+scene.name)):
        raise RuntimeError('Incomplete or mismatched scene report. See '+str(path))
    print('Scene setup report:',path,flush=True)
    for line in lines:
        print(line,flush=True)
    return sum('REVIEW' in line for line in lines)
