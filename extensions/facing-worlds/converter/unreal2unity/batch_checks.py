"""Report Unity exceptions from the editor log, including failed Udon imports on exit 0."""
import re


class UdonImportError(RuntimeError):
    pass


def check_log(path,code):
    if not path or not path.is_file():
        if code:
            raise RuntimeError(f'Unity exited with code {code} without an editor log: {path}')
        return
    failure=None
    udon=None
    tmp=False
    with path.open(encoding='utf-8-sig',errors='replace') as f:
        for line in f:
            text=line.strip()
            if 'TMP_Settings.get_defaultFontAsset' in text:
                tmp=True
            normalized=text.replace('\\','/')
            if 'Assets/SerializedUdonPrograms/' in normalized and (
                    'Unable to import newly created asset' in text or 'UnityException:' in text):
                udon=normalized.split('Assets/SerializedUdonPrograms/',1)[1].split('.asset')[0]
            elif 'Missing serialized Udon program for ' in text:
                udon=text.split('Missing serialized Udon program for ',1)[1].split(' at ')[0]
            elif (re.search(r'\berror CS\d+:',text) or
                  re.match(r'^(?:[\w.]+Exception|Exception):',text) or
                  re.search(r'\[UdonSharp\].*(?:error CS|\bcompilation failed\b)',text,re.I)):
                if not failure:
                    failure=text
    if tmp:
        raise RuntimeError('The HUD cannot read the TextMesh Pro default font. See '+str(path))
    if failure:
        raise RuntimeError(failure[:385]+'  See '+str(path))
    if udon:
        raise UdonImportError('Unity failed to import a serialized Udon program ('+udon+'). See '+str(path))
    if code:
        raise RuntimeError(f'Unity exited with code {code}. See {path}')
