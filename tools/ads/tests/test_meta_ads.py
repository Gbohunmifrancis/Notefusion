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


def wa_plan(**over):
    p = {
        "campaign": {"name": "NoteFusion | WhatsApp chats | NG", "objective": "OUTCOME_ENGAGEMENT", "destination": "whatsapp",
                     "special_category": []},
        "whatsapp": {"number": "+234 915 758 1398", "message": "hi", "greeting": "Welcome to NoteFusion."},
        "adset": [{"name": "Chats · NG", "daily_budget_usd": 5, "countries": ["NG"]}],
        "ad": [{"name": "W1", "type": "image", "image_url": "https://notefusion.studio/assets/og-card.jpg",
                "title": "Hum a tune.", "text": "Send a voice note."},
               {"name": "W2", "type": "video", "video_url": "https://media.example/w2.mp4", "text": "Send a voice note."}],
    }
    p.update(over)
    return p


class WhatsApp(unittest.TestCase):
    def launched(self, p=None, env=ENV):
        g = FakeGraph()
        with redirect_stdout(io.StringIO()):
            M.launch(g, M.Config.from_env(env), p or wa_plan(), create=True, approval="Francis: ok whatsapp-01 paused")
        return g

    def test_a_good_plan_passes_without_a_dataset(self):
        self.assertEqual(M.check(wa_plan(), M.Config.from_env(dict(ENV, META_DATASET_ID=""))), [])

    def test_the_repos_own_plans_pass(self):
        root = Path(__file__).resolve().parents[3] / "ads"
        for name in ("whatsapp-01.toml", "launch-01.toml"):
            p = M.tomllib.loads((root / name).read_text(encoding="utf-8"))
            errors = [x for x in M.check(p, M.Config.from_env(ENV)) if "video_url" not in x]   # launch-01's videos are blanks to fill
            self.assertEqual(errors, [], name)

    def test_the_ad_set_goes_to_whatsapp_for_conversations_with_the_page_and_number(self):
        adset = next(p[1] for p in self.launched().posts if p[0] == "act_123/adsets")
        self.assertEqual(adset["destination_type"], "WHATSAPP")
        self.assertEqual(adset["optimization_goal"], "CONVERSATIONS")
        self.assertEqual(adset["billing_event"], "IMPRESSIONS")
        self.assertEqual(adset["promoted_object"], {"page_id": "page1", "whatsapp_phone_number": "2349157581398"})
        self.assertEqual(adset["daily_budget"], 500)

    def test_the_campaign_is_engagement_and_everything_is_paused(self):
        g = self.launched()
        camp = next(p[1] for p in g.posts if p[0] == "act_123/campaigns")
        self.assertEqual(camp["objective"], "OUTCOME_ENGAGEMENT")
        made = [p for p in g.posts if "status" in p[1]]
        self.assertEqual(len(made), 1 + 1 + 2)   # campaign, ad set, two ads
        self.assertTrue(all(p[1]["status"] == "PAUSED" for p in made))

    def test_the_button_opens_the_chat_with_the_message_typed_in(self):
        creatives = [p[1]["object_story_spec"] for p in self.launched().posts if p[0] == "act_123/adcreatives"]
        image, video = creatives[0]["link_data"], creatives[1]["video_data"]
        cta = {"type": "WHATSAPP_MESSAGE", "value": {"app_destination": "WHATSAPP", "link": "https://api.whatsapp.com/send"}}
        self.assertEqual(image["call_to_action"], cta)
        self.assertEqual(image["link"], "https://api.whatsapp.com/send")   # the creative's link is the button's
        self.assertEqual(image["picture"], "https://notefusion.studio/assets/og-card.jpg")
        self.assertEqual(video["call_to_action"], cta)
        for spec in (image, video):
            self.assertIsInstance(spec["page_welcome_message"], str)   # a JSON object passed as a string
            welcome = M.json.loads(spec["page_welcome_message"])
            self.assertEqual(welcome["text_format"]["customer_action_type"], "autofill_message")
            self.assertEqual(welcome["text_format"]["message"]["autofill_message"]["content"], "hi")
            self.assertEqual(welcome["text_format"]["message"]["text"], "Welcome to NoteFusion.")
        self.assertTrue(all(c["page_id"] == "page1" for c in creatives))
        self.assertNotIn("utm_", M.json.dumps(creatives))

    def test_no_page_or_number_is_refused(self):
        errors = " ".join(M.check(wa_plan(whatsapp={"message": "hi", "greeting": "Hello."}), M.Config.from_env(dict(ENV, META_PAGE_ID=""))))
        self.assertIn("META_PAGE_ID", errors)
        self.assertIn("whatsapp.number", errors)
        self.assertIn("[whatsapp] table", " ".join(M.check(wa_plan(whatsapp=None), M.Config.from_env(ENV))))
        self.assertIn("whatsapp.number", " ".join(M.check(wa_plan(whatsapp={"number": "09157581398", "message": "hi", "greeting": "x"}),
                                                           M.Config.from_env(ENV))))

    def test_what_belongs_to_a_website_plan_is_refused(self):
        bad = wa_plan(campaign={"name": "x", "objective": "OUTCOME_AWARENESS", "destination": "whatsapp", "special_category": []},
                      whatsapp={"number": "+2349157581398", "message": " ", "greeting": ""},
                      adset=[{"name": "a", "daily_budget_usd": 25, "countries": ["NG"], "optimise_for": "CompleteRegistration"}],
                      ad=[{"name": "b", "adset": "a", "type": "image", "image_url": "https://x/y.jpg", "text": "t",
                           "link": "https://notefusion.studio/app", "cta": "SIGN_UP"}])
        errors = " ".join(M.check(bad, M.Config.from_env(ENV)))
        for words in ("OUTCOME_ENGAGEMENT", "whatsapp.message", "whatsapp.greeting", "leave optimise_for out", "leave link out",
                      "WHATSAPP_MESSAGE", "over the cap"):
            self.assertIn(words, errors)
        g = FakeGraph()
        with self.assertRaises(M.AdsError):
            M.launch(g, M.Config.from_env(ENV), bad, create=True, approval="Francis: ok")
        self.assertEqual(g.posts, [])

    def test_an_unknown_destination_is_refused(self):
        p = plan(campaign={"name": "x", "objective": "OUTCOME_LEADS", "destination": "messenger", "special_category": []})
        self.assertIn("campaign.destination", " ".join(M.check(p, M.Config.from_env(ENV))))

    def test_creating_still_wants_an_approval(self):
        g = FakeGraph()
        with self.assertRaises(M.AdsError):
            M.launch(g, M.Config.from_env(ENV), wa_plan(), create=True, approval=None)
        self.assertEqual(g.posts, [])

    def test_a_website_plan_is_built_as_before(self):
        g = FakeGraph()
        with redirect_stdout(io.StringIO()):
            M.launch(g, M.Config.from_env(ENV), plan(), create=True, approval="Francis: ok launch-01, 2 Nov")
        adset = next(p[1] for p in g.posts if p[0] == "act_123/adsets")
        self.assertEqual(adset["destination_type"], "WEBSITE")
        video = next(p[1] for p in g.posts if p[0] == "act_123/adcreatives")["object_story_spec"]["video_data"]
        self.assertEqual(video["call_to_action"]["type"], "SIGN_UP")
        self.assertNotIn("page_welcome_message", video)
        self.assertIn("utm_source=facebook", video["call_to_action"]["value"]["link"])

    def test_numbers_show_chats_only_where_there_are_some(self):
        rows = {"act_123/insights": {"data": [
            {"ad_name": "W1", "spend": "4", "actions": [{"action_type": M.CHATS, "value": "8"}]},
            {"ad_name": "V1", "spend": "2", "actions": []}]}}
        out = io.StringIO()
        with redirect_stdout(out):
            got = M.numbers(FakeGraph(rows), M.Config.from_env(ENV), 7, "ad")
        self.assertEqual((got[0]["chats"], got[0]["cost_per_chat"]), (8, 0.5))
        lines = out.getvalue().splitlines()
        self.assertIn("WhatsApp chats 8 ($0.50 each)", lines[0])
        self.assertNotIn("WhatsApp", lines[1])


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
