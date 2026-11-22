#!/usr/bin/env python3
"""Turns the settings production runs with on EC2 into Railway's variables (docs/RAILWAY.md, the switch).

Input: the text the switch reads off the server (railway-move.yml): each container's environment exactly as
Docker holds it (`docker inspect`, so a value with newlines survives), and the JWT key and YouTube cookies
files, base64:

    API:<json list of "KEY=VALUE">
    WORKER:<json list>
    BACKUP:<json list>
    JWT:<base64>
    COOKIES:<base64 or empty>

Output: api.json, worker.json and backup.json in OUT_DIR for railway.py set, and on stdout one GitHub
`::add-mask::` line per value, so no value can appear in the run's log. What only ever made sense on EC2 is
dropped (Docker network names, files paths, the freeze), and Railway's own wiring is added: the database
over the private network as the API's least-privileged login, the worker by its private name, two
X-Forwarded-For hops (Railway's edge adds its own after the visitor's; measured), the key inline.

    settings.py SERVER_DUMP OUT_DIR --db-password-file F --names names.json
"""
import argparse
import base64
import hashlib
import json
import os
import sys

# What EC2's compose wires to its own containers and files; Railway gets its own values for these.
API_DROP_PREFIXES = ("Database__", "TranscriptionApi__", "Maintenance__", "RateLimit__TrustedProxyHops",
                     "Geo__TrustedProxyHops", "Jwt__PrivateKeyPem")
API_DROP = {"ASPNETCORE_URLS", "ASPNETCORE_HTTP_PORTS"}
WORKER_DROP = {"NF_API_KEY", "NF_YTDLP_POT_URL", "NF_JOB_DIR", "NF_YTDLP_COOKIES_FILE", "NF_CALLBACK_HOSTS"}
BACKUP_KEEP_PREFIXES = ("BACKUP_", "FILES_")
BACKUP_DROP = {"BACKUP_PHYSICAL"}
# The two least-privileged logins (ops/db/app-role.sql, ops/backup/db-role.sql).
APP_LOGIN = "notefusion_app"
BACKUP_LOGIN = "notefusion_backup"


def role_password(role, superuser_password):
    """The same derivation deploy.yml uses on EC2: no extra secret to keep."""
    return hashlib.sha256(f"{role}:{superuser_password}".encode()).hexdigest()[:48]


def parse_dump(text):
    parts = {}
    for line in text.splitlines():
        key, sep, rest = line.partition(":")
        if sep and key in ("API", "WORKER", "BACKUP", "JWT", "COOKIES"):
            parts[key] = rest.strip()
    missing = [k for k in ("API", "WORKER", "BACKUP", "JWT") if not parts.get(k)]
    if missing:
        raise SystemExit("the server's settings are missing: " + ", ".join(missing))

    def env(name):
        out = {}
        for item in json.loads(parts[name]):
            key, _, value = item.partition("=")
            out[key] = value
        return out

    return {
        "api": env("API"),
        "worker": env("WORKER"),
        "backup": env("BACKUP"),
        "jwt": base64.b64decode(parts["JWT"]).decode(),
        "cookies": base64.b64decode(parts["COOKIES"]).decode() if parts.get("COOKIES") else "",
    }


def build(server, db_password, names):
    """names: the Railway services' private names {db, api, worker} and the worker key's reference."""
    if "PRIVATE KEY" not in server["jwt"]:
        raise SystemExit("the JWT key read off the server is not a PEM private key")
    app_pw = role_password("notefusion-app-role", db_password)
    backup_pw = role_password("notefusion-backup-role", db_password)

    api = {k: v for k, v in server["api"].items()
           if "__" in k and not k.startswith(API_DROP_PREFIXES) and k not in API_DROP}
    api["ASPNETCORE_ENVIRONMENT"] = server["api"].get("ASPNETCORE_ENVIRONMENT", "Production")
    api.update({
        "RAILWAY_DOCKERFILE_PATH": "src/NoteFusion.Api/Dockerfile",
        "PORT": "8080",
        "ASPNETCORE_URLS": "http://+:8080",
        "Database__Host": f"{names['db']}.railway.internal",
        "Database__Port": "5432",
        "Database__Database": "notefusion",
        "Database__Username": APP_LOGIN,
        "Database__Password": app_pw,
        "Database__ApplyMigrationsAtStartup": "true",
        "TranscriptionApi__BaseUrl": f"http://{names['worker']}.railway.internal:8000",
        "TranscriptionApi__ApiKey": "${{" + names["worker"] + ".NF_API_KEY}}",
        "TranscriptionApi__WebhookBaseUrl": f"http://{names['api']}.railway.internal:8080",
        "RateLimit__TrustedProxyHops": "2",
        "Geo__TrustedProxyHops": "2",
        "Jwt__PrivateKeyPem": server["jwt"],
        "Maintenance__ReadOnly": "false",
    })

    worker = {k: v for k, v in server["worker"].items() if k.startswith("NF_") and k not in WORKER_DROP}
    worker.update({
        "PORT": "8000",
        "NF_JOB_DIR": "/var/lib/notefusion/jobs",
        "NF_YTDLP_POT_URL": f"http://{names['pot']}.railway.internal:4416",
        "NF_CALLBACK_HOSTS": f"{names['api']}.railway.internal,localhost,127.0.0.1",
    })
    if server["cookies"].strip():
        worker["NF_YTDLP_COOKIES"] = server["cookies"]

    backup = {k: v for k, v in server["backup"].items()
              if k.startswith(BACKUP_KEEP_PREFIXES) and k not in BACKUP_DROP}
    backup.update({
        "PGHOST": f"{names['db']}.railway.internal",
        "PGPORT": "5432",
        "PGDATABASE": "notefusion",
        "PGUSER": BACKUP_LOGIN,
        "PGPASSWORD": backup_pw,
        # No shared disk with the database on Railway: logical dumps over the network only.
        "BACKUP_PHYSICAL": "off",
    })
    return api, worker, backup, app_pw, backup_pw


def masks(*maps):
    """One ::add-mask:: per secret-looking value (each line of a multi-line one, as GitHub masks by line)."""
    seen = set()
    for values in maps:
        for value in values.values():
            for line in str(value).splitlines():
                line = line.strip()
                if len(line) >= 6 and line not in seen and not line.startswith("${{"):
                    seen.add(line)
                    yield f"::add-mask::{line}"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("dump")
    parser.add_argument("out_dir")
    parser.add_argument("--db-password-file", required=True)
    parser.add_argument("--names", required=True, help="JSON file: {db, api, worker, pot}")
    a = parser.parse_args()

    with open(a.dump, encoding="utf-8") as handle:
        server = parse_dump(handle.read())
    with open(a.db_password_file, encoding="utf-8") as handle:
        db_password = handle.read().strip()
    with open(a.names, encoding="utf-8") as handle:
        names = json.load(handle)

    api, worker, backup, app_pw, backup_pw = build(server, db_password, names)
    for line in masks(api, worker, backup, {"a": app_pw, "b": backup_pw}):
        print(line)
    os.makedirs(a.out_dir, exist_ok=True)
    for name, values in (("api", api), ("worker", worker), ("backup", backup)):
        with open(os.path.join(a.out_dir, f"{name}.json"), "w", encoding="utf-8") as handle:
            json.dump(values, handle)
    with open(os.path.join(a.out_dir, "roles.json"), "w", encoding="utf-8") as handle:
        json.dump({"app": app_pw, "backup": backup_pw}, handle)
    # Names only, for the run's log: what is carried across.
    print("API settings carried:", ", ".join(sorted(api)), file=sys.stderr)
    print("Worker settings carried:", ", ".join(sorted(worker)), file=sys.stderr)
    print("Backup settings carried:", ", ".join(sorted(backup)), file=sys.stderr)


if __name__ == "__main__":
    main()
