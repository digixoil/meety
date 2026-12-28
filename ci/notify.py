#!/usr/bin/env python3
"""Posts the outcome of a pipeline to a Nexus channel through its webhook.

  python3 ci/notify.py STATUS [WHAT]

STATUS is success or failure; WHAT names the pipeline, such as "CI" or "Publish". The webhook
address comes from NEXUS_NOTIFICATION_URL and is never printed. Without it nothing is sent. A
failure to send is reported and ignored: a notification never fails the pipeline.
Reads the variables of Woodpecker or of GitHub Actions.
"""

import json
import os
import sys
import urllib.request
import uuid


def env(*names: str) -> str:
    for name in names:
        value = os.environ.get(name, "").strip()
        if value:
            return value
    return ""


def message(status: str, what: str) -> str:
    github = env("GITHUB_ACTIONS") == "true"
    if github:
        repo = env("GITHUB_REPOSITORY").split("/")[-1]
        ref = env("GITHUB_REF_NAME")
        sha = env("GITHUB_SHA")[:8]
        server = env("GITHUB_SERVER_URL") or "https://github.com"
        link = f"{server}/{env('GITHUB_REPOSITORY')}/actions/runs/{env('GITHUB_RUN_ID')}"
        title = env("NOTIFY_COMMIT_MESSAGE")
        kind = "tag" if env("GITHUB_REF_TYPE") == "tag" else env("GITHUB_EVENT_NAME")
    else:
        repo = env("CI_REPO_NAME")
        ref = env("CI_COMMIT_TAG", "CI_COMMIT_SOURCE_BRANCH", "CI_COMMIT_BRANCH")
        sha = env("CI_COMMIT_SHA")[:8]
        link = env("CI_PIPELINE_URL", "CI_PIPELINE_FORGE_URL")
        title = env("CI_COMMIT_MESSAGE")
        kind = env("CI_PIPELINE_EVENT")
    title = title.splitlines()[0] if title else ""
    passed = status == "success"
    mark = "✅" if passed else "❌"
    outcome = "passed" if passed else "failed"
    head = f"{mark} **{repo}** {what} {outcome} on `{ref}`" + (f" ({kind})" if kind else "")
    lines = [head]
    if title or sha:
        lines.append(f"`{sha}` {title[:200]}".strip())
    if link:
        lines.append(f"[Open the pipeline]({link})")
    return "\n".join(lines)


def main() -> int:
    status = sys.argv[1].lower() if len(sys.argv) > 1 else "success"
    what = sys.argv[2] if len(sys.argv) > 2 else "CI"
    address = env("NEXUS_NOTIFICATION_URL")
    if not address:
        print("No notification address; nothing sent.")
        return 0
    body = json.dumps({"text": message(status, what), "requestId": str(uuid.uuid4())}).encode()
    request = urllib.request.Request(address, data=body, method="POST",
                                     headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(request, timeout=15) as answer:
            print(f"Notification sent ({answer.status}).")
    except Exception as error:  # Never fail the pipeline, never print the address.
        reason = getattr(error, "code", None) or type(error).__name__
        print(f"Notification not sent: {reason}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
