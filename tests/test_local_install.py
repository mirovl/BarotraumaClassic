"""Temporary offline deployment tests. Never locate or run the game."""
import hashlib
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/"tools"))
import local_install as local


def hashes(files):
    return {name: hashlib.sha256(data).hexdigest() for name, data in files.items()}


class Deployment(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name).resolve()
        self.target = self.base/"LocalMods"/"Classic"
        self.target.mkdir(parents=True)
        self.original = {"filelist.xml": b"old", "old.txt": b"old", "user.cfg": b"keep"}
        for name, content in self.original.items():
            (self.target/name).write_bytes(content)
        self.new = {"filelist.xml": b"new", "added.txt": b"new"}
        self.before = hashes(self.original)
        self.prior = {k: v for k, v in self.before.items() if k != "user.cfg"}
        self.after = local.plan(self.before, hashes(self.new), self.prior)
        self.receipt = self.base/"receipt"

    def apply(self, read, dry=False):
        return local.apply_delta(self.target, self.before, self.after, read,
                                 self.receipt, lambda: None, dry, False)

    def test_preview_install_and_restore(self):
        self.assertFalse(self.apply(self.new.__getitem__, True))
        self.assertFalse(self.receipt.exists())
        self.assertEqual(self.before, local.inventory(self.target))
        self.assertTrue(self.apply(self.new.__getitem__))
        self.assertEqual(local.inventory(self.target), hashes(dict(self.new, **{"user.cfg": b"keep"})))
        self.assertEqual(local.inventory(self.receipt/"previous"), self.prior)
        local.apply_delta(self.target, self.after, self.before,
                          lambda n: (self.receipt/"previous"/n).read_bytes(),
                          self.base/"undo", lambda: None, False, False)
        self.assertEqual(local.inventory(self.target), self.before)

    def test_failure_after_writes(self):
        with self.assertRaisesRegex(ValueError, "Source mismatch"):
            self.apply(lambda n: b"bad" if n == "filelist.xml" else self.new[n])
        self.assertEqual(local.inventory(self.target), self.before)

    def test_protect_local_edits_and_paths(self):
        with self.assertRaisesRegex(ValueError, "Local edit"):
            local.plan(dict(self.before, **{"filelist.xml": "a"*64}), hashes(self.new), self.prior)
        for name in ("../game.dll", "C:/user", "dir\\file", "file:stream", "/root", "path./bad"):
            with self.assertRaises(ValueError):
                local.safe(self.target, name)

    def test_unknown_obsolete_file_is_preserved(self):
        self.prior["old.txt"] = "0"*64
        desired = local.plan(self.before, hashes(self.new), self.prior)
        self.assertEqual(desired["old.txt"], self.before["old.txt"])


if __name__ == "__main__":
    unittest.main()
