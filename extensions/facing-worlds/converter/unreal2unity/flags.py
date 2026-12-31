"""Resolve CTF flag skins from original map team and Botpack textures."""
import json
from . import unr, texture, classes


def resolve(source, botpack, staged, asset_tree=None):
    maps=list((source/'Maps').glob('*'))
    map_path=next(p for p in maps if p.name.casefold()=='ctf-face.unr')
    level=unr.parse_file(map_path)
    pkg=texture.open_package(str(botpack))
    exports={pkg.name(e['name']).casefold():e for e in pkg.exports if pkg.class_name(e)=='Class'}
    asset_tree=asset_tree or staged
    baseline=asset_tree/'Common/WeaponBaseline/Botpack'
    candidates={}
    for e in pkg.exports:
        name=pkg.name(e['name'])
        if pkg.class_name(e)!='Texture' or 'flag' not in name.casefold(): continue
        if any(word in name.casefold() for word in ('icon','hud','symbol')): continue
        paths=list(baseline.rglob(name+'.png'))
        if len(paths)!=1: continue
        tex=texture.load_textures(pkg,single=e).get(name)
        if not tex: continue
        red=blue=0
        for r,g,b,a in zip(*[iter(tex.rgba)]*4):
            if a<128: continue
            red+=r>g+35 and r>b+35
            blue+=b>r+35 and b>g+25
        candidates[name]=(paths[0],red,blue)
    scenes=list((staged/'Maps').rglob('scene.json'))
    if len(scenes)!=1: raise ValueError('Expected one map scene for flag repair')
    scene=json.loads(scenes[0].read_text(encoding='utf-8'))
    actors={a.name:a for a in level.actors}
    flags=[d for d in scene['decorations'] if d['class'].casefold()=='flagbase']
    if len(flags)!=2: raise ValueError('Expected two FlagBase actors')
    teams=set()
    for flag in flags:
        if not flag.get('name') or flag['name'] not in actors:
            raise ValueError('Unmatched FlagBase actor in '+str(scenes[0]))
        actor=actors[flag['name']]
        team=actor.num('Team',0) # UE byte default is zero
        if team not in (0,1): raise ValueError('Invalid flag team '+str(team))
        teams.add(team)
        color='red' if team==0 else 'blue'
        chosen=None
        for cls in (color+'flag',color+'ctfflag'):
            if cls in exports:
                props=classes.class_defaults(pkg,exports[cls],lambda p: bool(p.get('Skin') or p.get('Texture')))
                skin=str(props.get('Skin') or props.get('Texture') or '').split('.')[-1]
                chosen=next((n for n in candidates if n.casefold()==skin.casefold()),None)
                if chosen: break
        if not chosen:
            named=[n for n in candidates if color in n.casefold() and candidates[n][1+int(team)]>candidates[n][2-int(team)]]
            if len(named)==1: chosen=named[0]
        if not chosen:
            ranked=sorted(((v[1+int(team)],n) for n,v in candidates.items() if v[1+int(team)]>max(30,3*v[2-int(team)])),reverse=True)
            if len(ranked)==1: chosen=ranked[0][1]
        if not chosen: raise ValueError('Unresolved '+color+' flag texture; candidates '+str({n:v[1:] for n,v in candidates.items()}))
        flag['flag_texture']='Assets/Unreal2Unity/'+candidates[chosen][0].relative_to(asset_tree).as_posix()
        print('Flag',flag['name'],color,chosen,flush=True)
    if teams!={0,1}: raise ValueError('Flag teams not distinct')
    scenes[0].write_text(json.dumps(scene,indent=2),encoding='utf-8')
