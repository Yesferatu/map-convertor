"""Export a separate Botpack weapon baseline from the user's own installation."""
import argparse
import json
from pathlib import Path
from . import assets, classes, texture, mesh, convert

WEAPONS = ('ImpactHammer','Enforcer','Translocator','UT_BioRifle','ShockRifle','PulseGun','Ripper','Minigun2','UT_FlakCannon','UT_Eightball','SniperRifle','WarheadLauncher')
KEYS = ('PlayerViewOffset','PlayerViewScale','FireSound','AltFireSound','SelectSound','ProjectileClass','AltProjectileClass','ProjectileSpeed','AltProjectileSpeed','InventoryGroup','PickupAmmoCount','AmmoName','MuzzleFlashMesh','MuzzleFlashTexture','PlayerViewMesh','ThirdPersonMesh','PickupViewMesh','Mesh','Speed','Damage','LifeSpan')

def export(package, destination, progress=None):
    package, destination = Path(package), Path(destination)
    if package.stem.lower() != 'botpack':
        raise ValueError('Select the original System/Botpack.u')
    pkg = texture.open_package(str(package))
    index = assets.export(package, destination, {'weapons','pickups','other','sound','textures','ui'},progress=progress)
    exports = {pkg.name(e['name']).lower(): e for e in pkg.exports if pkg.class_name(e)=='Class'}
    def defaults(name, seen=()):
        key=name.lower()
        if key in seen: raise ValueError('Class inheritance cycle: '+name)
        e=exports.get(key)
        if e is None: return {}
        parent=pkg.object_name(e['super'])
        inherited=defaults(parent, seen+(key,)) if parent else {}
        local=classes.class_defaults(pkg,e,lambda p: bool(p.get('Mesh') or p.get('PlayerViewMesh') or p.get('ProjectileClass') or p.get('Speed')))
        inherited.update(local)
        return inherited
    model_names={p.stem.lower():p.stem for p in (destination/'Models').glob('*.obj') if p.stat().st_size>0}
    rows=[]; missing=[]
    for i,name in enumerate(WEAPONS):
        if progress: progress('Resolving '+name,i,len(WEAPONS))
        entry=next((e for e in index['inventory'] if e['class'].lower()==name.lower()),None)
        props=defaults(name)
        # Enforcer selects its handed mesh in script; use the right-handed original.
        if name=='Enforcer' and not props.get('PlayerViewMesh'):
            props['PlayerViewMesh']='AutoMR'
        if not entry:
            missing.append(name+' inventory entry')
        for key in ('PlayerViewMesh','ThirdPersonMesh','PickupViewMesh'):
            ref=props.get(key)
            if not isinstance(ref,str) or ref.lower() not in model_names:
                missing.append(name+' '+key+': '+str(ref))
            else:
                props[key]=model_names[ref.lower()]
                if entry is not None: entry.setdefault('views',{})[key]=props[key]
        row={'name':name,'defaults':{k:props[k] for k in KEYS if k in props and props[k] is not None}}
        offset=props.get('PlayerViewOffset')
        if isinstance(offset,(tuple,list)) and len(offset)==3:
            row['desktopOffset']=dict(zip(('x','y','z'),convert.Space(index['units_per_metre']).point(offset)))
        for key in ('ProjectileClass','AltProjectileClass'):
            ref=props.get(key)
            if isinstance(ref,str): row[key]=defaults(ref)
        rows.append(row)
    model_names={p.stem.lower() for p in (destination/'Models').glob('*.obj')}
    sequences=[]
    selected=[e for e in pkg.exports if pkg.class_name(e) in mesh.MESH_CLASSES and pkg.name(e['name']).lower() in model_names]
    for number,e in enumerate(selected,1):
        if progress and (number%10==0 or number==len(selected)):
            progress('Checking model animation records',number,len(selected))
        try:
            m=mesh.parse(pkg,e)
            sequences.append({'mesh':m.name,'frame_count':m.frame_count,'sequences':m.sequences})
        except (ValueError,IndexError,RuntimeError) as exc:
            missing.append(str(exc))
    report={'weapons':rows,'animations':sequences,'missing':missing,'note':'Animation metadata only; OBJ models are static. Defaults are decoded heuristically and require validation.'}
    (destination/'catalog.json').write_text(json.dumps(index,indent=2),encoding="utf-8")
    (destination/'weapon-baseline.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    for item in missing: print('MISSING:',item)
    return int(bool(missing))

def main():
    p=argparse.ArgumentParser(); p.add_argument('package',nargs='?',type=Path); p.add_argument('destination',nargs='?',type=Path); a=p.parse_args()
    if not a.package or not a.destination:
        from tkinter import Tk,filedialog
        root=Tk(); root.withdraw()
        package=a.package or filedialog.askopenfilename(title='Select original Botpack.u',filetypes=[('Unreal package','*.u')])
        parent=filedialog.askdirectory(title='Select Unity project root') if not a.destination else None
        if not package or (not a.destination and not parent): return 1
        a.package=Path(package); a.destination=a.destination or Path(parent)/'Assets/Unreal2Unity/Common/WeaponBaseline/Botpack'
    return export(a.package,a.destination)
if __name__=='__main__': raise SystemExit(main())
