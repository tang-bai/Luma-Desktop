"""Audit release packages, shader payloads, SHA256SUMS, third-party licenses, and source archive."""
from pathlib import Path
import hashlib
import json
import re
import zipfile

ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / 'dist'

def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open('rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            h.update(chunk)
    return h.hexdigest().upper()

def main():
    cs = (ROOT / 'src/Luma.csproj').read_text(encoding='utf-8')
    ver_match = re.search(r'<Version>([^<]+)</Version>', cs)
    assert ver_match, 'Missing <Version> in src/Luma.csproj'
    version = ver_match.group(1)
    name = f'Luma-{version}'
    for suffix,prefix in [('source','src'),('win-x64-portable','Luma')]:
        with zipfile.ZipFile(DIST/f'{name}-{suffix}.zip') as z:
            base=prefix+'/assets/a4k/'
            manifest=z.read(base+'SHA256SUMS.txt')
            assert manifest==(ROOT/'src/assets/a4k/SHA256SUMS.txt').read_bytes()
            lines=manifest.decode('ascii').splitlines()
            assert len(lines)==9
            for line in lines:
                expected,filename=line.split('  ')
                data=z.read(base+filename)
                assert hashlib.sha256(data).hexdigest().upper()==expected
                assert b'Permission is hereby granted' in data or b'released into the public domain' in data
            print('PASS  Shader checksums and notices in '+suffix)

    sums_path = DIST / 'SHA256SUMS.txt'
    ver_sums_path = DIST / f'{name}-SHA256SUMS.txt'
    assert sums_path.is_file(), 'Missing dist/SHA256SUMS.txt'
    assert ver_sums_path.is_file(), f'Missing {ver_sums_path.name}'
    assert sums_path.read_text(encoding='ascii') == ver_sums_path.read_text(encoding='ascii'), 'SHA256SUMS mismatch'

    expected = {}
    for line in sums_path.read_text(encoding='ascii').splitlines():
        line = line.strip()
        if not line:
            continue
        digest, fname = line.split(None, 1)
        expected[fname.strip()] = digest.upper()

    source_zip = f'{name}-source.zip'
    portable_zip = f'{name}-win-x64-portable.zip'
    setup_exe = f'{name}-win-x64-Setup.exe'
    for fname in (source_zip, portable_zip, setup_exe):
        fpath = DIST / fname
        assert fname in expected, f'{fname} missing from SHA256SUMS.txt'
        assert fpath.is_file(), f'Missing {fpath}'
        actual = sha256_file(fpath)
        assert actual == expected[fname], f'Hash mismatch for {fname}: {actual} != {expected[fname]}'
    print(f'PASS  SHA256SUMS verified for {source_zip}, {portable_zip}, {setup_exe}')

    build_ps1 = (ROOT / 'build.ps1').read_text(encoding='utf-8')
    mpv_sha_match = re.search(r'libmpv-2\.dll["\']\s+[\'"]([0-9A-F]{64})[\'"]', build_ps1)
    assert mpv_sha_match, 'Missing libmpv-2.dll SHA256 in build.ps1'
    expected_mpv_sha = mpv_sha_match.group(1)

    required_files = [
        'LICENSE', 'README.md', 'THIRD-PARTY.md', 'SOURCE-OFFER.md',
        'licenses/NuGet.txt', 'licenses/BUILD-MANIFEST.txt', 'licenses/InnoSetup.txt',
        'licenses/MIT.txt', 'licenses/ISC.txt', 'licenses/BSD-2-Clause.txt',
        'licenses/BSD-3-Clause.txt', 'licenses/Zlib.txt', 'licenses/IJG.txt',
        'licenses/Apache-2.0.txt', 'licenses/Avalonia.md', 'licenses/MicroCom.txt',
        'licenses/Tmds.txt', 'licenses/mpv-Copyright.txt', 'licenses/mpv-LICENSE.GPL.txt',
        'licenses/mpv-LICENSE.LGPL.txt', 'licenses/ffmpeg-LICENSE.md',
        'licenses/ffmpeg-GPLv3.txt', 'licenses/ffmpeg-LGPLv3.txt',
    ]

    with zipfile.ZipFile(DIST / portable_zip) as zf:
        names = {n.replace('\\', '/') for n in zf.namelist()}
        prefix = 'Luma/'
        for req in required_files:
            entry = prefix + req
            assert entry in names, f'Missing {entry} in portable zip'
            info = zf.getinfo(entry)
            assert info.file_size > 0, f'Empty {entry} in portable zip'

        third_party = zf.read(prefix + 'THIRD-PARTY.md').decode('utf-8')
        source_offer = zf.read(prefix + 'SOURCE-OFFER.md').decode('utf-8')
        manifest = zf.read(prefix + 'licenses/BUILD-MANIFEST.txt').decode('utf-8')
        nuget_txt = zf.read(prefix + 'licenses/NuGet.txt').decode('utf-8')
        deps_json = json.loads(zf.read(prefix + 'Luma.deps.json').decode('utf-8'))

        assert f'Luma/{version}' in deps_json['libraries'], 'Wrong published assembly version'
        assert manifest.startswith(f'Luma Desktop {version} Build Manifest'), 'Wrong manifest version'
        assert source_zip in third_party and source_zip in source_offer
        assert source_zip in zf.read(prefix + 'README.md').decode('utf-8')
        for binary in ('Luma.exe', 'Luma.dll'):
            digest = hashlib.sha256(zf.read(prefix + binary)).hexdigest().upper()
            assert f'{digest}  {binary}' in manifest, f'Stale manifest hash for {binary}'
        print('PASS  Package version, source references, executable and application hashes')

        # Verify libmpv SHA-256 consistency across binary, docs, and manifest.
        h = hashlib.sha256()
        with zf.open(prefix + 'libmpv-2.dll') as f:
            for chunk in iter(lambda: f.read(1 << 20), b''):
                h.update(chunk)
        actual_mpv_sha = h.hexdigest().upper()
        assert actual_mpv_sha == expected_mpv_sha, f'libmpv-2.dll hash mismatch: {actual_mpv_sha}'
        assert expected_mpv_sha in third_party, 'libmpv SHA256 missing in THIRD-PARTY.md'
        assert expected_mpv_sha in source_offer, 'libmpv SHA256 missing in SOURCE-OFFER.md'
        assert expected_mpv_sha in manifest, 'libmpv SHA256 missing in BUILD-MANIFEST.txt'

        # Verify every runtime NuGet library is listed in licenses/NuGet.txt.
        nuget_lines = set(nuget_txt.splitlines())
        for lib_key in deps_json['libraries']:
            pkg_id, pkg_ver = lib_key.split('/', 1)
            if pkg_id == 'Luma':
                continue
            clean_id = re.sub(r'^runtimepack\.', '', pkg_id)
            assert any(line.startswith(f'{clean_id} {pkg_ver} ') for line in nuget_lines), \
                f'Runtime package missing from NuGet.txt: {clean_id} {pkg_ver}'

        # Confirm APK legacy disclaimer was removed.
        assert 'Yamby 2.1.2.5 APK' not in third_party, 'Old APK warning still in THIRD-PARTY.md'
        print(f'PASS  Portable archive licenses, manifest, libmpv SHA256 ({actual_mpv_sha[:12]}...), and NuGet inventory verified')

    with zipfile.ZipFile(DIST / source_zip) as zf:
        names = [n.replace('\\', '/') for n in zf.namelist()]
        name_set = set(names)
        assert not any(n.lower().endswith('.apk') for n in names), 'APK found in source archive'
        for req in ('LICENSE', 'README.md', 'build.ps1', 'packaging/THIRD-PARTY.md', 'packaging/SOURCE-OFFER.md', 'packaging/Luma.iss'):
            assert req in name_set, f'Missing {req} in source zip'
        symbols = zf.read('src/Symbols.cs').decode('utf-8')
        assert 'Yamby 2.1.2.5' not in symbols, 'Old Yamby reference still in src/Symbols.cs'
        for txt_name in ('README.md', 'packaging/THIRD-PARTY.md', 'packaging/SOURCE-OFFER.md'):
            body = zf.read(txt_name).decode('utf-8')
            assert 'AccessToken' not in body and 'api_key=' not in body, f'Suspicious token string in {txt_name}'
        assert 'packaging/licenses/IJG.txt' in name_set, 'Missing IJG.txt in source zip'
        tracked = [p for p in (ROOT / 'src').rglob('*')
                   if p.is_file() and not {'bin', 'obj'}.intersection(p.relative_to(ROOT).parts)]
        tracked += [p for p in (ROOT / 'tests').iterdir() if p.suffix in ('.cs', '.py', '.ps1', '.md')]
        tracked += [p for p in (ROOT / 'packaging').rglob('*') if p.is_file()]
        tracked += [ROOT / n for n in ('README.md', 'LICENSE', 'build.ps1')]
        for file in tracked:
            archive_path = file.relative_to(ROOT).as_posix()
            assert archive_path in name_set, f'Missing working file {archive_path}'
            assert file.read_bytes() == zf.read(archive_path), f'Stale source archive entry {archive_path}'
        for name in names:
            if not name.endswith('/'):
                local = ROOT / name
                assert local.is_file() and local.read_bytes() == zf.read(name), f'Stale or unexpected file {name}'
        print(f'PASS  All {len(tracked)} build, test, and source files are present and byte-identical')
        print(f'PASS  Source archive verified ({len(names)} entries, no APK, no legacy Yamby icon comment, clean metadata)')

    print('PASS  License and distribution audit complete')

if __name__ == '__main__':
    main()
