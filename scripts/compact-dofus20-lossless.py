"""Compact the installed DOFUS 2 data transparently, without rewriting content.

Windows 10+ / NTFS only. No copies, deleted assets, image conversion or caches.
The default is an audit. --apply changes only Windows file compression metadata.
Every byte of every resource is hashed before and after the operation.
"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def resource_files(library):
    source = library / 'Dofus20'
    if source.is_symlink() or source.is_junction():
        raise ValueError('Dofus20 cannot be a linked directory')
    root = source.resolve(strict=True)
    if root.parent != library.resolve(strict=True):
        raise ValueError('Dofus20 must be a real direct child of Library')
    files = []
    for directory, children, names in os.walk(root, followlinks=False):
        for name in children:
            child = Path(directory) / name
            if child.is_symlink() or child.is_junction():
                raise ValueError('Linked directories are outside this operation: ' + str(child))
        for name in names:
            path = Path(directory) / name
            if path.is_symlink() or not path.resolve().is_relative_to(root):
                raise ValueError('Linked resource: ' + str(path))
            files.append(path)
    return root, sorted(files)


def windows_stored_size(path):
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    get_size = kernel.GetCompressedFileSizeW
    get_size.argtypes = [ctypes.c_wchar_p, ctypes.POINTER(ctypes.c_ulong)]
    get_size.restype = ctypes.c_ulong
    high = ctypes.c_ulong()
    ctypes.set_last_error(0)
    low = get_size(str(path), ctypes.byref(high))
    if low == 0xffffffff and ctypes.get_last_error():
        raise ctypes.WinError(ctypes.get_last_error())
    return (high.value << 32) | low


def fingerprint(files, root):
    entries = {}
    for path in files:
        before = path.stat()
        checksum = digest(path)
        after = path.stat()
        if (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
            raise RuntimeError('Resource changed during audit: ' + str(path))
        entries[path.relative_to(root).as_posix()] = [after.st_size, checksum]
    return entries


def tree_digest(entries):
    return hashlib.sha256(json.dumps(entries, sort_keys=True, separators=(',', ':')).encode()).hexdigest()


def validate_resource_path(path, root):
    if not path.is_relative_to(root):
        raise ValueError('Resource is outside Dofus20: ' + str(path))
    current = path
    while True:
        if current.is_symlink() or current.is_junction():
            raise ValueError('Resource path was replaced with a link: ' + str(current))
        if current == root:
            break
        current = current.parent
    if not path.resolve(strict=True).is_relative_to(root):
        raise ValueError('Resource resolves outside Dofus20: ' + str(path))


def compact(library, apply=False):
    if os.name != 'nt':
        raise OSError('Transparent LZX compression requires Windows and NTFS')
    root, files = resource_files(library)
    before = fingerprint(files, root)
    stored_before = sum(windows_stored_size(p) for p in files)
    # The large JSON scene descriptions are the measured opportunity. PNG, SWF,
    # animations and editor banks are left intact, including their compression.
    selected = [p for p in files if p.suffix.lower() == '.json' and p.stat().st_size >= 4096]
    failures = []
    if apply:
        for offset in range(0, len(selected), 32):
            batch = selected[offset:offset + 32]
            for path in batch:
                validate_resource_path(path, root)
                expected = before[path.relative_to(root).as_posix()]
                if [path.stat().st_size, digest(path)] != expected:
                    raise RuntimeError('Concurrent edit before compaction: ' + str(path))
            result = subprocess.run(
                ['compact.exe', '/c', '/exe:lzx', '/q', *map(str, batch)],
                capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
            if result.returncode:
                failures.append({'files': [p.relative_to(root).as_posix() for p in batch],
                                 'exitCode': result.returncode})
            print(f'Checked {min(offset + 32, len(selected))}/{len(selected)} JSON files',
                  file=sys.stderr, flush=True)
    _, final_files = resource_files(library)
    after = fingerprint(final_files, root)
    if after != before:
        raise RuntimeError('Resource content or file list changed; do not report successful verification')
    stored_after = sum(windows_stored_size(p) for p in final_files)
    return {'applied': apply, 'allResourceBytesIdentical': True, 'files': len(files),
            'jsonSelected': len(selected), 'logicalBytes': sum(v[0] for v in before.values()),
            'windowsStoredBytesBefore': stored_before, 'windowsStoredBytesAfter': stored_after,
            'bytesSaved': stored_before - stored_after, 'contentTreeSHA256': tree_digest(before),
            'failedBatches': failures, 'scope': 'Dofus20 JSON files only; no image or native asset changes',
            'limit': 'Stored sizes use GetCompressedFileSizeW; logical file sizes do not change. '
                     'This Windows storage setting is not transferred by Git.'}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--library', type=Path, default=Path(__file__).resolve().parents[1] / 'Library')
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    report = compact(args.library.resolve(strict=True), args.apply)
    print(json.dumps(report, ensure_ascii=False, indent=2))
    if report['failedBatches']:
        sys.exit(1)
