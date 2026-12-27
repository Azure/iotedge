import os
from pathlib import Path
import subprocess
import tempfile
import textwrap
import unittest


ROOT = Path(__file__).resolve().parents[4]
PROXY_CA = "/etc/ssl/certs/iotedge-proxy-ca.pem"


class SnapcraftProxyCaTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.build = self.root / "build"
        self.build.mkdir()
        self.source = self.root / "source"
        self.source.mkdir()
        (self.source / "version.txt").write_text("1.6.4\n")
        self.bundle = self.root / "proxy-ca.pem"
        self.capture = self.root / "cargo-ca.txt"
        self.env = dict(
            os.environ, CRAFT_PART_BUILD=str(self.build), CRAFT_PART_SRC=str(self.source),
            CRAFT_PART_INSTALL=str(self.root / "install"), CAPTURE=str(self.capture),
        )
        self.env.pop("CARGO_HTTP_CAINFO", None)
        manifest = (ROOT / "snap/snapcraft.yaml").read_text()
        part = manifest.split("\n  edgelet:\n", 1)[1]
        block = part.split("    override-build: |\n", 1)[1].split("    build-packages:\n", 1)[0]
        self.script = textwrap.dedent(block).replace(PROXY_CA, str(self.bundle))

    def run_build(self, helpers=None):
        if helpers is None:
            helpers = """
craftctl() { :; }
make() { printf '%s' "${CARGO_HTTP_CAINFO-unset}" > "$CAPTURE"; }
"""
        return subprocess.run(
            ["bash", "-eu", "-c", helpers + self.script], cwd=self.build,
            env=self.env, text=True, capture_output=True, timeout=30,
        )

    def test_mounted_proxy_bundle_reaches_make_and_overrides_default_trust(self):
        self.bundle.write_text("test certificate bundle\n")
        self.env["CARGO_HTTP_CAINFO"] = "/existing/default-ca.pem"
        result = self.run_build()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.capture.read_text(), str(self.bundle))

    def test_without_proxy_bundle_existing_cargo_trust_is_unchanged(self):
        for existing in (None, "/existing/custom-ca.pem"):
            with self.subTest(existing=existing):
                if existing is None:
                    self.env.pop("CARGO_HTTP_CAINFO", None)
                else:
                    self.env["CARGO_HTTP_CAINFO"] = existing
                result = self.run_build()
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(self.capture.read_text(), existing or "unset")


if __name__ == "__main__":
    unittest.main()
