"""Resolve effects imported by Botpack from the player's other UE1 packages."""
from pathlib import Path
import hashlib

from . import sound, texture

REQUESTS = {
    'UnrealShare.u': ('AutoMag.Shell2', 'Pickups.WeaponPickup', 'Minigun.Impact1',
                      'Minigun.Impact2', 'Stinger.Ricochet', 'Eightball.Ignite',
                      'Eightball.EightAltFire', 'Eightball.Loading', 'Eightball.Selecting',
                      'flak.shot1', 'flak.Explode1', 'Teleport', 'Teleprt', 'TeleportSound'),
    'UnrealI.u': ('BioRifle.GelShot', 'RazorJack.StartBlade', 'RazorJack.beam', 'flak.ChunkHit')
}


def resolve(package, requests):
    available = {}
    for item in package.exports:
        if package.class_name(item) != 'Sound':
            continue
        name = package.name(item['name'])
        group = package.object_name(item['outer']) or ''
        available.setdefault(name.casefold(), []).append((group.casefold(), item))
    for request in requests:
        group, _, name = request.rpartition('.')
        matches = [e for g, e in available.get(name.casefold(), []) if not group or g == group.casefold()]
        if len(matches) != 1:
            continue
        clip = sound._read_sound(package, matches[0])
        if clip and clip[0].lower() == 'wav' and clip[1][:4] == b'RIFF' and clip[1][8:12] == b'WAVE':
            yield name, clip[1]


def prepare(source, tree):
    common = tree/'Common'
    directory = source/'System'
    packages = {f.name.casefold(): f for f in directory.glob('*') if f.is_file()}
    additions = {}
    for filename, requests in REQUESTS.items():
        path = packages.get(filename.casefold())
        if not path:
            print('Optional sound package unavailable:', directory/filename, flush=True)
            continue
        pkg = texture.open_package(str(path))
        for name, data in resolve(pkg, requests):
            digest = hashlib.sha256(data).hexdigest()[:20]
            shared = common/'Audio'/digest
            if any(f.stem.casefold() == name.casefold() and f.read_bytes() == data
                   for f in shared.glob('*.wav')):
                continue
            additions[common/'Audio510'/(name+'.wav')] = data
        del pkg
    print('External sound files checked for 5.10:', len(additions), flush=True)
    return additions
