"""NoteFusion's Meta ads, through the Marketing API: read the account, launch a campaign from a TOML file, and the few moves
that spend money, each only with a written approval.

Run by .github/workflows/meta-ads.yml (the token is a GitHub secret and never leaves it). Standard library only.

    python tools/ads/meta_ads.py status
    python tools/ads/meta_ads.py numbers --days 7 --level ad
    python tools/ads/meta_ads.py launch ads/launch-01.toml                 # checks the plan, creates nothing
    python tools/ads/meta_ads.py launch ads/launch-01.toml --create --approved "Francis: ok, launch-01 paused"
    python tools/ads/meta_ads.py activate <id> --approved "..."            # campaign, ad set or ad
    python tools/ads/meta_ads.py pause <id> --approved "..."
    python tools/ads/meta_ads.py budget <adset_id> <usd/day> --approved "..."

The rules (the skill's, .claude/skills/meta-ads/SKILL.md):
  - Anything that can change what is spent (create, activate, pause, budget) needs --approved with the owner's own words;
    each is printed with them, so the workflow's log is the record. Everything is created PAUSED.
  - A daily budget is at least $1 and the account's active daily total at most META_ADS_MAX_DAILY_USD (default 20); a raise
    is at most +20% at a time. The ad account's own spending limit (set in Ads Manager) stays the last brake.
  - Ads optimise for what the Conversions API reports (the dataset META_DATASET_ID): CompleteRegistration or Purchase.
  - A plan with destination = "whatsapp" is click-to-WhatsApp instead: its ads' button opens a chat with the number in its
    [whatsapp] table (the Page must be linked to that number in Meta), the message typed in for them, and its ad sets
    optimise for conversations started (Meta's CONVERSATIONS), so no dataset or website link is involved. Same rules.

Environment: META_ADS_TOKEN (a system user's token with ads_management), META_AD_ACCOUNT_ID (act_… or the number),
META_PAGE_ID, META_IG_ACTOR_ID (optional), META_DATASET_ID, META_ADS_MAX_DAILY_USD.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import tomllib
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from datetime import date, timedelta
from pathlib import Path

GRAPH = "https://graph.facebook.com/v24.0/"
OBJECTIVES = {"OUTCOME_LEADS", "OUTCOME_SALES", "OUTCOME_TRAFFIC", "OUTCOME_AWARENESS"}
# What the Conversions API sends, as Meta's custom_event_type for an ad set's promoted object.
EVENTS = {"CompleteRegistration": "COMPLETE_REGISTRATION", "Purchase": "PURCHASE", "InitiateCheckout": "INITIATED_CHECKOUT"}
SITE = "https://notefusion.studio/"
# Click-to-WhatsApp (developers.facebook.com/docs/marketing-api/ad-creative/messaging-ads/click-to-whatsapp): the objectives
# that may send people to a WhatsApp chat, each optimising for CONVERSATIONS; the creative's link and its button's link are
# this address, and the button is WHATSAPP_MESSAGE with app_destination WHATSAPP.
WHATSAPP_OBJECTIVES = {"OUTCOME_ENGAGEMENT", "OUTCOME_LEADS", "OUTCOME_SALES", "OUTCOME_TRAFFIC"}
WHATSAPP_SEND = "https://api.whatsapp.com/send"
CHATS = "onsite_conversion.messaging_conversation_started_7d"   # Ads Action Stats: "Messaging Conversations Started"
MIN_DAILY_USD = 1.0
MAX_RAISE = 1.20


class AdsError(Exception):
    """A refusal or Meta's error, said plainly; the script exits with it."""


@dataclass
class Config:
    token: str
    account: str
    page: str
    ig: str | None
    dataset: str | None
    max_daily: float

    @staticmethod
    def from_env(env: dict[str, str]) -> "Config":
        token = env.get("META_ADS_TOKEN", "").strip()
        account = env.get("META_AD_ACCOUNT_ID", "").strip()
        if not token or not account:
            raise AdsError("Set META_ADS_TOKEN (secret) and META_AD_ACCOUNT_ID (variable).")
        if not account.startswith("act_"):
            account = "act_" + account
        return Config(token, account, env.get("META_PAGE_ID", "").strip(), env.get("META_IG_ACTOR_ID", "").strip() or None,
                      env.get("META_DATASET_ID", "").strip() or None, float(env.get("META_ADS_MAX_DAILY_USD") or 20))


class Graph:
    """The Graph API: GET and POST with the token, Meta's own error message on a refusal."""

    def __init__(self, token: str, opener=urllib.request.urlopen):
        self.token = token
        self.open = opener
        self.posts: list[tuple[str, dict]] = []

    def _call(self, method: str, path: str, params: dict) -> dict:
        params = {k: (json.dumps(v) if isinstance(v, (dict, list)) else v) for k, v in params.items() if v is not None}
        params["access_token"] = self.token
        data = None
        url = GRAPH + path
        if method == "GET":
            url += "?" + urllib.parse.urlencode(params)
        else:
            data = urllib.parse.urlencode(params).encode()
        try:
            with self.open(urllib.request.Request(url, data=data, method=method), timeout=60) as r:
                return json.loads(r.read() or b"{}")
        except urllib.error.HTTPError as e:
            try:
                msg = json.loads(e.read()).get("error", {}).get("error_user_msg") or "Meta refused the request."
            except Exception:  # noqa: BLE001 — an unreadable error body is still a refusal
                msg = "Meta refused the request."
            raise AdsError(f"{method} {path.split('?')[0]}: {msg}") from None

    def get(self, path: str, **params) -> dict:
        return self._call("GET", path, params)

    def post(self, path: str, **params) -> dict:
        self.posts.append((path, params))
        return self._call("POST", path, params)


def usd(cents) -> str:
    return f"${int(cents or 0) / 100:,.2f}"


def approved(text: str | None, what: str) -> None:
    """A move that can change what is spent goes only with the owner's own words."""
    if not text or len(text.strip()) < 5:
        raise AdsError(f"{what} changes what is spent: run it again with --approved \"<the owner's own words, who and when>\".")
    print(f"APPROVED: {text.strip()}")


# ── Reading ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

def status(g: Graph, c: Config) -> None:
    a = g.get(c.account, fields="name,currency,account_status,amount_spent,spend_cap,balance")
    print(f"{a.get('name')} · {a.get('currency')} · status {a.get('account_status')} · spent {usd(a.get('amount_spent'))}"
          f" · spending limit {usd(a.get('spend_cap')) if a.get('spend_cap') not in (None, '0') else 'none (set one in Ads Manager)'}")
    for camp in g.get(c.account + "/campaigns", fields="id,name,objective,effective_status", limit=100).get("data", []):
        print(f"- {camp['name']} [{camp['objective']}] {camp['effective_status']} {camp['id']}")
        for s in g.get(camp["id"] + "/adsets", fields="id,name,daily_budget,effective_status", limit=100).get("data", []):
            print(f"    · {s['name']} {usd(s.get('daily_budget'))}/day {s['effective_status']} {s['id']}")
            for ad in g.get(s["id"] + "/ads", fields="id,name,effective_status", limit=100).get("data", []):
                print(f"        ▸ {ad['name']} {ad['effective_status']} {ad['id']}")


def count(actions: list[dict] | None, kind: str) -> float:
    return sum(float(x.get("value", 0)) for x in actions or [] if x.get("action_type") in (kind, f"offsite_conversion.fb_pixel_{kind}"))


def numbers(g: Graph, c: Config, days: int, level: str) -> list[dict]:
    today = date.today()
    rows = g.get(c.account + "/insights", level=level,
                 time_range={"since": (today - timedelta(days=days)).isoformat(), "until": (today - timedelta(days=1)).isoformat()},
                 fields=f"{level}_name,spend,impressions,clicks,ctr,cpm,frequency,actions,action_values", limit=200).get("data", [])
    out = []
    for r in rows:
        spend = float(r.get("spend", 0))
        signups = count(r.get("actions"), "complete_registration")
        purchases = count(r.get("actions"), "purchase")
        revenue = count(r.get("action_values"), "purchase")
        chats = sum(float(x.get("value", 0)) for x in r.get("actions") or [] if x.get("action_type") == CHATS)
        out.append({
            "name": r.get(f"{level}_name"), "spend": spend, "impressions": int(r.get("impressions", 0)),
            "ctr": float(r.get("ctr", 0)), "cpm": float(r.get("cpm", 0)), "frequency": float(r.get("frequency", 0)),
            "signups": signups, "cost_per_signup": spend / signups if signups else None,
            "purchases": purchases, "revenue": revenue, "roas": revenue / spend if spend else None,
            "chats": chats, "cost_per_chat": spend / chats if chats else None,
        })
    for o in out:
        cps = f"${o['cost_per_signup']:.2f}" if o["cost_per_signup"] is not None else "—"
        roas = f"{o['roas']:.2f}x" if o["roas"] is not None else "—"
        chats = f" · WhatsApp chats {o['chats']:.0f} (${o['cost_per_chat']:.2f} each)" if o["chats"] else ""
        print(f"{o['name']}: ${o['spend']:.2f} · {o['impressions']} impr · CTR {o['ctr']:.2f}% · CPM ${o['cpm']:.2f} · "
              f"freq {o['frequency']:.1f} · sign-ups {o['signups']:.0f} ({cps} each) · purchases {o['purchases']:.0f} · ROAS {roas}"
              f"{chats}")
    return out


# ── Launching ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

def check(plan: dict, c: Config) -> list[str]:
    """Everything wrong with a launch plan, in plain words; empty when it may be created."""
    e: list[str] = []
    camp = plan.get("campaign", {})
    whatsapp = destination(plan) == "whatsapp"
    if not camp.get("name"):
        e.append("campaign.name is missing.")
    if destination(plan) not in ("website", "whatsapp"):
        e.append("campaign.destination must be website (the default) or whatsapp.")
    allowed = WHATSAPP_OBJECTIVES if whatsapp else OBJECTIVES
    if camp.get("objective") not in allowed:
        e.append(f"campaign.objective must be one of {', '.join(sorted(allowed))}.")
    if whatsapp:
        e.extend(check_whatsapp(plan))
    if "special_category" not in camp:
        e.append("campaign.special_category must be written out, even as [] (NoteFusion's ads have none).")
    sets = plan.get("adset", [])
    if not sets:
        e.append("At least one [[adset]].")
    total = 0.0
    for s in sets:
        b = float(s.get("daily_budget_usd", 0))
        total += b
        if b < MIN_DAILY_USD:
            e.append(f"adset {s.get('name')!r}: daily_budget_usd under ${MIN_DAILY_USD:.0f}.")
        if not s.get("countries"):
            e.append(f"adset {s.get('name')!r}: countries is empty.")
        event = s.get("optimise_for")
        if whatsapp:
            if event is not None:
                e.append(f"adset {s.get('name')!r}: a WhatsApp ad set optimises for conversations started; leave optimise_for out.")
        elif camp.get("objective") in ("OUTCOME_LEADS", "OUTCOME_SALES"):
            if event not in EVENTS:
                e.append(f"adset {s.get('name')!r}: optimise_for must be one of {', '.join(EVENTS)} (what the Conversions API sends).")
            if not c.dataset:
                e.append("Set META_DATASET_ID: a conversion campaign optimises for the Conversions API's events.")
    if total > c.max_daily:
        e.append(f"The plan's ${total:.0f}/day is over the cap ${c.max_daily:.0f}/day (META_ADS_MAX_DAILY_USD).")
    names = {s.get("name") for s in sets}
    for ad in plan.get("ad", []):
        if not ad.get("text"):
            e.append(f"ad {ad.get('name')!r}: text is missing.")
        if whatsapp:
            if "link" in ad:
                e.append(f"ad {ad.get('name')!r}: a WhatsApp ad opens the chat, not a page; leave link out.")
            if ad.get("cta", "WHATSAPP_MESSAGE") != "WHATSAPP_MESSAGE":
                e.append(f"ad {ad.get('name')!r}: a WhatsApp ad's cta is WHATSAPP_MESSAGE (or leave it out).")
        elif not str(ad.get("link", "")).startswith(SITE):
            e.append(f"ad {ad.get('name')!r}: link must be a page on {SITE} (where the Conversions API sees the click).")
        if ad.get("type") == "video" and not str(ad.get("video_url", "")).startswith("https://"):
            e.append(f"ad {ad.get('name')!r}: a video ad needs video_url (https; e.g. a promo video's file on R2).")
        if ad.get("type") == "image" and not str(ad.get("image_url", "")).startswith("https://"):
            e.append(f"ad {ad.get('name')!r}: an image ad needs image_url (https).")
        if ad.get("type") not in ("video", "image"):
            e.append(f"ad {ad.get('name')!r}: type must be video or image.")
        if ad.get("adset", sets[0].get("name") if sets else None) not in names:
            e.append(f"ad {ad.get('name')!r}: its adset is not in the plan.")
    if not c.page:
        e.append("Set META_PAGE_ID: ads run as NoteFusion's Facebook Page.")
    return e


def destination(plan: dict) -> str:
    return str(plan.get("campaign", {}).get("destination", "website")).strip().lower()


def whatsapp_digits(number) -> str:
    """The number as Meta's promoted object takes it (a numeric string): digits only, country code first."""
    return "".join(ch for ch in str(number or "") if ch.isdigit())


def check_whatsapp(plan: dict) -> list[str]:
    """A click-to-WhatsApp plan's own table: the number the chat opens with and the message typed in for them."""
    wa = plan.get("whatsapp")
    if not isinstance(wa, dict):
        return ["A WhatsApp plan needs a [whatsapp] table: number, message and greeting."]
    e: list[str] = []
    if not str(wa.get("number", "")).strip().startswith("+") or not 8 <= len(whatsapp_digits(wa.get("number"))) <= 15:
        e.append("whatsapp.number must be the WhatsApp Business number in full, + and country code first (e.g. +234...).")
    if not str(wa.get("message", "")).strip():
        e.append("whatsapp.message is missing: what the chat opens with, typed in for them (e.g. \"hi\").")
    if not str(wa.get("greeting", "")).strip():
        e.append("whatsapp.greeting is missing: the line the chat shows from NoteFusion before they send.")
    return e


def welcome(wa: dict) -> str:
    """page_welcome_message, a JSON object passed as a string: the greeting, with the message typed in for them."""
    return json.dumps({
        "type": "VISUAL_EDITOR", "version": 2, "landing_screen_type": "welcome_message", "media_type": "text",
        "text_format": {"customer_action_type": "autofill_message",
                        "message": {"autofill_message": {"content": wa["message"].strip()}, "text": wa["greeting"].strip()}},
    })


def tagged(link: str, campaign: str, ad: str) -> str:
    """The ad's link with utm tags, so the site's own Traffic page shows the ad too."""
    sep = "&" if "?" in link else "?"
    q = urllib.parse.urlencode({"utm_source": "facebook", "utm_medium": "paid_social", "utm_campaign": campaign, "utm_content": ad})
    return f"{link}{sep}{q}"


def launch(g: Graph, c: Config, plan: dict, create: bool, approval: str | None) -> dict:
    errors = check(plan, c)
    if errors:
        raise AdsError("The plan can't be launched:\n  - " + "\n  - ".join(errors))
    camp = plan["campaign"]
    total = sum(float(s["daily_budget_usd"]) for s in plan["adset"])
    whatsapp = destination(plan) == "whatsapp"
    to = f" · to WhatsApp +{whatsapp_digits(plan['whatsapp']['number'])}" if whatsapp else ""
    print(f"OK: {camp['name']} · {len(plan['adset'])} ad set(s) · {len(plan.get('ad', []))} ad(s) · ${total:.2f}/day{to} · created PAUSED")
    if not create:
        print("Checked only: nothing created (add --create with --approved to create it, paused).")
        return {}
    approved(approval, "Creating a campaign")
    ids: dict = {"adset": {}, "ad": {}}
    existing = {x["name"]: x["id"] for x in g.get(c.account + "/campaigns", fields="id,name,effective_status", limit=200).get("data", [])
                if x.get("effective_status") != "DELETED"}
    camp_id = existing.get(camp["name"]) or g.post(
        c.account + "/campaigns", name=camp["name"], objective=camp["objective"], status="PAUSED", buying_type="AUCTION",
        special_ad_categories=camp["special_category"], is_adset_budget_sharing_enabled="false")["id"]
    ids["campaign"] = camp_id
    for s in plan["adset"]:
        have = {x["name"]: x["id"] for x in g.get(camp_id + "/adsets", fields="id,name,effective_status").get("data", [])
                if x.get("effective_status") != "DELETED"}
        targeting = {"geo_locations": {"countries": s["countries"]}, "targeting_automation": {"advantage_audience": 1}}
        if s.get("age_min"):
            targeting["age_min"] = int(s["age_min"])
        conversion = camp["objective"] in ("OUTCOME_LEADS", "OUTCOME_SALES")
        if whatsapp:
            goal, dest = "CONVERSATIONS", "WHATSAPP"
            promoted = {"page_id": c.page, "whatsapp_phone_number": whatsapp_digits(plan["whatsapp"]["number"])}
        else:
            goal, dest = "OFFSITE_CONVERSIONS" if conversion else "LANDING_PAGE_VIEWS", "WEBSITE"
            promoted = {"pixel_id": c.dataset, "custom_event_type": EVENTS[s["optimise_for"]]} if conversion else None
        adset_id = have.get(s["name"]) or g.post(
            c.account + "/adsets", name=s["name"], campaign_id=camp_id, status="PAUSED",
            daily_budget=int(round(float(s["daily_budget_usd"]) * 100)), billing_event="IMPRESSIONS",
            optimization_goal=goal, bid_strategy="LOWEST_COST_WITHOUT_CAP", destination_type=dest, targeting=targeting,
            promoted_object=promoted)["id"]
        ids["adset"][s["name"]] = adset_id
        have_ads = {x["name"] for x in g.get(adset_id + "/ads", fields="name,effective_status").get("data", [])
                    if x.get("effective_status") != "DELETED"}
        for ad in plan.get("ad", []):
            if ad.get("adset", plan["adset"][0]["name"]) != s["name"] or ad["name"] in have_ads:
                continue
            if whatsapp:
                link = WHATSAPP_SEND
                cta = {"type": "WHATSAPP_MESSAGE", "value": {"app_destination": "WHATSAPP", "link": link}}
            else:
                link = tagged(ad["link"], camp["name"], ad["name"])
                cta = {"type": ad.get("cta", "SIGN_UP"), "value": {"link": link}}
            story: dict = {"page_id": c.page}
            if c.ig:
                story["instagram_user_id"] = c.ig
            if ad["type"] == "video":
                video = g.post(c.account + "/advideos", file_url=ad["video_url"], name=ad["name"])["id"]
                story["video_data"] = {"video_id": video, "message": ad["text"], "title": ad.get("title", ""), "call_to_action": cta,
                                       "image_url": ad.get("thumbnail_url")}
            else:
                story["link_data"] = {"picture": ad["image_url"], "message": ad["text"], "name": ad.get("title", ""), "link": link,
                                      "call_to_action": cta}
            if whatsapp:
                story["video_data" if ad["type"] == "video" else "link_data"]["page_welcome_message"] = welcome(plan["whatsapp"])
            creative = g.post(c.account + "/adcreatives", name=ad["name"], object_story_spec=story)["id"]
            made = g.post(c.account + "/ads", name=ad["name"], adset_id=adset_id, creative={"creative_id": creative}, status="PAUSED")
            ids["ad"][ad["name"]] = made["id"]
            print(f"  ad {ad['name']} → {made['id']} (paused)")
    print(f"Created PAUSED · campaign {camp_id}. Switch on with: activate {camp_id} --approved \"...\" (and its ad sets and ads).")
    print(json.dumps(ids, indent=2))
    return ids


# ── The moves that spend ──────────────────────────────────────────────────────────────────────────────────────────────────

def set_status(g: Graph, object_id: str, on: bool, approval: str | None) -> None:
    approved(approval, "Switching an ad on or off")
    g.post(object_id, status="ACTIVE" if on else "PAUSED")
    print(f"{object_id} → {'ACTIVE' if on else 'PAUSED'}")


def budget(g: Graph, c: Config, adset_id: str, dollars: float, approval: str | None) -> None:
    current = int(g.get(adset_id, fields="daily_budget")["daily_budget"])
    new = int(round(dollars * 100))
    if new > current * MAX_RAISE + 1:
        raise AdsError(f"{usd(current)} → {usd(new)} is more than +20%: today's most is {usd(int(current * MAX_RAISE))}.")
    if new < MIN_DAILY_USD * 100:
        raise AdsError(f"A daily budget is at least ${MIN_DAILY_USD:.0f}.")
    others = g.get(c.account + "/adsets", fields="id,daily_budget,effective_status", limit=200).get("data", [])
    total = sum(int(s.get("daily_budget") or 0) for s in others if s.get("effective_status") == "ACTIVE" and s["id"] != adset_id) + new
    if total > c.max_daily * 100:
        raise AdsError(f"The active total would be {usd(total)}/day, over the cap ${c.max_daily:.0f}/day (META_ADS_MAX_DAILY_USD).")
    approved(approval, "Changing a budget")
    g.post(adset_id, daily_budget=new)
    print(f"{adset_id}: {usd(current)} → {usd(new)}/day")


def main(argv: list[str] | None = None, env: dict[str, str] | None = None, graph: Graph | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = p.add_subparsers(dest="cmd", required=True)
    sub.add_parser("status")
    n = sub.add_parser("numbers")
    n.add_argument("--days", type=int, default=7)
    n.add_argument("--level", choices=["campaign", "adset", "ad"], default="ad")
    lp = sub.add_parser("launch")
    lp.add_argument("file")
    lp.add_argument("--create", action="store_true")
    lp.add_argument("--approved")
    for name in ("activate", "pause"):
        s = sub.add_parser(name)
        s.add_argument("id")
        s.add_argument("--approved")
    b = sub.add_parser("budget")
    b.add_argument("adset_id")
    b.add_argument("usd", type=float)
    b.add_argument("--approved")
    a = p.parse_args(argv)
    try:
        c = Config.from_env(env if env is not None else dict(os.environ))
        g = graph or Graph(c.token)
        if a.cmd == "status":
            status(g, c)
        elif a.cmd == "numbers":
            numbers(g, c, a.days, a.level)
        elif a.cmd == "launch":
            launch(g, c, tomllib.loads(Path(a.file).read_text(encoding="utf-8")), a.create, a.approved)
        elif a.cmd in ("activate", "pause"):
            set_status(g, a.id, a.cmd == "activate", a.approved)
        else:
            budget(g, c, a.adset_id, a.usd, a.approved)
    except AdsError as e:
        print(f"REFUSED: {e}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
