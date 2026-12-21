"""Run panel tests against isolated copies of the published files.
Each case gets a fresh portable root. Never copy user configuration, model folders or history.
"""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from Fixtures import populate

ROOT = Path(__file__).resolve().parents[1]
TESTS = ROOT / 'tests'
ASSET_CASES = set('Addons EngineProfiles Gallery Generation GenerationModels GenerationParameters '
                  'Inspection Models Operations ShellProfiles'.split())


def prepare(folder, build, case):
    # Copy only what the test host reads, including the independent source strings for language checks.
    app = folder / 'app'
    app.mkdir()
    (folder / 'tests').mkdir()
    for path in [*ROOT.glob('*.xaml'), ROOT / 'LICENSE', ROOT / 'VERSIONS.md', case]:
        shutil.copyfile(path, folder / path.relative_to(ROOT))
    for name in ['AIControlPanel.dll', 'maintenance.py']:
        shutil.copyfile(build / name, app / name)
    (app / 'ruun.portable').write_text('test', encoding='utf-8')
    if case.stem in ASSET_CASES:
        populate(app)


def run(case, build):
    with tempfile.TemporaryDirectory(prefix='Ruun offline ') as temp:
        folder = Path(temp)
        prepare(folder, build, case)
        script = str(folder / 'tests' / case.name)
        if case.suffix == '.py':
            cmd = [sys.executable, '-B', script, 'app']
        else:
            cmd = ['pwsh', '-NoProfile', '-STA', '-File', script, '-Build', 'app']
            if case.stem in ASSET_CASES:
                cmd.append('-Fixture')
        # A separate process releases WPF resources and loaded DLLs before cleanup.
        try:
            return subprocess.run(cmd, cwd=folder, timeout=180).returncode == 0
        except subprocess.TimeoutExpired:
            print('TIMEOUT', case.name, flush=True)
            return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('build', type=Path, help='Published folder relative to the project root or absolute')
    parser.add_argument('cases', nargs='*', help='Optional scenario names without extensions')
    args = parser.parse_args()
    build = (ROOT / args.build).resolve()
    for name in ['AIControlPanel.dll', 'maintenance.py']:
        if not (build / name).is_file():
            parser.error(f'Missing {build / name}')
    cases = {p.stem: p for p in sorted(TESTS.glob('*.ps1'))}
    cases.update({name: TESTS / (name + '.py') for name in ['Rollback', 'MeilisearchGuard']})
    selected = args.cases or list(cases)
    unknown = (set(selected) | ASSET_CASES) - cases.keys()
    if unknown:
        parser.error('Unknown scenarios: ' + ', '.join(sorted(unknown)))
    failed = []
    for name in selected:
        print('RUN', name, flush=True)
        if not run(cases[name], build):
            failed.append(name)
            print('FAIL', name, flush=True)
    print(f'Offline: {len(selected) - len(failed)}/{len(selected)} passed', flush=True)
    return int(bool(failed))


if __name__ == '__main__':
    sys.exit(main())
