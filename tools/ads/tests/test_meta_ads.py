"""tools/ads/meta_ads.py against a fake Graph API: the plan's checks, launching paused and by name, and the money moves
refusing without a written approval or past the caps.

    python -m unittest discover -s tools/ads/tests
"""

import io
import sys
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import meta_ads as M  # noqa: E402

ENV = {"META_ADS_TOKEN": "t", "META_AD_ACCOUNT_ID": "123", "META_PAGE_ID": "page1", "META_DATASET_ID": "ds1",
       "META_ADS_MAX_DAILY_USD": "20"}


class FakeGraph(M.Graph):
    def __init__(self, gets=None):
        super().__init__("t", opener=None)
        self.gets = gets or {}
        self.n = 0

    def get(self, path, **params):
        return self.gets.get(path, {"data": []})

    def post(self, path, **params):
        self.posts.append((path, params))
        self.n += 1
        return {"id": f"id{self.n}"}


def plan(**over):
    p = {
        "campaign": {"name": "NoteFusion | Sign-ups | NG | 2026-11", "objective": "OUTCOME_LEADS", "special_category": []},
        "adset": [{"name": "Prospecting · NG", "daily_budget_usd": 10, "countries": ["NG"], "optimise_for": "CompleteRegistration"}],
        "ad": [{"name": "V1 · hum to solfa", "type": "video", "video_url": "https://media.example/v1.mp4",
                "text": "Hum a hymn, get the solfa.", "link": "https://notefusion.studio/tools/hum-to-sheet-music"}],
    }
    p.update(over)
    return p


def run(argv, graph, env=ENV):
    out, err = io.StringIO(), io.StringIO()
    with redirect_stdout(out), redirect_stderr(err):
        code = M.main(argv, env=env, graph=graph)
    return code, out.getvalue(), err.getvalue()


class PlanChecks(unittest.TestCase):
    def test_a_good_plan_passes(self):
        self.assertEqual(M.check(plan(), M.Config.from_env(ENV)), [])

    def test_a_plan_says_everything_wrong_with_it(self):
        bad = plan(campaign={"name": "x", "objective": "OUTCOME_LEADS"},
                   adset=[{"name": "a", "daily_budget_usd": 25, "countries": [], "optimise_for": "Clicks"}],
                   ad=[{"name": "b", "type": "video", "text": "", "link": "https://example.com"}])
        errors = " ".join(M.check(bad, M.Config.from_env(ENV)))
        for words in ("special_category", "countries is empty", "optimise_for", "over the cap", "text is missing",
                      "notefusion.studio", "video_url"):
            self.assertIn(words, errors)

    def test_a_conversion_campaign_needs_the_dataset(self):
        env = dict(ENV, META_DATASET_ID="")
        self.assertIn("META_DATASET_ID", " ".join(M.check(plan(), M.Config.from_env(env))))

    def test_links_carry_utm_tags_for_the_sites_own_traffic_page(self):
        link = M.tagged("https://notefusion.studio/tools/x", "Camp 1", "V1")
        self.assertIn("utm_source=facebook", link)
        self.assertIn("utm_campaign=Camp+1", link)


class Launching(unittest.TestCase):
    def test_checking_creates_nothing(self):
        g = FakeGraph()
        M.launch(g, M.Config.from_env(ENV), plan(), create=False, approval=None)
        self.assertEqual(g.posts, [])

    def test_creating_wants_an_approval_and_makes_everything_paused(self):
        g = FakeGraph()
        with self.assertRaises(M.AdsError):
            M.launch(g, M.Config.from_env(ENV), plan(), create=True, approval=None)
        self.assertEqual(g.posts, [])

        with redirect_stdout(io.StringIO()):
            M.launch(g, M.Config.from_env(ENV), plan(), create=True, approval="Francis: ok launch-01, 2 Nov")
        made = [p for p in g.posts if "status" in p[1]]
        self.assertTrue(made)
        self.assertTrue(all(p[1]["status"] == "PAUSED" for p in made))
        adset = next(p[1] for p in g.posts if p[0] == "act_123/adsets")
        self.assertEqual(adset["daily_budget"], 1000)   # cents, in the account's dollars
        self.assertEqual(adset["promoted_object"], {"pixel_id": "ds1", "custom_event_type": "COMPLETE_REGISTRATION"})
        self.assertEqual(adset["optimization_goal"], "OFFSITE_CONVERSIONS")

    def test_what_exists_by_name_is_reused_not_made_twice(self):
        g = FakeGraph({"act_123/campaigns": {"data": [{"id": "c9", "name": "NoteFusion | Sign-ups | NG | 2026-11", "effective_status": "PAUSED"}]}})
        with redirect_stdout(io.StringIO()):
            M.launch(g, M.Config.from_env(ENV), plan(), create=True, approval="Francis: ok launch-01, 2 Nov")
        self.assertNotIn("act_123/campaigns", [p[0] for p in g.posts])


class MoneyMoves(unittest.TestCase):
    def test_switching_on_wants_an_approval(self):
        g = FakeGraph()
        code, _, err = run(["activate", "c1"], g)
        self.assertEqual((code, g.posts), (2, []))
        self.assertIn("--approved", err)
        code, out, _ = run(["activate", "c1", "--approved", "Francis: switch on launch-01"], g)
        self.assertEqual((code, g.posts), (0, [("c1", {"status": "ACTIVE"})]))
        self.assertIn("APPROVED: Francis", out)

    def test_a_raise_is_at_most_twenty_percent_and_the_total_stays_under_the_cap(self):
        gets = {"s1": {"daily_budget": "1000"},
                "act_123/adsets": {"data": [{"id": "s1", "daily_budget": "1000", "effective_status": "ACTIVE"},
                                            {"id": "s2", "daily_budget": "800", "effective_status": "ACTIVE"}]}}
        g = FakeGraph(gets)
        self.assertEqual(run(["budget", "s1", "13", "--approved", "Francis: raise"], g)[0], 2)   # +30%
        self.assertEqual(run(["budget", "s1", "12", "--approved", "Francis: raise"], g)[0], 0)   # +20%, total $20
        self.assertEqual(g.posts, [("s1", {"daily_budget": 1200})])
        g2 = FakeGraph(dict(gets, **{"act_123/adsets": {"data": [{"id": "s1", "daily_budget": "1000", "effective_status": "ACTIVE"},
                                                                  {"id": "s2", "daily_budget": "900", "effective_status": "ACTIVE"}]}}))
        code, _, err = run(["budget", "s1", "12", "--approved", "Francis: raise"], g2)   # total $21
        self.assertEqual(code, 2)
        self.assertIn("over the cap", err)

    def test_no_token_is_a_plain_refusal(self):
        code, _, err = run(["status"], FakeGraph(), env={})
        self.assertEqual(code, 2)
        self.assertIn("META_ADS_TOKEN", err)


if __name__ == "__main__":
    unittest.main()
