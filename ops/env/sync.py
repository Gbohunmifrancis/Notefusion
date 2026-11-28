#!/usr/bin/env python3
"""Copies the settings kept in GitHub onto a server's own variables (docs/RAILWAY.md "Settings").

GitHub's secrets and variables are the one place a setting is kept; a map (api.map, worker.map) names, for each
setting the service reads, the GitHub secret or variable it comes from. A setting is written only when GitHub holds a
value for it and the server's differs: an empty or missing one leaves the server's own alone, and nothing is ever
deleted. Values are never printed: each is masked in the run's log, and only names are listed.

Reads the GitHub values from SECRETS_JSON and VARS_JSON (the workflow's `toJSON(secrets)` and `toJSON(vars)`; a
variable wins over a secret of the same name, as deploy.yml's `vars.X || secrets.X` did). Today's host is Railway
(ops/railway/railway.py, RAILWAY_TOKEN and the project's ids); another host needs only its own writer for `plan`'s
result.

    sync.py MAP SERVICE_ID             list the settings that would change
    sync.py MAP SERVICE_ID --apply     write them (no deploy); prints changed=true|false for GITHUB_OUTPUT
"""
import argparse
import json
import os
import sys


def read_map(path):
    """[(setting, [github names…])] in the file's order; blank lines and # comments skipped."""
    rows = []
    with open(path, encoding="utf-8") as handle:
        for number, line in enumerate(handle, 1):
            text = line.split("#", 1)[0].strip()
            if not text:
                continue
            parts = text.split()
            if len(parts) < 2:
                raise SystemExit(f"{path}:{number}: a setting needs at least one GitHub name")
            rows.append((parts[0], parts[1:]))
    names = [setting for setting, _ in rows]
    doubled = sorted({n for n in names if names.count(n) > 1})
    if doubled:
        raise SystemExit(f"{path}: listed twice: {', '.join(doubled)}")
    return rows


def github_values(secrets_json, vars_json):
    """Secrets and variables as one dict, a variable winning over a secret of the same name."""
    values = {}
    for blob in (secrets_json, vars_json):
        for name, value in json.loads(blob or "{}").items():
            if isinstance(value, str):
                values[name] = value
    return values


def plan(rows, values):
    """{setting: value} for every setting whose first named GitHub value is set (not empty or blank)."""
    out = {}
    for setting, sources in rows:
        for source in sources:
            value = values.get(source)
            if value is not None and value.strip():
                out[setting] = value
                break
    return out


def changes(wanted, current):
    """The settings whose value on the server is missing or different."""
    return {k: v for k, v in wanted.items() if current.get(k) != v}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("map")
    parser.add_argument("service")
    parser.add_argument("--apply", action="store_true")
    a = parser.parse_args(argv)

    values = github_values(os.environ.get("SECRETS_JSON", "{}"), os.environ.get("VARS_JSON", "{}"))
    wanted = plan(read_map(a.map), values)
    for setting, value in wanted.items():
        # GitHub masks its own secrets already; this covers values a variable carried, and multi-line ones per line.
        for line in value.splitlines() or [value]:
            if line.strip():
                print(f"::add-mask::{line}")

    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "railway"))
    import railway  # noqa: E402  (ops/railway/railway.py)

    diff = changes(wanted, railway.get_all(a.service))
    label = os.path.basename(a.map)
    if not diff:
        print(f"{label}: {len(wanted)} settings from GitHub, all already on the server")
    else:
        print(f"{label}: {len(diff)} of {len(wanted)} settings from GitHub differ on the server:")
        for name in sorted(diff):
            print(f"  {name}")
    if a.apply and diff:
        project, environment = railway.ids()
        railway.gql("mutation($i: VariableCollectionUpsertInput!){ variableCollectionUpsert(input:$i) }",
                    {"i": {"projectId": project, "environmentId": environment, "serviceId": a.service,
                           "variables": diff, "skipDeploys": True}})
        print(f"{label}: wrote {len(diff)}")
    if a.apply and os.environ.get("GITHUB_OUTPUT"):
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as out:
            out.write(f"changed={'true' if diff else 'false'}\n")


if __name__ == "__main__":
    main()
