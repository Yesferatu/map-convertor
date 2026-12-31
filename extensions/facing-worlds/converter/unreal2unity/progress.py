"""Progress protocol shared by the console and the optional Windows monitor."""
import json
import os
import sys

STAGES = ('Check project and tools', 'Prepare assets', 'Prepare Unity and Udon',
          'Assemble Facing Worlds', 'Open the scene')
PREFIX = '@@FACE5@@'


def update(completed, detail, current=None, total=None, logs=None, waiting=False):
    if not 0 <= completed <= len(STAGES):
        raise ValueError('Unknown stage')
    if total is not None and not (total > 0 and current is not None and 0 <= current <= total):
        raise ValueError('Invalid progress counts')
    if os.environ.get('FACE5_MONITOR') == '1':
        print(PREFIX + json.dumps(dict(completed=completed, detail=str(detail), waiting=waiting,
                                      current=current, total=total, logs=str(logs) if logs else None)), flush=True)
    else:
        bar = '#' * completed + '-' * (len(STAGES)-completed)
        part = f' ({current}/{total})' if total else ''
        print(f'[{bar}] {completed}/{len(STAGES)} complete{part}  {detail}',flush=True)
        if logs:
            print('Logs:',logs,flush=True)
