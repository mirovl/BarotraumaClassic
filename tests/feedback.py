"""Asset and localization contract. No simulation or plugin activation."""
from pathlib import Path
import hashlib
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import struct
import zlib

root = Path(__file__).resolve().parents[1]
xml = "Content/Ocean/Exertion.xml"
package = ET.parse(root/"filelist.xml")
assert len(package.findall("Afflictions[@file='%ModDir%/" + xml + "']")) == 1
node = ET.parse(root/xml).getroot().find("Affliction")
assert node.get("identifier") == "classicexertion"
assert node.get("healableinmedicalclinic") == "false"
assert float(node.get("treatmentthreshold")) > float(node.get("maxstrength"))
assert list(node.find("Effect")) == []
assert set(node.find("Effect").attrib) == {"minstrength", "maxstrength"}
assert node.find("Icon").get("texture") == "%ModDir%/Content/Ocean/Exertion.png"
for item in package.findall("Text"):
    data = ET.parse(root/item.get("file").removeprefix("%ModDir%/"))
    assert data.findtext("AfflictionName.classicexertion")
    for mode in ("native", "bar", "hidden"):
        assert data.findtext("classicexertion.mode."+mode)
    for pct, expected in [(49,"light"),(30,"light"),(29,"moderate"),(15,"moderate"),
                          (14,"heavy"),(5,"heavy"),(4,"exhausted"),(0,"exhausted")]:
        strength = 100 if pct < 5 else min(99, 110-2*pct)
        tag = next(d.get("textidentifier") for d in node.findall("Description")
                   if float(d.get("minstrength")) <= strength <= float(d.get("maxstrength")))
        assert tag == "classicexertion."+expected and data.findtext(tag)
with tempfile.TemporaryDirectory() as work:
    icon = Path(work)/"icon.png"
    def render():
        subprocess.run([sys.executable, "-B", root/"tools/exertion.py", icon], check=True)
        return icon.read_bytes()
    png = render()
    assert render() == png
    assert struct.unpack(">IIBB",png[16:26]) == (128,128,8,6)
    pixels = zlib.decompress(png[41:])
    assert len(pixels) == 128*513
    assert 2200 < sum(pixels[y*513+x*4+4] > 127 for y in range(128) for x in range(128)) < 9000
    print("icon SHA-256",hashlib.sha256(png).hexdigest())
print("PASS affliction XML, thresholds, four locales, reproducible alpha mask")
