# Model the relationship between the search image and the database version. Stub external calls to keep
# compatibility checks offline.

"""Offline tests. Never call Docker or the registry."""
import importlib.util
import sys
import tempfile
from pathlib import Path
from unittest.mock import Mock

build = sys.argv[1] if len(sys.argv) > 1 else 'publish-0.6.3.0'
worker = Path(__file__).resolve().parents[1] / build / 'maintenance.py'
spec = importlib.util.spec_from_file_location('ruun_maintenance', worker)
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)
m.init = Mock()
m.last = Mock(return_value=Path('old-backup'))
m.latest = Mock(side_effect=AssertionError('unexpected registry request'))
m.run = Mock(side_effect=AssertionError('unexpected subprocess'))
m.local = Mock(return_value='v1.35.1')
with tempfile.TemporaryDirectory() as folder:
    m.inspect = Mock(return_value={'Mounts': [
        {'Type': 'bind', 'Source': folder, 'Destination': '/meili_data'}]})
    marker = Path(folder) / 'data.ms' / 'VERSION'
    marker.parent.mkdir()
    for version in [None, 'invalid', '1.35.1', '1.60.1']:
        if version:
            marker.write_text(version, encoding='ascii')
        row = m.scan('search')
        assert not row['Ready'] and not row['Rollback'], row
        if version == '1.35.1':
            assert row['Local'] == row['Target'] and 'закреплена' in row['Status']
        elif version == '1.60.1':
            assert 'Несовместимость' in row['Status']
        else:
            assert row['Target'] == '—'
    for action in ['update', 'rollback']:
        try:
            m.main({'Action': action, 'Id': 'search', 'Config': {}})
        except m.Problem as error:
            assert 'Meilisearch' in str(error)
        else:
            raise AssertionError(action)
m.run.assert_not_called()
m.latest.assert_not_called()
print('PASS: 4 version cases and 2 blocked operations')
