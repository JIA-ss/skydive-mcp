"""Exercise isolated Windows fixtures through the existing unittest CI entry point."""
import os
from pathlib import Path
import subprocess
import sys
import unittest


@unittest.skipUnless(os.name == "nt", "Windows .NET Framework and SQLite fixtures")
class WindowsBridge(unittest.TestCase):
    def check_script(self, script):
        subprocess.run([sys.executable, "-B", str(Path(__file__).with_name(script))],
                       check=True, timeout=120)

    def test_receipt_recovery(self):
        self.check_script("resident_test.py")

    def test_goal_events(self):
        self.check_script("goal_test.py")

    def test_production_contract(self):
        self.check_script("feature_checks.py")

    def test_t3_wake(self):
        self.check_script("wake_test.py")

    def test_helper_lifetime(self):
        self.check_script("lifetime.py")
