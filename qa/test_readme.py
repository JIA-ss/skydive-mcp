"""Keep the GitHub landing page in sync with both release artifacts."""
import json
from pathlib import Path
import re
import unittest
import xml.etree.ElementTree as ET

import skydive_mcp


ROOT = Path(__file__).resolve().parents[1]
PAGES = [(ROOT / name).read_text(encoding="utf-8") for name in ("README.md", "README.zh-CN.md")]


class LandingPage(unittest.TestCase):
    def test_release_links(self):
        win = re.search(r'const string Version="([^"]+)"', (ROOT/"src/Resident.cs").read_text(encoding="utf-8")).group(1)
        versions = {"macos-arm64": skydive_mcp.VERSION, "windows-x64": win}
        self.assertIn(f'AssemblyFileVersion("{win}.0")', (ROOT/"src/Server.cs").read_text(encoding="utf-8"))
        self.assertIn(f"skydive-mcp-{skydive_mcp.VERSION}-macos-", (ROOT/"macos/package.py").read_text(encoding="utf-8"))
        for page in PAGES:
            for platform, version in versions.items():
                self.assertIn(f"/releases/download/v{version}/skydive-mcp-{version}-{platform}.zip", page)
                self.assertIn("/releases/tag/v" + version, page)
            self.assertEqual(set(re.findall(r"\bv?(\d+\.\d+\.\d+)\b", page)), set(versions.values()))
            self.assertEqual({t["name"] for t in skydive_mcp.TOOLS},
                             set(re.findall(r"`(skydive_[a-z_]+)`", page)))

    def test_languages_stay_in_step(self):
        for english, chinese in (("README.md", "README.zh-CN.md"),
                                 ("docs/reference.md", "docs/reference.zh-CN.md")):
            pages = [(ROOT / name).read_text(encoding="utf-8") for name in (english, chinese)]
            blocks = [re.findall(r"^```.*?^```", page, re.M | re.S) for page in pages]
            self.assertEqual(*blocks)
            shapes = [[re.match(r"#+|\||- ", line).group() for line in re.sub(r"^```.*?^```", "", page, flags=re.M | re.S)
                       .splitlines() if re.match(r"#+ |\||- ", line)] for page in pages]
            self.assertEqual(*shapes)
            self.assertIn(f"]({Path(chinese).name})", pages[0])
            self.assertIn(f"]({Path(english).name})", pages[1])
            # Only the language switch and quoted interface text may cross languages.
            self.assertFalse(re.search(r"[\u4e00-\u9fff]", pages[0].replace("简体中文", "")))
            for name, page in ((english, pages[0]), (chinese, pages[1])):
                for link in re.findall(r"\]\((?!https?:|#)([^)#]+)", page):
                    self.assertTrue(((ROOT / name).parent / link).exists(), f"{name}: {link}")

    def test_shared_server_instructions(self):
        source = (ROOT / "src/Server.cs").read_text(encoding="utf-8")
        text = re.search(r'instructions=("(?:[^"\\]|\\.)*")', source).group(1)
        self.assertEqual(json.loads(text), skydive_mcp.INSTRUCTIONS)

    def test_local_artwork(self):
        refs = [set(re.findall(r'(?:src|srcset)="([^"]+)"', page)) for page in PAGES]
        self.assertEqual(*refs)
        self.assertEqual(refs[0], {p.relative_to(ROOT).as_posix() for p in (ROOT/"docs/readme").glob("*.svg")})
        # GitHub sometimes fails to serve an image, so keep one per page and no copy inside it.
        for page in PAGES:
            self.assertEqual(page.count("<img"), 1)
        for link in refs[0]:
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
