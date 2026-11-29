"""Validate a same-run package bundle; publish only from a verified main push.

No third-party Python packages. GITHUB_TOKEN is supplied only to the release job.
Existing tags, releases and assets are never replaced by this script.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sys
from urllib.error import HTTPError
from urllib.parse import quote, urlencode, urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
import xml.etree.ElementTree as ET


REPOSITORY = "YoungJibbit95/Win11-Cleaner"
ROOT = Path(__file__).resolve().parent.parent


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def validate_bundle(directory: Path, commit: str) -> tuple[dict, list[Path]]:
    if not re.fullmatch(r"[0-9a-f]{40}", commit):
        raise ValueError("A complete lowercase source commit is required.")
    manifest_file = directory / "release-manifest.json"
    if manifest_file.stat().st_size > 128 * 1024:
        raise ValueError("Release manifest is unexpectedly large.")
    manifest = json.loads(manifest_file.read_text(encoding="utf-8-sig"))
    version = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")
    if not version or not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError("The project release version must be major.minor.patch.")
    if (manifest.get("schemaVersion") != 1 or manifest.get("version") != version
            or manifest.get("commit") != commit or manifest.get("runtimeIdentifier") != "win-x64"):
        raise ValueError("Package version, architecture or source commit does not match this build.")
    expected_packages = {
        f"Win11Cleaner-{version}-win-x64-portable.zip": True,
        f"Win11Cleaner-{version}-win-x64-framework-dependent.zip": False,
    }
    packages = manifest.get("packages")
    if not isinstance(packages, list) or len(packages) != 2:
        raise ValueError("Exactly two verified package variants are required.")
    seen: set[str] = set()
    for package in packages:
        name = package.get("fileName")
        if name not in expected_packages or name in seen:
            raise ValueError("Unexpected or duplicate package name.")
        seen.add(name)
        if package.get("selfContained") is not expected_packages[name]:
            raise ValueError("Package runtime mode does not match its name.")
        file = directory / name
        if file.is_symlink() or not file.is_file() or file.stat().st_size != package.get("bytes"):
            raise ValueError(f"Package size or file type mismatch: {name}")
        if not re.fullmatch(r"[0-9a-f]{64}", package.get("sha256", "")) or digest(file) != package["sha256"]:
            raise ValueError(f"Package checksum mismatch: {name}")
    checksum_file = directory / "SHA256SUMS.txt"
    if checksum_file.stat().st_size > 4096:
        raise ValueError("Checksum list is unexpectedly large.")
    sums: dict[str, str] = {}
    for line in checksum_file.read_text(encoding="utf-8-sig").splitlines():
        match = re.fullmatch(r"([0-9a-fA-F]{64})  ([A-Za-z0-9._-]+)", line)
        if not match or match[2] in sums:
            raise ValueError("Malformed or duplicate checksum entry.")
        sums[match[2]] = match[1].lower()
    if set(sums) != set(expected_packages) | {manifest_file.name}:
        raise ValueError("The checksum list must cover both packages and the manifest.")
    for name, expected in sums.items():
        file = directory / name
        if file.is_symlink() or digest(file) != expected:
            raise ValueError(f"Bundle checksum mismatch: {name}")
    files = [directory / name for name in sorted(expected_packages)] + [manifest_file, checksum_file]
    if {file.name for file in directory.iterdir()} != {file.name for file in files}:
        raise ValueError("Unexpected extra files in the release artifact.")
    return manifest, files


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        # The upload URL must stay on GitHub; never forward credentials to a redirect.
        return None


def publish(manifest: dict, files: list[Path], commit: str) -> None:
    if (os.environ.get("GITHUB_REPOSITORY", "").casefold() != REPOSITORY.casefold()
            or os.environ.get("GITHUB_EVENT_NAME") != "push"
            or os.environ.get("GITHUB_REF") != "refs/heads/main"
            or os.environ.get("GITHUB_SHA") != commit):
        raise ValueError("Publishing is restricted to this repository's verified main push.")
    token = os.environ.get("GITHUB_TOKEN")
    if not token:
        raise ValueError("The release job did not supply its scoped GitHub token.")
    opener = build_opener(NoRedirect())

    def request(url: str, *, method: str = "GET", data=None, headers=None, missing_ok=False):
        parsed = urlsplit(url)
        if parsed.scheme != "https" or parsed.netloc not in {"api.github.com", "uploads.github.com"}:
            raise ValueError("Unexpected GitHub endpoint.")
        request_headers = {
            "Authorization": f"Bearer {token}", "Accept": "application/vnd.github+json",
            "X-GitHub-Api-Version": "2022-11-28", "User-Agent": "Win11Cleaner-release",
        }
        if headers:
            request_headers.update(headers)
        if isinstance(data, dict):
            data = json.dumps(data).encode("utf-8")
            request_headers["Content-Type"] = "application/json"
        try:
            with opener.open(Request(url, data=data, method=method, headers=request_headers), timeout=60) as response:
                payload = response.read(2 * 1024 * 1024 + 1)
                if len(payload) > 2 * 1024 * 1024:
                    raise ValueError("Unexpectedly large release API response.")
                return json.loads(payload) if payload else None
        except HTTPError as error:
            if missing_ok and error.code == 404:
                return None
            raise RuntimeError(f"GitHub {method} request failed with HTTP {error.code}; no existing release was replaced.") from None

    base = f"https://api.github.com/repos/{REPOSITORY}"
    tag = "v" + manifest["version"]
    head = request(base + "/git/ref/heads/main")
    if head["object"]["sha"] != commit:
        print("A newer main commit exists. Its verified workflow will handle publication.")
        return
    existing = request(base + "/releases/tags/" + quote(tag, safe=""), missing_ok=True)
    if existing:
        if existing["draft"]:
            raise RuntimeError("An unfinished release draft already exists. It was preserved for review.")
        print(f"Published release {tag} already exists and remains unchanged.")
        return
    # Drafts need not have created their tag yet. Check them before creating anything.
    for page in range(1, 21):
        releases = request(base + f"/releases?per_page=100&page={page}")
        if any(release["tag_name"] == tag for release in releases):
            raise RuntimeError("A release or draft already uses this version. It was preserved.")
        if len(releases) < 100:
            break
    else:
        raise RuntimeError("Release inventory limit reached; no publication attempted.")
    if request(base + "/git/ref/tags/" + quote(tag, safe=""), missing_ok=True):
        print(f"Tag {tag} already exists and remains unchanged. No release was created.")
        return
    tag_ref = "refs/tags/" + tag

    def is_source_tag(value) -> bool:
        return (isinstance(value, dict) and value.get("ref") == tag_ref
                and isinstance(value.get("object"), dict)
                and value["object"].get("type") == "commit"
                and value["object"].get("sha") == commit)

    # Creating a missing ref is atomic; GitHub rejects an existing ref. In contrast,
    # target_commitish on a release is ignored if another writer created its tag.
    # Never update or force an existing tag, including on a conflicting retry.
    created_tag = request(base + "/git/refs", method="POST", data={"ref": tag_ref, "sha": commit})
    if not is_source_tag(created_tag):
        raise RuntimeError("The new tag could not be confirmed at the verified source commit. It was preserved; no release was created.")
    notes = (
        "## Win11 Cleaner " + manifest["version"] + "\n\n"
        "**Empfohlen:** `" + next(file.name for file in files if file.name.endswith("-portable.zip")) + "` herunterladen, vollständig entpacken und `Win11Cleaner.exe` öffnen. Keine Installation und keine separate .NET-Laufzeit nötig.\n\n"
        "Die kleinere `framework-dependent`-Variante benötigt die .NET 10 Desktop Runtime für Windows x64.\n\n"
        "Native deutsche Oberfläche, bestätigte Speicherbereinigung, rücknehmbare Hintergrundprofile, gesicherte Autostartverwaltung und lokaler Verlauf. Keine Lüftersteuerung; keine garantierten FPS- oder Temperaturgewinne.\n\n"
        "Die EXE ist nicht mit einem Herausgeberzertifikat signiert. Herkunft und SHA-256-Prüfsumme lassen sich anhand dieser Release-Dateien prüfen.\n\n"
        f"[Anleitung](https://github.com/{REPOSITORY}/blob/{tag}/docs/user-guide.md) · "
        f"[Änderungen](https://github.com/{REPOSITORY}/blob/{tag}/CHANGELOG.md)\n\n"
        f"Quellstand: `{commit}`. Die Pakete wurden nach erfolgreichem Build, Kern-/Windows-Tests und Startprüfung der entpackten EXE erzeugt."
    )
    release = request(base + "/releases", method="POST", data={
        "tag_name": tag, "target_commitish": commit, "name": "Win11 Cleaner " + manifest["version"],
        "body": notes, "draft": True, "prerelease": False,
    })
    upload_url = release["upload_url"].split("{", 1)[0]
    for file in files:
        mime = "application/zip" if file.suffix == ".zip" else "application/json" if file.suffix == ".json" else "text/plain"
        with file.open("rb") as stream:
            asset = request(upload_url + "?" + urlencode({"name": file.name}), method="POST", data=stream,
                headers={"Content-Type": mime, "Content-Length": str(file.stat().st_size)})
        if asset.get("state") != "uploaded" or asset.get("size") != file.stat().st_size:
            raise RuntimeError("Asset upload was not confirmed. The release remains an unpublished draft.")
        if asset.get("digest") and asset["digest"] != "sha256:" + digest(file):
            raise RuntimeError("Uploaded asset checksum differs. The release remains an unpublished draft.")
        print("Uploaded and verified " + file.name)
    current_tag = request(base + "/git/ref/tags/" + quote(tag, safe=""), missing_ok=True)
    if not is_source_tag(current_tag):
        raise RuntimeError("The release tag no longer identifies the verified source commit. The tag was not changed and the release remains an unpublished draft.")
    completed = request(base + f"/releases/{release['id']}", method="PATCH", data={"draft": False, "make_latest": "true"})
    if completed.get("draft") or len(completed.get("assets", [])) != len(files):
        raise RuntimeError("Release publication could not be confirmed.")
    print("Published " + completed["html_url"])


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--directory", type=Path, required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--publish", action="store_true")
    args = parser.parse_args()
    manifest, files = validate_bundle(args.directory.resolve(), args.commit)
    print(f"Verified {len(files)} release files for {manifest['version']} at {args.commit}.")
    if args.publish:
        publish(manifest, files, args.commit)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, RuntimeError, OSError, KeyError, TypeError) as error:
        print("Release validation/publication failed: " + str(error), file=sys.stderr)
        sys.exit(1)
