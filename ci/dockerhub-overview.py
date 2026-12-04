#!/usr/bin/env python3
"""Sets the Docker Hub overview of the image repository to deploy/dockerhub/README.md.

The file in the source repository is the only copy: edit it there, never on Docker Hub, which this
script overwrites. Uses the Docker Hub API with a personal access token (it needs the
"Read, Write, Delete" scope to change a repository's description).

Usage: ci/dockerhub-overview.py [--dry-run] [git-tag]   (a pre-release tag changes nothing)
Environment: DOCKERHUB_USERNAME, DOCKERHUB_TOKEN, DOCKERHUB_REPOSITORY (default russlank/meety).
Only the Python standard library; no third-party packages.
"""

import json
import os
import sys
import urllib.error
import urllib.request
from pathlib import Path

API = "https://hub.docker.com/v2"
LIMIT = 25000  # characters Docker Hub accepts in a full description
README = Path(__file__).resolve().parent.parent / "deploy" / "dockerhub" / "README.md"


def call(method: str, url: str, body: dict, token: str | None = None) -> dict:
    headers = {"Content-Type": "application/json", "Accept": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    request = urllib.request.Request(
        url, data=json.dumps(body).encode(), headers=headers, method=method
    )
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.loads(response.read() or b"{}")
    except urllib.error.HTTPError as error:
        # The answer names the problem (scope, size); it never contains the token.
        detail = error.read().decode(errors="replace")[:300]
        sys.exit(f"{method} {url}: HTTP {error.code} {detail}")


def main() -> None:
    args = sys.argv[1:]
    dry_run = "--dry-run" in args
    tag = next((arg for arg in args if not arg.startswith("--")), "")
    if "-" in tag:
        print(f"pre-release {tag}: Docker Hub overview unchanged")
        return
    repository = os.environ.get("DOCKERHUB_REPOSITORY", "russlank/meety")
    overview = README.read_text(encoding="utf-8")
    if not overview.strip():
        sys.exit(f"{README} is empty")
    if len(overview) > LIMIT:
        sys.exit(f"{README} has {len(overview)} characters; Docker Hub accepts {LIMIT}")
    if dry_run:
        print(f"would set the overview of {repository} ({len(overview)} characters)")
        return

    username = os.environ.get("DOCKERHUB_USERNAME")
    secret = os.environ.get("DOCKERHUB_TOKEN")
    if not username or not secret:
        sys.exit("DOCKERHUB_USERNAME and DOCKERHUB_TOKEN are required")
    token = call("POST", f"{API}/auth/token", {"identifier": username, "secret": secret}).get(
        "access_token"
    )
    if not token:
        sys.exit("Docker Hub returned no access token")
    result = call(
        "PATCH", f"{API}/repositories/{repository}/", {"full_description": overview}, token
    )
    if result.get("full_description") != overview:
        sys.exit(f"Docker Hub did not store the overview of {repository}")
    print(f"overview of {repository} set from {README.name} ({len(overview)} characters)")


if __name__ == "__main__":
    main()
