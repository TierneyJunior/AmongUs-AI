"""Compare the three restored libraries with their original package members offline."""
from pathlib import Path
from hashlib import sha256
import xml.etree.ElementTree as ET
import zipfile

from safe_copy import digest, require

# package name, framework, NuGet archive, library, additional notice
PACKAGES = {
    'Microsoft.Extensions.DependencyInjection.Abstractions.8.0.0': (
        'net8.0', 'ef92b31065a36d110b7332690a226e6fe96d35430c6f3e40ff529053ee5d80ff',
        'a0106a638facae621f870eda720cb6c980c1d5d49c2f4351134e3fe043b9291b',
        '19c19dcac9f3ee6302cfbc6745bb8e79f08efc4c933eb8dc5509bf14b88347ec'),
    'Microsoft.Extensions.ObjectPool.8.0.0': (
        'net8.0', '17116be460b4cbabe7a79603d80daf2125d88b3033de4fd0cab1fbb015cfe648',
        '3f9a1dd46b3b916fafd4d2bfc131e54c5ff0462c8ee24f1933049c0375072268',
        '307d014f65d8482314f1400ddeae7a0cbabb96c2207bcc77f6233cc10588e5d9'),
    'Serilog.2.12.0': (
        'net6.0', '243fae77e085a0b19d6066ac4d6293c71e4f623d96e6906fda53326c12bb1d53',
        'f9aa9b3499845f132cb67d739ee5eea05372d19b11d98c04aacbf805f5d3e0d4', None),
}
LICENSES = {
    'Impostor.Hazel.MIT.txt': 'b815b5b11067000c13187c11755106c72c0c57224d7daa3afb5b9529b62b41f7',
    'Microsoft.MIT.txt': 'cfc21f5e8bd655ae997eec916138b707b1d290b83272c02a95c9f821b8c87310',
    'Serilog.APACHE-2.0.txt': '73ba74dfaa520b49a401b5d21459a8523a146f3b7518a833eea5efa85130bf68',
}


def verify_libraries(candidate, data, entries, runtime):
    packages = list((candidate / 'packages').rglob('*.nupkg'))
    paths = {p.name.lower(): p for p in packages}
    expected = {k.lower() + '.nupkg': v[1] for k, v in PACKAGES.items()}
    require(len(data['dependencies']) == len(packages) == len(expected) and paths.keys() == expected.keys()
            and {i['name'].lower(): i['sha256'].lower() for i in data['dependencies']} == expected,
            'Unexpected dependency inventory.')
    for name, pin in LICENSES.items():
        require(sha256(entries['licenses/' + name]).hexdigest() == pin, 'Notice mismatch in ' + name)
    report = []
    for package, (framework, pin, library_pin, extra) in PACKAGES.items():
        path = paths[package.lower() + '.nupkg']
        require(digest(path) == pin, 'Wrong dependency ' + package)
        with zipfile.ZipFile(path) as z:
            require(len(z.namelist()) == len(set(z.namelist())) and not z.testzip(), 'Corrupt package.')
            metadata, = [p for p in z.namelist() if p.endswith('.nuspec')]
            doc = ET.fromstring(z.read(metadata))
            name, version, license_tag = (doc.find('.//{*}' + k) for k in ('id', 'version', 'license'))
            require(name.text + '.' + version.text == package and license_tag.get('type') == 'expression'
                    and license_tag.text == ('MIT' if extra else 'Apache-2.0'), 'Unexpected dependency metadata.')
            library = name.text + '.dll'
            member = (Path('lib') / framework / library).as_posix()
            value = z.read(member)
            require(sha256(value).hexdigest() == library_pin and
                    entries['build/' + (runtime / library).as_posix()] == value, 'Unmatched library ' + library)
            if 'LICENSE.TXT' in z.namelist():
                require(z.read('LICENSE.TXT').replace(b'\r\n', b'\n') == entries['licenses/Microsoft.MIT.txt'],
                        'Package license differs.')
            notice = None
            if extra:
                raw = z.read('THIRD-PARTY-NOTICES.TXT')
                require(sha256(raw).hexdigest() == extra, 'Unmatched notice ' + package)
                notice = 'licenses/' + name.text + '-' + version.text + '-THIRD-PARTY-NOTICES.txt'
                entries[notice] = raw
            report.append(dict(package=path.name, sha256=pin, member=member, librarySha256=library_pin,
                               license=license_tag.text, additionalNotice=notice, noticeSha256=extra,
                               commit=doc.find('.//{*}repository').get('commit')))
    return report
