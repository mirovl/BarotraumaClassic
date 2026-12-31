"""Read a local campaign archive in memory. Never unpack paths to disk or alter the save."""
from pathlib import Path
import gzip, hashlib, json, struct, sys
import xml.etree.ElementTree as ET

def parts(path):
    with gzip.open(path, 'rb') as f:
        remaining = 128 * 1024 * 1024
        while raw := f.read(4):
            length, = struct.unpack('<I', raw)
            if not 0 < length < 2048:
                raise ValueError('bad name length')
            name = f.read(2*length).decode('utf-16-le')
            size, = struct.unpack('<I', f.read(4))
            remaining -= size
            if remaining < 0:
                raise ValueError('unexpectedly large test archive')
            data = f.read(size)
            if len(data) != size:
                raise EOFError(name)
            yield name, data

def summary(path):
    result = {'archive': hashlib.sha256(Path(path).read_bytes()).hexdigest(), 'ships': {}}
    for name, data in parts(path):
        if name.lower().endswith('.sub'):
            raw = gzip.decompress(data)
            root = ET.fromstring(raw)
            items = [e for e in root if e.tag.lower() == 'item']
            layout = sorted((i.get('ID'), i.get('identifier'), i.get('rect')) for i in items)
            digest = lambda x: hashlib.sha256(json.dumps(x, sort_keys=True).encode()).hexdigest()
            wires = sorted((i.get('ID'), e.get('nodes')) for i in items for e in i if e.tag.lower() == 'wire')
            links = sorted((i.get('ID'), c.get('name'), l.get('w')) for i in items for e in i if e.tag.lower() == 'connectionpanel' for c in e for l in c if l.tag.lower()=='link')
            result['ships'][name] = dict(items=len(items), geometry=digest(layout), wires=len(wires), wiring=digest(wires), links=len(links), endpoints=digest(links))
        if name.lower() != 'gamesession.xml':
            continue
        root = ET.fromstring(data)
        settings = next(e for e in root.iter() if e.tag.lower()=='campaignsettings')
        result.update(settings=settings.attrib, version=root.get('version'), mapseed=root.get('mapseed'), crew=[])
        for c in root.iter('Character'):
            h = c.find('health')
            result['crew'].append(dict(dead=c.get('permanentlydead'), stamina=c.get('classicstamina'), fatigue=c.get('classicfatigue'),
                limb_slots=len(h.findall('LimbHealth')) if h is not None else None,
                afflictions=[e.attrib for e in h.iter() if e.tag.lower()=='affliction'] if h is not None else []))
    return result

def validate(data):
    s = {k.lower():v for k,v in data['settings'].items()}
    for key in ('crewvitalitymultiplier','noncrewvitalitymultiplier','oxygenmultiplier','fuelmultiplier','maxmissioncount'):
        if not float(s[key]) > 0:
            raise ValueError('Unexpected zero or missing campaign value in fixture: '+key)
    if not data['crew'] or not data['ships']:
        raise ValueError('No crew or submarine')

if __name__ == '__main__':
    data = summary(sys.argv[1])
    print(json.dumps(data, indent=2))
    validate(data)
