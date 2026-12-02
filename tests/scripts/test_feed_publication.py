"""The release asset controls Pages publication; registry status is independent."""

import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location(
    "feed_gate", Path(__file__).resolve().parents[2] / "tools/scripts/should-publish-feed.py")
gate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gate)

REPOSITORY = "SkyCD/SkyCD.Plugin.Feature.MotionDetector"
EVENT = {"action": "completed", "workflow_run": {
    "event": "push", "conclusion": "failure", "head_repository": {"full_name": REPOSITORY},
}}


class FeedPublicationTests(unittest.TestCase):
    def test_published_release_deploys_when_mirror_fails(self):
        jobs = [{"jobs": [{"name": "release", "conclusion": "success"},
                          {"name": "mirror", "conclusion": "failure"}]}]
        self.assertTrue(gate.should_publish(EVENT, jobs, REPOSITORY))

    def test_successful_branch_run_does_not_deploy(self):
        event = copy.deepcopy(EVENT)
        event["workflow_run"].update(conclusion="success", head_branch="v3.0.2")
        self.assertFalse(gate.should_publish(event, [
            {"jobs": [{"name": "release", "conclusion": "skipped"}]}], REPOSITORY))

    def test_failed_or_missing_release_does_not_deploy(self):
        for conclusion in ("failure", "cancelled", "skipped", None):
            with self.subTest(conclusion=conclusion):
                self.assertFalse(gate.should_publish(EVENT, [
                    {"jobs": [{"name": "release", "conclusion": conclusion}]}], REPOSITORY))
        self.assertFalse(gate.should_publish(EVENT, [], REPOSITORY))

    def test_manual_mirroring_does_not_deploy(self):
        event = copy.deepcopy(EVENT)
        event["workflow_run"]["event"] = "workflow_dispatch"
        self.assertFalse(gate.should_publish(event, [
            {"jobs": [{"name": "release", "conclusion": "success"}]}], REPOSITORY))

    def test_foreign_repository_does_not_deploy(self):
        self.assertFalse(gate.should_publish(EVENT, [
            {"jobs": [{"name": "release", "conclusion": "success"}]}], "other/repository"))

    def test_release_job_on_later_page_deploys(self):
        self.assertTrue(gate.should_publish(EVENT, [{"jobs": []},
            {"jobs": [{"name": "release", "conclusion": "success"}]}], REPOSITORY))


if __name__ == "__main__":
    unittest.main(verbosity=2)
