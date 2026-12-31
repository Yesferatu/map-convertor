from pathlib import Path
from types import SimpleNamespace
import time
import pytest
from unreal2unity import project_lock as lock


def row(command, name='Unity.exe'):
    return dict(Name=name,ProcessId=908765,CommandLine=command)


def test_windows_project_ownership():
    target=r'C:\Sample\Unity Projects\ScoreboardTest'
    assert not lock.owner_message(target,[row('Unity.exe -projectPath "'+target+' 2"')])
    assert 'background' in lock.owner_message(target,[row('Unity.exe -batchmode -projectPath "'+target.lower()+'"')])
    assert 'Save and close' in lock.owner_message(target,[row('Unity.exe -projectPath "'+target.replace(chr(92),'/')+'/"')])
    assert 'Previous' in lock.owner_message(target,[row('python -m unreal2unity.auto_install','python.exe')])
    assert 'Previous' in lock.owner_message(target,[row(r'python C:\Sample\Face5\start.py --worker','python.exe')])
    assert lock.owner_message(target,[row(r'python C:\Sample\Face51\start.py --worker','python.exe')])
    assert not lock.owner_message(target,[row('python -m unreal2unity.auto_install --project D:/Elsewhere','python.exe')])
    assert 'Cannot confirm' in lock.owner_message(target,[row(None)])


@pytest.fixture
def setup(tmp_path,monkeypatch):
    project=(tmp_path/'Test Project').resolve()
    logs=tmp_path/'logs'
    logs.mkdir()
    file=project/'Temp/UnityLockfile'
    file.parent.mkdir(parents=True)
    file.write_bytes(b'crash')
    state=SimpleNamespace(project=project,logs=logs,file=file,t=0,events=[])
    def sleep(n):
        state.t+=n
        assert state.t<60
    monkeypatch.setattr(lock,'WINDOWS',True)
    monkeypatch.setattr(lock,'time',SimpleNamespace(monotonic=lambda:state.t,sleep=sleep,time_ns=time.time_ns))
    monkeypatch.setattr(lock,'windows_processes',lambda:[])
    monkeypatch.setattr(lock,'exclusive',lambda p:True)
    monkeypatch.setattr(lock,'update',lambda i,msg,**kw:state.events.append((i,msg,kw)))
    return state


def wait(s,managed=True):
    lock.wait_for_project(s.project,s.logs,lambda:managed)


def test_leftover_is_backed_up(setup):
    s=setup
    wait(s)
    assert s.t>=6 and not s.file.exists()
    assert next(s.logs.glob('UnityLockfile*.bak')).read_bytes()==b'crash'
    assert s.events[0][2]['waiting'] and 'Resuming' in s.events[-1][1]


def test_wait_for_unity_and_older_installer(setup,monkeypatch):
    s=setup
    def processes():
        if s.t<6:
            assert s.file.exists()
            return [row('Unity.exe -batchmode -projectPath "'+str(s.project)+'"')]
        if s.t<12:
            assert s.file.exists()
            return [row('python.exe -u -m unreal2unity.auto_install','python.exe')]
        return []
    monkeypatch.setattr(lock,'windows_processes',processes)
    wait(s)
    assert s.t>=18 and not s.file.exists()


def test_open_handle_delays_backup(setup,monkeypatch):
    s=setup
    monkeypatch.setattr(lock,'exclusive',lambda p:s.t>=9)
    wait(s)
    assert s.t>=15


def test_changed_lock_starts_quiet_period_again(setup,monkeypatch):
    s=setup
    def check():
        if s.t==6:
            s.file.write_bytes(b'new contents')
        return []
    monkeypatch.setattr(lock,'windows_processes',check)
    wait(s)
    assert s.t>=12 and next(s.logs.glob('*.bak')).read_bytes()==b'new contents'


def test_natural_release(setup,monkeypatch):
    s=setup
    def check():
        if s.t<3: return [row('Unity.exe -projectPath "'+str(s.project)+'"')]
        if s.file.exists(): s.file.unlink()
        return []
    monkeypatch.setattr(lock,'windows_processes',check)
    wait(s)
    assert s.t>=9 and not list(s.logs.iterdir())


@pytest.mark.parametrize('reason',['process_query','access_denied','cancelled','unmanaged'])
def test_never_remove_unverified_lock(setup,monkeypatch,reason):
    s=setup
    def fail(*args): raise PermissionError('probe failed')
    if reason=='process_query': monkeypatch.setattr(lock,'windows_processes',fail)
    if reason=='access_denied': monkeypatch.setattr(lock,'exclusive',fail)
    if reason=='cancelled': (s.logs/'stop-waiting').touch()
    with pytest.raises((RuntimeError,PermissionError)):
        wait(s,reason!='unmanaged')
    assert s.file.read_bytes()==b'crash' and not list(s.logs.glob('*.bak'))


def test_no_lock_no_wait(setup):
    s=setup
    s.file.unlink()
    wait(s)
    assert s.t==0
