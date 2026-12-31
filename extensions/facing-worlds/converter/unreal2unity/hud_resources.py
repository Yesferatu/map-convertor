"""Install missing TMP essentials from the project's own resolved package before Unity starts."""
import json
from pathlib import Path, PurePosixPath
import re
import tarfile

from .progress import update

NAME='com.unity.textmeshpro'
ROOT=Path('Assets/TextMesh Pro')
SETTINGS=ROOT/'Resources/TMP Settings.asset'
PACKAGE=Path('Package Resources/TMP Essential Resources.unitypackage')


def locate(project,reference):
    embedded=project/'Packages'/NAME/PACKAGE
    if embedded.is_file():
        return embedded
    lock=project/'Packages/packages-lock.json'
    version=None
    if lock.is_file():
        version=json.loads(lock.read_text(encoding='utf-8-sig'))['dependencies'].get(NAME,{}).get('version')
    for folder in (project,reference):
        if folder!=project and not version:
            continue
        cache=folder/'Library/PackageCache'
        found=[]
        for directory in cache.glob(NAME+'@*'):
            description=directory/'package.json'
            if not (directory/PACKAGE).is_file() or not description.is_file():
                continue
            info=json.loads(description.read_text(encoding='utf-8-sig'))
            if info.get('name')==NAME and (not version or version==info.get('version')):
                found.append(directory/PACKAGE)
        if len(found)>1:
            raise ValueError('Multiple TMP packages match the project at '+str(cache))
        if found:
            return found[0]
    return None


def package_files(archive):
    groups={}
    total=0
    with tarfile.open(archive,'r:*') as tar:
        for member in tar:
            name=PurePosixPath(member.name)
            if len(name.parts)!=2 or name.name not in ('pathname','asset.meta','asset'):
                continue
            guid,part=name.parts
            total+=member.size
            if (not re.fullmatch(r'[a-f0-9A-F]{32}',guid) or not member.isfile()
                    or total>256*1024*1024 or part in groups.setdefault(guid,{})):
                raise ValueError('Unexpected TMP package member '+member.name)
            groups[guid][part]=tar.extractfile(member).read()
    result={}
    seen=set()
    for guid,items in groups.items():
        path=items['pathname'].decode('utf-8-sig').rstrip('\x00\r\n').replace('\\','/')
        parts=PurePosixPath(path).parts
        if (parts[:2]!=ROOT.parts or any(x=='..' or ':' in x or x.endswith((' ','.')) for x in parts)
                or path.casefold() in seen or path.casefold().endswith(('.cs','.dll','.exe','.meta','.bat','.cmd','.ps1','.asmdef'))):
            raise ValueError('Unexpected TMP destination '+path)
        seen.add(path.casefold())
        meta=items['asset.meta']
        if not re.search(rb'(?mi)^guid:\s*'+guid.encode()+rb'\s*$',meta):
            raise ValueError('Inconsistent TMP GUID for '+path)
        rel=Path(*parts)
        if 'asset' in items and not re.search(rb'(?mi)^folderAsset:\s*yes\s*$',meta):
            result[rel]=items['asset']
        result[rel.with_name(rel.name+'.meta')]=meta
    if not result.get(SETTINGS):
        raise ValueError('Missing TMP Settings.asset in '+str(archive))
    return result


def prepare(project,reference):
    package=locate(project,reference)
    if not package:
        if (project/SETTINGS).is_file():
            print('Using existing TMP settings. Unity will verify the default font.',flush=True)
            return True
        return False
    print('Checking local TextMesh Pro resources:',package,flush=True)
    files=package_files(package)
    missing=[]
    for rel,data in files.items():
        target=project/rel
        if target.resolve()!=target or target.is_symlink():
            raise ValueError('Unexpected linked TMP path: '+str(target))
        if target.exists():
            if not target.is_file():
                raise ValueError('Expected a file at '+str(target))
            if rel.suffix=='.meta':
                guid=re.search(rb'(?mi)^guid:\s*([a-f0-9]{32})\s*$',data).group(1)
                if not re.search(rb'(?mi)^guid:\s*'+guid+rb'\s*$',target.read_bytes()):
                    raise ValueError('Different TMP asset already installed. Preserved '+str(target))
            continue
        missing.append((target,data))
    written=[]
    try:
        for i,(dest,data) in enumerate(missing,1):
            if (project/'Temp/UnityLockfile').exists():
                raise RuntimeError('Unity opened during TMP setup. Close the test editor and run again.')
            dest.parent.mkdir(parents=True,exist_ok=True)
            with dest.open('xb') as f:
                written.append(dest)
                f.write(data)
            if i%10==0 or i==len(missing):
                update(2,'Adding missing TextMesh Pro resources',i,len(missing))
    except Exception:
        if not (project/'Temp/UnityLockfile').exists():
            for path in reversed(written):
                path.unlink()
        raise
    print('TMP essentials checked. Added',len(written),'files. Existing assets preserved.',flush=True)
    return True
