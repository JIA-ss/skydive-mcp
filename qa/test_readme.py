"""Keep the GitHub landing page in sync with both release artifacts."""
import json
from pathlib import Path
import re
import unittest
import xml.etree.ElementTree as ET

import skydive_mcp


ROOT = Path(__file__).resolve().parents[1]
README = (ROOT / "README.md").read_text(encoding="utf-8")


class LandingPage(unittest.TestCase):
    def test_release_links(self):
        version = skydive_mcp.VERSION
        self.assertIn('Version="' + version + '"', (ROOT / "src/Resident.cs").read_text(encoding="utf-8"))
        for platform in ("macos-arm64", "windows-x64"):
            self.assertIn(f"/releases/download/v{version}/skydive-mcp-{version}-{platform}.zip", README)
        self.assertIn("/releases/tag/v" + version, README)
        self.assertIn("v" + version, (ROOT/"docs/readme/badge-release.svg").read_text(encoding="utf-8"))

    def test_shared_server_instructions(self):
        source = (ROOT / "src/Server.cs").read_text(encoding="utf-8")
        text = re.search(r'instructions=("(?:[^"\\]|\\.)*")', source).group(1)
        self.assertEqual(json.loads(text), skydive_mcp.INSTRUCTIONS)

    def test_local_artwork(self):
        refs = set(re.findall(r'(?:src|srcset)="([^"]+)"', README))
        self.assertTrue(refs)
        self.assertEqual(refs, {p.relative_to(ROOT).as_posix() for p in (ROOT/"docs/readme").glob("*.svg")})
        for link in refs:
            asset = ROOT / link
            self.assertFalse(asset.is_symlink(), link)
            doc = ET.parse(asset).getroot()
            self.assertIn("viewBox", doc.attrib, link)
            for node in doc.iter():
                self.assertNotIn(node.tag.split("}")[-1], ("script", "foreignObject", "image"), link)
                for key, value in node.attrib.items():
                    local = key.split("}")[-1]
                    self.assertFalse(local.lower().startswith("on"), link)
                    if local == "href":
                        self.assertTrue(value.startswith("#"), link)
        for diagram in ("hero", "workflow"):
            for mode in ("light", "dark"):
                self.assertIn(f"docs/readme/{diagram}-{mode}.svg", refs)
