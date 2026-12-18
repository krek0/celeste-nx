#!/usr/bin/env python3
"""The sources this port changes: fetched at the revisions of sources.lock.json, plus one patch each from patches/.

Each source is a Git checkout whose last commit is the patch. Its author and date never change, so the same patch
always gives the same commit. Edit the checkouts directly: the next build puts the edits in the patch.

  sources.py FOLDER            fetch what is missing, then bring checkouts and patches up to date
  sources.py FOLDER --check    only say what differs
"""
import argparse, hashlib, json, os, shutil, subprocess, sys
from pathlib import Path
from support import download, extract_tar, run

ROOT = Path(__file__).resolve().parents[1]
PATCHES = ROOT / 'patches'
BASE, DONE = 'refs/nx/base', 'nx-patch'
IGNORED = ['/artifacts/', '__pycache__/', '**/bin/', '**/obj/', 'packages.horizon.lock.json']
WHO = {'GIT_AUTHOR_NAME': 'Celeste NX', 'GIT_AUTHOR_EMAIL': 'nx@localhost', 'GIT_AUTHOR_DATE': '2026-01-01T00:00:00+0000',
       'GIT_COMMITTER_NAME': 'Celeste NX', 'GIT_COMMITTER_EMAIL': 'nx@localhost', 'GIT_COMMITTER_DATE': '2026-01-01T00:00:00+0000'}


def git(folder, *command, data=None):
    r = subprocess.run(['git', '-c', 'core.autocrlf=false', '-c', 'core.hooksPath=/dev/null', '-c', 'commit.gpgSign=false', '-C', str(folder), *map(str, command)], input=data, capture_output=True, env=os.environ | WHO)
    if r.returncode:
        raise SystemExit(f'{folder}: git {command[0]}: ' + (r.stderr or r.stdout).decode(errors='replace')[-2000:])
    return r.stdout


def fetch(spec, folder):
    """An exact commit, without its history."""
    if (folder / '.git').exists():
        return
    folder.mkdir(parents=True, exist_ok=True)
    if any(folder.iterdir()):
        raise SystemExit(f'Not a Git checkout: {folder}')
    print(f'Fetching {spec["url"]} {spec["revision"][:12]}', flush=True)
    git(folder, 'init', '-q')
    git(folder, 'remote', 'add', 'origin', spec['url'])
    try:
        git(folder, 'fetch', '-q', '--depth=1', 'origin', spec['revision'])
        git(folder, '-c', 'advice.detachedHead=false', 'checkout', '-q', '--detach', spec['revision'])
    except SystemExit:
        shutil.rmtree(folder / '.git')
        raise


def check_revision(folder, spec):
    """A patched checkout has our commit at HEAD. Check the original revision before syncing either side."""
    ref = BASE if spec.get('patch') and (folder / '.git' / DONE).is_file() else 'HEAD'
    revision = git(folder, 'rev-parse', '--verify', ref).decode().strip()
    if revision != spec['revision']:
        raise SystemExit(f'{folder}: based on {revision}, expected {spec["revision"]}. '
                         'Save any local edits and move this checkout aside before rebuilding.')


def submodules(folder, known):
    """The other submodules, at the commits their parent asks for."""
    listing = folder / '.gitmodules'
    if not listing.is_file():
        return
    values = {}
    for line in git(folder, 'config', '-f', '.gitmodules', '--list').decode().splitlines():
        key, value = line.split('=', 1)
        section, name = key.rsplit('.', 1)
        values.setdefault(section, {})[name] = value
    for module in values.values():
        place = folder / module['path']
        if place in known:
            continue
        record = git(folder, 'ls-tree', 'HEAD', '--', module['path']).split()
        if not record or record[0] != b'160000':
            raise SystemExit(f'No pinned commit for {place}')
        spec = {'url': module['url'], 'revision': record[2].decode()}
        fetch(spec, place)
        check_revision(place, spec)
        submodules(place, known)


def sha(data):
    return hashlib.sha256(data).hexdigest()


class Source:
    def __init__(self, name, folder, patch, inner=()):
        self.name, self.folder, self.patch, self.inner = name, folder, PATCHES / patch, inner

    @property
    def record(self):
        return self.folder / '.git' / DONE

    def difference(self):
        """From the base to the files as they are, without the submodules that have a patch of their own."""
        git(self.folder, 'add', '-A')
        return git(self.folder, 'diff', '--cached', '--binary', '--full-index', '--no-renames', BASE, '--', '.', *[f':(exclude){i}' for i in self.inner])

    def start(self):
        exclude = self.folder / '.git/info/exclude'
        exclude.parent.mkdir(exist_ok=True)
        exclude.write_text('\n'.join(IGNORED) + '\n')
        git(self.folder, 'update-ref', BASE, 'HEAD')
        self.record.write_text('')

    def commit(self):
        git(self.folder, 'add', '-A')
        git(self.folder, 'reset', '-q', '--soft', BASE)
        git(self.folder, 'commit', '-q', '--allow-empty', '--no-verify', '-m', 'Celeste NX')

    def apply(self, data):
        git(self.folder, 'reset', '-q', '--hard', BASE)
        if data:
            git(self.folder, 'apply', '--index', '--binary', '--whitespace=nowarn', '-', data=data)
        self.done(data)

    def done(self, data):
        """Remembers the patch and the files it gives: the patch may have been written by another version of Git."""
        self.record.write_text(sha(data) + ' ' + sha(self.difference()))
        self.commit()   # also takes the new commit of an inner source

    def sync(self, check=False):
        wanted = self.patch.read_bytes() if self.patch.exists() else b''
        if not self.record.exists():
            self.start()
            self.apply(wanted)
            return print(f'{self.name}: patch applied', flush=True)
        now, last = self.difference(), (self.record.read_text().split() + ['', ''])[:2]
        edited, changed = sha(now) != last[1], sha(wanted) != last[0]
        if edited and changed and now != wanted:
            raise SystemExit(f'{self.name}: both the files in {self.folder} and {self.patch} changed. Keep one: '
                             f'"git -C {self.folder} reset --hard" drops the files, "git checkout -- {self.patch}" drops the patch.')
        if check:
            return print(f'{self.name}: ' + ('files edited, the patch is late' if edited else 'the patch is newer' if changed else 'up to date'))
        if edited and not changed:
            self.patch.write_bytes(now)
            print(f'{self.name}: edits written to patches/{self.patch.name}', flush=True)
        elif changed and not edited:
            self.apply(wanted)
            print(f'{self.name}: new patch applied', flush=True)
            return
        self.done(self.patch.read_bytes() if self.patch.exists() else b'')


def mesa(lock, folder, downloads):
    """A release archive and the patches of devkitPro, made into a Git checkout like the others."""
    if (folder / '.git').exists():
        return
    if folder.exists():
        shutil.rmtree(folder)
    for name, spec in lock['mesa'].items():
        download(spec, downloads / name)
    archive, *patches = lock['mesa']
    unpacked = folder.parent / archive.removesuffix('.tar.xz')
    if unpacked.exists():
        shutil.rmtree(unpacked)
    extract_tar(downloads / archive, folder.parent)
    unpacked.rename(folder)
    for name in patches:
        run(['patch', '--batch', '--fuzz=0', '-p1', '-i', downloads / name], cwd=folder)
    git(folder, 'init', '-q')
    git(folder, 'add', '-A', '-f')
    git(folder, 'commit', '-q', '-m', 'Mesa for the Switch, from devkitPro')


def prepare(folder, check=False):
    lock = json.loads((ROOT / 'sources.lock.json').read_text())
    if lock['schema'] != 2:
        raise SystemExit('Unknown sources.lock.json')
    folder = Path(folder).resolve()
    repositories = lock['repositories']
    known = {folder / name for name in repositories}
    outer = lambda name: next((n for n in repositories if name.startswith(n + '/')), None)
    # An outer checkout must exist before its inner ones, but it takes their commits: fetch from outside, sync from inside.
    for name in sorted(repositories, key=lambda n: n.count('/')):
        if not check:
            fetch(repositories[name], folder / name)
        check_revision(folder / name, repositories[name])
        if not repositories[name].get('patch') and git(folder / name, 'status', '--porcelain'):
            raise SystemExit(f'{folder / name} is not the pinned source')
    if not check:
        mesa(lock, folder / 'mesa', folder / 'downloads')
    sources = [Source(name, folder / name, spec['patch'], [n[len(name) + 1:] for n in repositories if outer(n) == name])
               for name, spec in sorted(repositories.items(), key=lambda i: -i[0].count('/')) if spec.get('patch')]
    sources.append(Source('mesa', folder / 'mesa', lock['mesa_patch']))
    for source in sources:
        source.sync(check)
    if not check:
        for name in repositories:
            submodules(folder / name, known)
    return lock


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('folder', type=Path)
    p.add_argument('--check', action='store_true')
    a = p.parse_args()
    prepare(a.folder, a.check)
