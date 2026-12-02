#!/usr/bin/env python3
"""Decide whether an upstream workflow published a release independently of mirroring."""

import json
import sys


def should_publish(event, job_pages, repository):
    if event.get("action") != "completed":
        return False
    run = event.get("workflow_run", {})
    if run.get("event") != "push" or run.get("head_repository", {}).get("full_name") != repository:
        return False
    # Branch runs skip this tag-only job. A failed registry mirror must not hide
    # the release asset after this job has successfully published or retained it.
    return any(job.get("name") == "release" and job.get("conclusion") == "success"
               for page in job_pages for job in page.get("jobs", []))


if __name__ == "__main__":
    with open(sys.argv[1]) as source:
        event = json.load(source)
    with open(sys.argv[2]) as source:
        pages = json.load(source)
    print("true" if should_publish(event, pages, sys.argv[3]) else "false")
