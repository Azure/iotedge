import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


LINUX = Path(__file__).resolve().parents[1]
MIRRORS = {
    "UBUNTU_ARCHIVE_URI": "http://ubuntu.example/ubuntu/",
    "UBUNTU_PORTS_URI": "https://ports.example/ubuntu-ports",
    "DEBIAN_ARCHIVE_URI": "http://debian.example/debian",
    "DEBIAN_SECURITY_URI": "http://debian.example/debian-security",
}


class AptMirrorTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.apt = self.root / "apt"
        self.sources = self.apt / "sources.list.d"
        self.sources.mkdir(parents=True)
        self.env = {k: v for k, v in os.environ.items() if k not in MIRRORS}

    def run_helper(self, overrides=None):
        return subprocess.run(
            ["sh", str(LINUX / "configure-apt-mirrors.sh"), str(self.apt)],
            env=dict(self.env, **(overrides or {})), text=True, capture_output=True,
        )

    def test_default_preserves_public_sources(self):
        path = self.apt / "sources.list"
        original = "deb http://archive.ubuntu.com/ubuntu/ jammy main universe\n"
        path.write_text(original)
        result = self.run_helper()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(path.read_text(), original)

    def test_rewrites_legacy_and_deb822_without_changing_metadata(self):
        legacy = self.apt / "sources.list"
        legacy.write_text(
            "# deb http://archive.ubuntu.com/ubuntu/ jammy main\n"
            "deb [arch=amd64] http://archive.ubuntu.com/ubuntu/ jammy main universe\n"
            "deb [arch=amd64] http://security.ubuntu.com/ubuntu jammy-security main\n"
            "deb [arch=armhf] http://ports.ubuntu.com/ubuntu-ports/ jammy-updates main\n"
            "deb https://deb.debian.org/debian bookworm main\n"
            "deb http://deb.debian.org/debian-security bookworm-security main\n"
            "deb https://security.debian.org/debian-security/ bookworm-security main\n"
            "deb http://other.example/debian bookworm main\n"
        )
        deb822 = self.sources / "ubuntu.sources"
        deb822.write_text(
            "Types: deb\nURIs: https://archive.ubuntu.com/ubuntu/\n"
            "Suites: noble noble-updates\nComponents: main universe\nArchitectures: amd64\n"
            "Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n\n"
            "Types: deb\nURIs: http://ports.ubuntu.com/ubuntu-ports\n"
            "Suites: noble-security\nComponents: main\nArchitectures: arm64\n"
            "Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n"
        )
        before = {p: p.read_text() for p in (legacy, deb822)}
        result = self.run_helper(MIRRORS)
        self.assertEqual(result.returncode, 0, result.stderr)
        for path in before:
            text = path.read_text()
            metadata = lambda s: [line for line in s.splitlines()
                                  if not line.startswith(("deb ", "URIs:"))]
            self.assertEqual(metadata(text), metadata(before[path]))
        text = legacy.read_text()
        self.assertIn("[arch=amd64] http://ubuntu.example/ubuntu/ jammy main universe", text)
        self.assertIn("http://ubuntu.example/ubuntu/ jammy-security", text)
        self.assertIn("[arch=armhf] https://ports.example/ubuntu-ports/ jammy-updates", text)
        self.assertIn("http://debian.example/debian/ bookworm", text)
        self.assertEqual(text.count("http://debian.example/debian-security/"), 2)
        self.assertIn("http://other.example/debian bookworm main", text)
        self.assertIn("URIs: https://ports.example/ubuntu-ports/", deb822.read_text())
        after = {p: p.read_text() for p in before}
        self.assertEqual(self.run_helper(MIRRORS).returncode, 0)
        self.assertEqual({p: p.read_text() for p in before}, after)

    def test_invalid_override_fails_without_modifying_sources(self):
        path = self.apt / "sources.list"
        original = "deb http://archive.ubuntu.com/ubuntu/ jammy main\n"
        path.write_text(original)
        for value in ("file:///mirror", "https://", "https://bad.example/a&b",
                      "https://bad.example/$(touch bad)"):
            with self.subTest(value=value):
                result = self.run_helper(dict(MIRRORS, DEBIAN_SECURITY_URI=value))
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(path.read_text(), original)


class PackageMirrorTests(unittest.TestCase):
    def test_container_receives_overrides_and_configures_after_architecture_setup(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "edgelet").mkdir()
            (root / "edgelet/version.txt").write_text("1.7.0\n")
            bin_dir = root / "bin"
            bin_dir.mkdir()
            docker = bin_dir / "docker"
            docker.write_text(
                "#!/usr/bin/env python3\n"
                "import json, os, sys\n"
                "with open(os.environ['CAPTURE'], 'w') as f: json.dump(sys.argv[1:], f)\n"
            )
            docker.chmod(0o755)
            capture = root / "docker.json"
            env = dict(os.environ, **MIRRORS, DOCKER_IMAGE="build.example/base:tag",
                       BUILD_REPOSITORY_LOCALPATH=str(root), CAPTURE=str(capture),
                       PATH=str(bin_dir) + os.pathsep + os.environ["PATH"])
            for os_name in ("debian12", "ubuntu22.04", "ubuntu24.04"):
                for arch in ("amd64", "arm32v7", "aarch64"):
                    with self.subTest(os=os_name, arch=arch):
                        result = subprocess.run(
                            ["bash", str(LINUX / "package.sh")],
                            env=dict(env, PACKAGE_OS=os_name, PACKAGE_ARCH=arch),
                            text=True, capture_output=True,
                        )
                        self.assertEqual(result.returncode, 0, result.stderr)
                        args = json.loads(capture.read_text())
                        for name, value in MIRRORS.items():
                            self.assertIn(f"{name}={value}", args)
                        setup = args[-1]
                        syntax = subprocess.run(["sh", "-n"], input=setup,
                                                text=True, capture_output=True)
                        self.assertEqual(syntax.returncode, 0, syntax.stderr)
                        configure = setup.index("sh /project/edgelet/build/linux/configure-apt-mirrors.sh")
                        self.assertLess(configure, setup.index("apt-get update"))
                        if arch != "amd64":
                            self.assertLess(setup.index("dpkg --add-architecture"), configure)
                        self.assert_setup_sources(root, setup, os_name, arch, env)

    def assert_setup_sources(self, root, setup, os_name, arch, env):
        with tempfile.TemporaryDirectory(dir=root) as directory:
            container = Path(directory)
            apt = container / "apt"
            sources = apt / "sources.list.d"
            sources.mkdir(parents=True)
            if os_name == "debian12":
                suite = "bookworm"
                (sources / "debian.sources").write_text(
                    "Types: deb\nURIs: http://deb.debian.org/debian\n"
                    "Suites: bookworm bookworm-updates\nComponents: main\n\n"
                    "Types: deb\nURIs: http://deb.debian.org/debian-security\n"
                    "Suites: bookworm-security\nComponents: main\n"
                )
            elif os_name == "ubuntu22.04":
                suite = "jammy"
                (apt / "sources.list").write_text(
                    "deb http://archive.ubuntu.com/ubuntu/ jammy main universe\n"
                    "deb http://security.ubuntu.com/ubuntu/ jammy-security main universe\n"
                )
            else:
                suite = "noble"
                (sources / "ubuntu.sources").write_text(
                    "Types: deb\nURIs: http://archive.ubuntu.com/ubuntu/\n"
                    "Suites: noble noble-updates\nComponents: main universe\n"
                    "Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n\n"
                    "Types: deb\nURIs: http://security.ubuntu.com/ubuntu/\n"
                    "Suites: noble-security\nComponents: main universe\n"
                    "Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n"
                )
            helper_dir = container / "edgelet/build/linux"
            helper_dir.mkdir(parents=True)
            (helper_dir / "configure-apt-mirrors.sh").write_text(
                (LINUX / "configure-apt-mirrors.sh").read_text().replace("/etc/apt", str(apt))
            )
            snapshot = container / "snapshot"
            script = setup.replace("/etc/apt", str(apt)).replace("/project", str(container))
            result = subprocess.run(
                ["bash", "-c", 'apt-get() { if [ "$1" = update ]; then cp -r "$APT" "$SNAPSHOT"; fi; }\n'
                 'dpkg() { :; }\ncurl() { return 99; }\n'
                 'echo() { if [ "$*" = "Installing rustup" ]; then exit 0; fi; command echo "$@"; }\n'
                 + script],
                env=dict(env, HOME=str(container), APT=str(apt), SNAPSHOT=str(snapshot)),
                text=True, capture_output=True,
            )
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertTrue(snapshot.is_dir(), result.stdout)
            text = "\n".join(
                p.read_text() for p in snapshot.rglob("*")
                if p.is_file() and (p.name == "sources.list" or p.suffix in (".list", ".sources"))
            )
            for public in ("deb.debian.org", "archive.ubuntu.com", "security.ubuntu.com",
                           "ports.ubuntu.com"):
                self.assertNotIn(public, text)
            self.assertIn(suite + "-security", text)
            if os_name.startswith("ubuntu") and arch != "amd64":
                alias = "armhf" if arch == "arm32v7" else "arm64"
                port_text = text if suite == "jammy" else (
                    snapshot / "sources.list.d/ubuntu.ports.sources"
                ).read_text()
                self.assertIn("https://ports.example/ubuntu-ports/", port_text)
                self.assertIn(alias, port_text)
                self.assertIn("amd64", text)



if __name__ == "__main__":
    unittest.main()
