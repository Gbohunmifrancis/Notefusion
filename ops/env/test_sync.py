"""python -m unittest discover -s ops/env"""
import os
import re
import unittest

import sync

HERE = os.path.dirname(os.path.abspath(__file__))
# Settings the server owns: never copied from GitHub, so a stale or empty GitHub value cannot freeze, cut off or
# sign out production.
SERVER_OWNED_PREFIXES = ("Database__", "TranscriptionApi__", "Jwt__", "Maintenance__", "RateLimit__", "Geo__")
SERVER_OWNED = {"Sentry__Release", "NF_SENTRY_RELEASE", "GooglePlay__ServiceAccountJson", "NF_API_KEY",
                "NF_CALLBACK_HOSTS", "NF_YTDLP_COOKIES", "GitHub__Repo"}


class Plan(unittest.TestCase):
    rows = [("Email__ApiKey", ["RESEND_API_KEY", "RESEND__APIKEY"]), ("Ads__Enabled", ["ADS_ENABLED"]),
            ("Social__AutomationKey", ["SOCIAL_AUTOMATION_KEY"])]

    def test_the_first_set_name_wins_and_empty_ones_are_left_alone(self):
        values = {"RESEND_API_KEY": "", "RESEND__APIKEY": "from-the-second", "ADS_ENABLED": "  "}
        self.assertEqual(sync.plan(self.rows, values), {"Email__ApiKey": "from-the-second"})

    def test_each_github_name_is_listed_once(self):
        rows = self.rows + [("Other__Key", ["ADS_ENABLED"])]
        self.assertEqual(sync.source_names(rows),
                         ["RESEND_API_KEY", "RESEND__APIKEY", "ADS_ENABLED", "SOCIAL_AUTOMATION_KEY"])

    def test_only_what_differs_is_written_and_nothing_is_deleted(self):
        wanted = {"A": "1", "B": "2"}
        self.assertEqual(sync.changes(wanted, {"A": "1", "B": "old", "C": "kept"}), {"B": "2"})
        self.assertEqual(sync.changes(wanted, {"A": "1", "B": "2"}), {})


class Maps(unittest.TestCase):
    def test_the_maps_read_and_never_name_a_setting_the_server_owns(self):
        for name in ("api.map", "worker.map"):
            rows = sync.read_map(os.path.join(HERE, name))
            self.assertTrue(rows, name)
            for setting, sources in rows:
                self.assertFalse(setting.startswith(SERVER_OWNED_PREFIXES), f"{name}: {setting}")
                self.assertNotIn(setting, SERVER_OWNED, name)
                self.assertTrue(all(s.isupper() or "_" in s for s in sources), f"{name}: {setting}")

    def test_the_api_map_carries_the_meta_and_intercom_settings(self):
        rows = dict(sync.read_map(os.path.join(HERE, "api.map")))
        self.assertEqual(rows["MetaConversions__DatasetId"], ["META_DATASET_ID"])
        self.assertEqual(rows["MetaConversions__AccessToken"], ["META_CAPI_TOKEN"])
        self.assertEqual(rows["Intercom__MessengerSecret"], ["INTERCOM_MESSENGER_SECRET"])
        self.assertEqual(rows["INTERCOM_SECRET_KEY"], ["INTERCOM_SECRET_KEY"])


class Workflow(unittest.TestCase):
    def test_the_deploy_passes_exactly_the_mapped_names_and_never_every_secret(self):
        path = os.path.join(HERE, "..", "..", ".github", "workflows", "railway-deploy.yml")
        with open(path, encoding="utf-8") as handle:
            text = handle.read()
        self.assertNotIn("toJSON(secrets)", text)
        for label, name in (("worker", "worker.map"), ("API", "api.map")):
            step = text.split(f"name: Copy settings from GitHub ({label})", 1)[1].split("run:", 1)[0]
            passed = re.findall(r"^\s+([A-Z0-9_]+): \$\{\{ vars\.([A-Z0-9_]+) \|\| secrets\.([A-Z0-9_]+) \}\}", step, re.M)
            self.assertTrue(all(a == b == c for a, b, c in passed), label)
            expected = sync.source_names(sync.read_map(os.path.join(HERE, name)))
            self.assertEqual([a for a, _, _ in passed], expected, label)


if __name__ == "__main__":
    unittest.main()
