"""Validate installed archives and prepare the adapter manifest without copying resources."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import sys

BRIDGE = Path(__file__).resolve().parents[1]


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def identifier(name):
    profile = (BRIDGE / 'include/bridge/BuildProfile.h').read_text(encoding='utf-8')
    match = re.search(r'\b' + re.escape(name) + r'\[\]\s*=\s*(?:L)?"([^"\r\n]+)"', profile)
    if not match:
        raise ValueError('Missing build identity in BuildProfile.h: ' + name)
    return match[1]


def validate(install, template):
    install = install.resolve(strict=True)
    binary = install / 'SilverPalace/Binaries/Win64'
    for name in ('executable', 'base_library'):
        if digest(binary / identifier(name)) != identifier(name + '_sha256'):
            raise ValueError('Unsupported installed build: ' + identifier(name))
    resource = (install / 'SilverPalace/Saved/PersistentDownloadDir/Paks').resolve(strict=True)
    if not resource.is_relative_to(install) or template.stat().st_size > 65536:
        raise ValueError('Unexpected resource directory or oversized manifest')
    rows, seen = [], set()
    for line in template.read_text(encoding='ascii').splitlines():
        if not line or line.startswith('#'):
            continue
        if len(line) > 2048 or len(rows) >= 128:
            raise ValueError('Manifest line/count exceeds bounds')
        fields = line.split('\t')
        if len(fields) != 3:
            raise ValueError('Manifest row must contain path, size and SHA-256')
        relative, size, expected = fields
        path = Path(relative)
        if path.is_absolute() or path.drive or '..' in path.parts or path.suffix != '.pak':
            raise ValueError('Unexpected archive path: ' + relative)
        if relative.casefold() in seen or not size.isdecimal() or not 0 < int(size) <= 2147483648:
            raise ValueError('Duplicate archive or invalid size: ' + relative)
        if not re.fullmatch(r'[0-9a-f]{64}', expected):
            raise ValueError('Invalid archive SHA-256: ' + relative)
        source = (install / path).resolve(strict=True)
        if not source.is_relative_to(resource) or not source.is_file():
            raise ValueError('Archive resolves outside the installed resource directory')
        before = source.stat()
        if before.st_size != int(size) or digest(source) != expected:
            raise ValueError('Archive differs from the verified manifest: ' + relative)
        after = source.stat()
        if (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
            raise ValueError('Archive changed during verification: ' + relative)
        for suffix in ('.utoc', '.ucas'):
            sibling = source.with_suffix(suffix)
            if sibling.exists() and not sibling.resolve(strict=True).is_relative_to(resource):
                raise ValueError('IoStore companion resolves outside resource directory')
        rows.append(fields)
        seen.add(relative.casefold())
    if not rows:
        raise ValueError('Empty manifest')
    return install, rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--install', type=Path, required=True, help='Folder containing SilverPalaceClient.exe and SilverPalace/')
    parser.add_argument('--manifest', type=Path, default=BRIDGE / 'manifests/prologue-1.0.1.1.tsv')
    parser.add_argument('--output', type=Path, default=BRIDGE / 'package/Qyokala.InstalledContent.tsv')
    parser.add_argument('--check-only', action='store_true')
    args = parser.parse_args()
    try:
        install, rows = validate(args.install, args.manifest)
        output = args.output.resolve()
        if output.is_relative_to(install):
            raise ValueError('Manifest output must remain outside game installation')
        if not args.check_only:
            output.parent.mkdir(parents=True, exist_ok=True)
            text = '# Existing installed prologue archives. No embedded keys and no resource copies.\n'
            text += ''.join('\t'.join(row) + '\n' for row in rows)
            output.write_text(text, encoding='ascii', newline='\n')
        print(json.dumps({'archives_verified': len(rows), 'copied_resource_bytes': 0,
                          'check_only': args.check_only, 'output': None if args.check_only else str(output)}))
        return 0
    except (OSError, ValueError) as error:
        print('Manifest preparation failed: ' + str(error), file=sys.stderr)
        return 1


if __name__ == '__main__':
    raise SystemExit(main())
