"""Use a tiny local repository to check a change of upstream version with a checkout already on disk."""
import json, sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
import sources

root = sources.ROOT = Path.cwd()
sources.PATCHES = root / 'patches'
sources.PATCHES.mkdir()
upstream = root / 'upstream'
upstream.mkdir()
git = sources.git
git(upstream, 'init', '-q')


def version(text):
    (upstream / 'base').write_text(text)
    git(upstream, 'add', 'base')
    git(upstream, 'commit', '-qm', text)
    return git(upstream, 'rev-parse', 'HEAD').decode().strip()


def pin(revision):
    spec = dict(url=str(upstream), revision=revision, patch='test.patch')
    lock = dict(schema=2, repositories={'example': spec}, mesa_patch='mesa.patch')
    (root / 'sources.lock.json').write_text(json.dumps(lock))


first, second = version('one'), version('two')
tree = root / 'sources'
checkout = tree / 'example'
# A stand-in for the already unpacked archive, to keep the test offline.
sources.fetch(dict(url=str(upstream), revision=first), tree / 'mesa')
pin(first)
sources.prepare(tree)
assert git(checkout, 'rev-parse', 'HEAD').decode().strip() != first
edit = checkout / 'mine'
edit.write_text('port')
sources.prepare(tree)
patch = sources.PATCHES / 'test.patch'
saved = patch.read_bytes()
edit.write_text('pending')
pin(second)
for check in (True, False):
    try:
        sources.prepare(tree, check)
    except SystemExit as error:
        assert first in str(error) and second in str(error)
    else:
        raise AssertionError('stale base accepted')
    assert edit.read_text() == 'pending' and patch.read_bytes() == saved
checkout.rename(root / 'saved')
sources.prepare(tree)
assert (checkout / 'base').read_text() == 'two' and edit.read_text() == 'port'
sources.prepare(tree, check=True)
print('old base rejected, edits intact, same patch on the new base')
