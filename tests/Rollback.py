# Exercise maintenance rollback with test files. Verify recovery without replacing installed tools.

"""Exercise the published worker on inert files only."""
import importlib.util
import sys
import tempfile
from pathlib import Path
from unittest.mock import Mock

path = Path(__file__).resolve().parents[1] / sys.argv[1] / 'maintenance.py'
spec = importlib.util.spec_from_file_location('worker', path)
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)
m.init = Mock()
m.run = Mock(side_effect=AssertionError('unexpected command'))
m.stopped = Mock()
m.step = Mock()

# Test that rollback is denied when attempting to roll back an invalid request.
def denied(request):
    try:
        m.main(request)
    except m.Problem:
        return
    raise AssertionError('rollback was allowed')

with tempfile.TemporaryDirectory() as tmp:
    root = Path(tmp)
    m.backups = root / 'backups'
    folder = m.backups / 'kobold-20261220-100000-123456'
    folder.mkdir(parents=True)
    m.exe = root / 'inert.bin'
    m.exe.write_bytes(b'current')
    preset = root / 'test.kcpps'
    preset.write_bytes(b'keep')
    old = folder / 'old.exe'
    old.write_bytes(b'previous')
    m.save_state(folder,dict(key='kobold',path=str(m.exe),before=m.sha(old),after=m.sha(m.exe),old='1',new='2'))
    request = dict(Action='rollback',Id='kobold',Config={},Backup=folder.name)
    denied(dict(request,Backup='outdated'))
    old.write_bytes(b'damaged')
    denied(request)
    assert m.exe.read_bytes()==b'current'
    old.write_bytes(b'previous')
    m.exe.write_bytes(b'changed')
    denied(request)
    m.exe.write_bytes(b'current')
    m.main(request)
    assert m.exe.read_bytes()==b'previous' and preset.read_bytes()==b'keep'
    assert (folder/'restored').exists()
    denied(request)
    print('PASS stale selection, tampering, changed target, rollback, preserved preset, spent copy')
