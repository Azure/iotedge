#!/usr/bin/env python3

import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[3]


class ApiProxyBuildTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.repo = self.root / "source"
        self.bin = self.root / "bin"
        self.bin.mkdir()
        for path in ("scripts/linux", "edge-modules/api-proxy-module/docker"):
            shutil.copytree(ROOT / path, self.repo / path)
        templates = self.repo / "edge-modules/api-proxy-module/templates"
        templates.mkdir()
        (templates / "nginx_default_config.conf").write_text("events {}\n")
        shutil.copy(
            ROOT / "edge-modules/api-proxy-module/build.sh",
            self.repo / "edge-modules/api-proxy-module/build.sh",
        )
        self.log = self.root / "docker.jsonl"
        self.env = {
            **os.environ,
            "PATH": f"{self.bin}:{os.environ['PATH']}",
            "BUILD_REPOSITORY_LOCALPATH": str(self.repo),
            "DOCKER_TEST_LOG": str(self.log),
            "CARGOFLAGS": "",
            "FAIL_BUILD": "",
        }
        docker = self.bin / "docker"
        docker.write_text("""#!/usr/bin/env python3
import json, os, pathlib, sys
args = sys.argv[1:]
with open(os.environ["DOCKER_TEST_LOG"], "a") as log:
    log.write(json.dumps(args) + "\\n")
if args[0] == "run":
    if os.environ.get("FAIL_BUILD"):
        sys.exit(17)
    arch, build_path, flags, config = args[-4:]
    target = {
        "amd64": "x86_64-unknown-linux-musl",
        "arm32v7": "armv7-unknown-linux-musleabihf",
        "arm64v8": "aarch64-unknown-linux-musl",
    }[arch]
    output = pathlib.Path(os.environ["BUILD_REPOSITORY_LOCALPATH"]) / build_path
    output = output / "target" / target / config / "api-proxy-module"
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(arch)
""")
        docker.chmod(0o755)

    def run_script(self, path, *args, **env):
        return subprocess.run(
            ["bash", str(self.repo / path), *args],
            cwd=self.root,
            env={**self.env, **env},
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
        )

    def docker_calls(self):
        return [json.loads(line) for line in self.log.read_text().splitlines()]

    def test_stages_all_musl_targets_with_one_dockerfile(self):
        for arch, docker_arch in (
            ("amd64", "amd64"), ("arm32v7", "arm"), ("arm64v8", "arm64")
        ):
            with self.subTest(arch=arch):
                result = self.run_script(
                    "scripts/linux/buildAPIProxy.sh",
                    "--target-arch", arch, "--bin-dir", str(self.root / "out"),
                )
                self.assertEqual(result.returncode, 0, result.stdout)
                app = self.root / "out/publish/api-proxy-module"
                self.assertEqual((app / docker_arch / "api-proxy-module").read_text(), arch)
                self.assertTrue((app / docker_arch / "templates/nginx_default_config.conf").is_file())
                self.assertEqual(
                    (app / "docker/linux/Dockerfile").read_text(),
                    (self.repo / "edge-modules/api-proxy-module/docker/linux/Dockerfile").read_text(),
                )
                call = self.docker_calls()[-1]
                self.assertIn("mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine", call)
                self.assertEqual(call[-4:], [arch, "edge-modules/api-proxy-module", "", "release"])

    def test_debug_configuration_and_architecture_alias(self):
        result = self.run_script(
            "scripts/linux/buildAPIProxy.sh", "--target-arch", "aarch64",
            "--configuration", "debug", "--bin-dir", str(self.root / "out"),
        )
        self.assertEqual(result.returncode, 0, result.stdout)
        self.assertEqual(self.docker_calls()[-1][-4:], [
            "arm64v8", "edge-modules/api-proxy-module", "", "debug"
        ])
        self.assertTrue((self.root / "out/publish/api-proxy-module/arm64/api-proxy-module").is_file())

    def test_failed_compilation_does_not_publish_stale_binary(self):
        stale = self.repo / (
            "edge-modules/api-proxy-module/target/"
            "armv7-unknown-linux-musleabihf/release/api-proxy-module"
        )
        stale.parent.mkdir(parents=True)
        stale.write_text("stale binary")
        result = self.run_script(
            "scripts/linux/buildAPIProxy.sh", "--target-arch", "arm32v7",
            "--bin-dir", str(self.root / "out"), FAIL_BUILD="1",
        )
        self.assertEqual(result.returncode, 17, result.stdout)
        self.assertFalse((self.root / "out/publish").exists())

    def test_manual_build_uses_shared_packaging_and_requested_image(self):
        result = self.run_script(
            "edge-modules/api-proxy-module/build.sh",
            "-t", "armv7l", "-i", "api-proxy:test",
        )
        self.assertEqual(result.returncode, 0, result.stdout)
        build = self.docker_calls()[-1]
        self.assertEqual(build[:3], ["build", "--platform", "linux/arm/v7"])
        self.assertIn("api-proxy:test", build)
        self.assertIn("TARGETARCH=arm", build)
        self.assertFalse(Path(build[-1]).exists(), "Temporary build context should be removed")

    def test_manual_build_failure_skips_image_build(self):
        result = self.run_script(
            "edge-modules/api-proxy-module/build.sh", "-t", "amd64", FAIL_BUILD="1",
        )
        self.assertEqual(result.returncode, 17, result.stdout)
        self.assertFalse(any(call[0] == "build" for call in self.docker_calls()))

    def test_image_build_uses_one_multi_platform_invocation(self):
        app = self.root / "out/publish/api-proxy-module"
        (app / "docker/linux").mkdir(parents=True)
        (app / "docker/linux/Dockerfile").touch()
        (self.repo / "scripts/linux/manifest-tools.sh").write_text("""
DEFAULT_PLATFORM_MAP='[{"platform":"linux/amd64"},{"platform":"linux/arm/v7"},{"platform":"linux/arm64"}]'
copy_manifests() {
    printf '%s\\n' "$PLATFORM_MAP" > "$DOCKER_TEST_LOG.platforms"
}
""")
        result = self.run_script(
            "scripts/linux/buildImage.sh", "--app", "api-proxy-module",
            "--bin", str(self.root / "out"), "--name", "azureiotedge-api-proxy",
            "--registry", "example.invalid", "--version", "test",
        )
        self.assertEqual(result.returncode, 0, result.stdout)
        builds = [call for call in self.docker_calls() if call[:2] == ["buildx", "build"]]
        self.assertEqual(len(builds), 1)
        call = builds[0]
        self.assertEqual(call[call.index("--platform") + 1], "linux/amd64,linux/arm/v7,linux/arm64")
        self.assertEqual(call[call.index("--file") + 1], str(app / "docker/linux/Dockerfile"))
        platforms = json.loads(Path(str(self.log) + ".platforms").read_text())
        self.assertEqual(len(platforms), 3)


if __name__ == "__main__":
    unittest.main()
