"""Check released XML languages and format arguments without loading the game."""
import re
import sys
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parents[1]
manifest = ET.parse(root / "filelist.xml").getroot()
catalogs = {}
slots = re.compile(r"\{\d+(?:,-?\d+)?(?::[^{}]+)?\}|\[(?:aim|release|count|location\d+|reward)\]|\\[nrt]")
for entry in manifest.findall("Text"):
    path = root / entry.attrib["file"].removeprefix("%ModDir%/")
    doc = ET.parse(path).getroot()
    language = doc.attrib["language"]
    assert language not in catalogs, language
    items = {x.tag: x.text for x in doc}
    assert len(items) == len(doc) and all(t and t.strip() for t in items.values()), path
    catalogs[language] = items
assert set(catalogs) == {"English", "Russian", "Simplified Chinese", "Traditional Chinese"}
en = catalogs["English"]
for language, items in catalogs.items():
    assert items.keys() == en.keys(), language
    for key, text in items.items():
        assert Counter(slots.findall(text)) == Counter(slots.findall(en[key])), (language, key)
for k in en:
    if k.startswith("legacyrestoration.setting.") and not k.endswith(".tooltip"):
        assert k + ".tooltip" in en, k
print(f"PASS {len(en)} tags in four registered catalogs, placeholders and control sequences.")
