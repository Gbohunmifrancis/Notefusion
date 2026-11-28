"""python -m unittest discover -s ops/env"""
import json
import os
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

    def test_a_variable_wins_over_a_secret_of_the_same_name(self):
        values = sync.github_values(json.dumps({"ADS_ENABLED": "false", "github_token": "x"}),
                                    json.dumps({"ADS_ENABLED": "true"}))
        self.assertEqual(sync.plan(self.rows, values)["Ads__Enabled"], "true")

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


if __name__ == "__main__":
    unittest.main()
