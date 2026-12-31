"""Protect the managed project during an upgrade and retain abandoned Unity locks."""
from contextlib import contextmanager
import ctypes
import hashlib
import json
import ntpath
import os
from pathlib import Path
import re
import stat
import subprocess
import time

from .progress import update

WINDOWS = os.name == 'nt'
INTERVAL = 3
QUIET = 6


@contextmanager
def single_update(project):
    if not WINDOWS:
        yield
        return
    from ctypes import wintypes
    api=ctypes.WinDLL('kernel32',use_last_error=True)
    api.CreateMutexW.argtypes=[ctypes.c_void_p,wintypes.BOOL,wintypes.LPCWSTR]
    api.CreateMutexW.restype=wintypes.HANDLE
    api.CloseHandle.argtypes=[wintypes.HANDLE]
    key=hashlib.sha256(str(project).casefold().encode()).hexdigest()
    ctypes.set_last_error(0)
    handle=api.CreateMutexW(None,False,'Local\\FacingWorldsUpdate_'+key)
    error=ctypes.get_last_error()
    if not handle:
        raise ctypes.WinError(error)
    try:
        if error==183:
            raise RuntimeError('An update is already running for this project. Use its progress window.')
        yield
    finally:
        api.CloseHandle(handle)


def windows_processes():
    shell=Path(os.environ['SystemRoot'])/'System32/WindowsPowerShell/v1.0/powershell.exe'
    script="""$ErrorActionPreference='Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$rows = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='Unity.exe' OR Name='python.exe' OR Name='pythonw.exe'" -Property Name,ProcessId,CommandLine |
    Where-Object { $_.Name -eq 'Unity.exe' -or $_.CommandLine -match 'unreal2unity[.]auto_install|Face5[0-9]{0,2}[\\\\/]start[.]py' } |
    Select-Object Name,ProcessId,CommandLine)
ConvertTo-Json -InputObject $rows -Compress
"""
    result=subprocess.run([str(shell),'-NoProfile','-NonInteractive','-Command',script],
                          capture_output=True,encoding='utf-8-sig',errors='replace',timeout=20,
                          creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError('Windows could not verify Unity processes. Lock preserved. '+result.stderr.strip()[:220])
    data=json.loads(result.stdout)
    if not isinstance(data,list):
        raise RuntimeError('Unexpected Windows process report. Lock preserved.')
    return data


def option(command,flag):
    match=re.search(r'(?:^|\s)"?'+re.escape(flag)+r'"?(?:\s+|=)(?:"([^"]+)"|(\S+))',command,re.I)
    return (match.group(1) or match.group(2)) if match else None


def owner_message(project,rows):
    target=ntpath.normcase(ntpath.normpath(str(project)))
    pending=None
    for row in rows:
        pid=int(row['ProcessId'])
        if pid==os.getpid():
            continue
        command=row.get('CommandLine') or ''
        unity=row['Name'].casefold()=='unity.exe'
        if not unity and not (re.search(r'\bunreal2unity\.auto_install\b',command,re.I) or
                              (re.search(r'Face5[0-9]{0,2}[\\/]start\.py',command,re.I) and
                               ('--worker' in command or '--console' in command))):
            continue
        path=option(command,'-projectPath' if unity else '--project')
        if path and ntpath.isabs(path) and ntpath.normcase(ntpath.normpath(path))!=target:
            continue
        if not unity:
            pending=f'Previous installer (PID {pid}) is still running. Waiting for it to finish.'
        elif not path or not ntpath.isabs(path):
            pending=f'Cannot confirm the project for Unity (PID {pid}). Save and close that editor to continue.'
        elif '-batchmode' in command.casefold():
            return f'Unity is running a background build (PID {pid}). Waiting for it to finish.'
        else:
            return f'Save and close the active Unity project (PID {pid}). Setup will resume automatically.'
    return pending


def exclusive(lock):
    from ctypes import wintypes
    api=ctypes.WinDLL('kernel32',use_last_error=True)
    api.CreateFileW.argtypes=[wintypes.LPCWSTR,wintypes.DWORD,wintypes.DWORD,ctypes.c_void_p,
                              wintypes.DWORD,wintypes.DWORD,wintypes.HANDLE]
    api.CreateFileW.restype=wintypes.HANDLE
    api.CloseHandle.argtypes=[wintypes.HANDLE]
    handle=api.CreateFileW(str(lock),0x80000000,0,None,3,0x80,None)
    if handle==ctypes.c_void_p(-1).value:
        error=ctypes.get_last_error()
        if error in (32,33):
            return False
        if error in (2,3):
            raise FileNotFoundError(str(lock))
        raise ctypes.WinError(error)
    api.CloseHandle(handle)
    return True


def identity(lock):
    try:
        info=lock.lstat()
    except FileNotFoundError:
        return None
    if (not stat.S_ISREG(info.st_mode) or lock.is_symlink() or
            lock.parent.resolve()!=lock.parent or getattr(info,'st_file_attributes',0)&0x400):
        raise RuntimeError('Unexpected linked or non-file Unity lock. Left in place.')
    return info.st_dev,info.st_ino,info.st_size,info.st_mtime_ns


def wait_for_project(project,logs,can_recover,stage=0):
    lock=project/'Temp/UnityLockfile'
    if not WINDOWS:
        if lock.exists():
            raise RuntimeError('Close the active Unity project. Automatic recovery requires Windows.')
        return
    started=time.monotonic()
    quiet_since=None
    previous=None
    waited=False
    while True:
        if (logs/'stop-waiting').exists():
            raise RuntimeError('Waiting cancelled. No Unity process was stopped.')
        status=owner_message(project,windows_processes())
        snapshot=identity(lock)
        now=time.monotonic()
        if not status and snapshot is not None:
            try:
                if not exclusive(lock):
                    status='Windows reports an open handle on the project lock. Waiting for release.'
            except FileNotFoundError:
                continue
        if status:
            quiet_since=None
        elif snapshot is None and not waited:
            return
        else:
            if quiet_since is None or snapshot!=previous:
                quiet_since=now
            if now-quiet_since>=QUIET:
                if (logs/'stop-waiting').exists():
                    raise RuntimeError('Waiting cancelled. No Unity process was stopped.')
                if snapshot is not None:
                    if not can_recover():
                        raise RuntimeError('Cannot confirm the managed project. Left its Unity lock in place.')
                    saved=logs/('UnityLockfile-stage'+str(stage)+'-'+str(time.time_ns())+'.bak')
                    if lock.parent.stat().st_dev!=logs.stat().st_dev:
                        raise RuntimeError('Backup and lock are on different drives. Unity lock preserved.')
                    try:
                        if not exclusive(lock) or identity(lock)!=snapshot:
                            quiet_since=None
                            continue
                        lock.rename(saved)
                    except FileNotFoundError:
                        quiet_since=None
                        continue
                    except PermissionError as exc:
                        if getattr(exc,'winerror',None) not in (32,33):
                            raise
                        quiet_since=None
                        time.sleep(INTERVAL)
                        continue
                    print('Preserved inactive Unity lock at',saved,flush=True)
                update(stage,'Project is idle. Resuming setup.')
                return
            status='Checking the leftover lock before backing it up.' if snapshot else 'Confirming Unity has closed.'
        if now-started>=3600:
            raise RuntimeError('Timed out waiting for the project. '+status)
        previous=snapshot
        waited=True
        update(stage,status,waiting=True)
        time.sleep(INTERVAL)
