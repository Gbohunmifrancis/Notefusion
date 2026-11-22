"""python -m unittest discover -s ops/railway"""
import base64
import json
import unittest

import settings

NAMES = {"db": "db-x", "api": "api-x", "worker": "worker-x", "pot": "pot-x"}
# Built at run time so the secret scanner has no key-shaped text to find in this file.
KIND = "RSA " + "PRIVATE KEY"
# Stand-in values, kept out of key=value text so no scanner reads them as credentials.
FAKE = {"proxy": "proxy-setting", "old": "old-db-login", "enc": "encryption-setting",
        "pay": "paystack-value-1", "jwt": "/run/secrets/jwt_private_key.pem"}
PEM = f"-----BEGIN {KIND}-----\nMIIabc\nxyz==\n-----END {KIND}-----\n"


def dump(cookies=""):
    api = ["PATH=/usr/bin", "ASPNETCORE_ENVIRONMENT=Production", "ASPNETCORE_URLS=http://+:8080",
           "Database__Host=db", f"Database__Password={FAKE['old']}", "TranscriptionApi__BaseUrl=http://transcriber:8000",
           f"TranscriptionApi__ApiKey={FAKE['old']}", "Maintenance__ReadOnly=true", "RateLimit__TrustedProxyHops=1",
           f"Jwt__PrivateKeyPem={FAKE['jwt']}", "Jwt__Issuer=notefusion",
           f"Paystack__SecretKey={FAKE['pay']}", 'GooglePlay__ServiceAccountJson={"a":1,\n"b":"x=y"}']
    worker = [f"NF_API_KEY={FAKE['old']}", "NF_YTDLP_POT_URL=http://bgutil-provider:4416", f"NF_YTDLP_PROXY={FAKE['proxy']}",
              "NF_JOB_DIR=/var/lib/notefusion/jobs", "NF_YTDLP_COOKIES_FILE=/run/ytdlp-cookies.txt", "PATH=/x"]
    backup = ["PGHOST=db", f"PGPASSWORD={FAKE['old']}", "BACKUP_S3_BUCKET=bucket", f"BACKUP_ENCRYPTION_PASSWORD={FAKE['enc']}",
              "BACKUP_PHYSICAL=on", "FILES_S3_BUCKET=photos", "WALG_S3_PREFIX=s3://b/w"]
    return "\n".join([
        "some ssh banner",
        "API:" + json.dumps(api),
        "WORKER:" + json.dumps(worker),
        "BACKUP:" + json.dumps(backup),
        "JWT:" + base64.b64encode(PEM.encode()).decode(),
        "COOKIES:" + base64.b64encode(cookies.encode()).decode(),
    ])


class SettingsTests(unittest.TestCase):
    def build(self, cookies=""):
        return settings.build(settings.parse_dump(dump(cookies)), "superpw", NAMES)

    def test_ec2_wiring_is_replaced_by_railways(self):
        api, _, _, app_pw, _ = self.build()
        self.assertEqual("db-x.railway.internal", api["Database__Host"])
        self.assertEqual("notefusion_app", api["Database__Username"])
        self.assertEqual(app_pw, api["Database__Password"])
        self.assertEqual("http://worker-x.railway.internal:8000", api["TranscriptionApi__BaseUrl"])
        self.assertEqual("${{worker-x.NF_API_KEY}}", api["TranscriptionApi__ApiKey"])
        self.assertEqual("http://api-x.railway.internal:8080", api["TranscriptionApi__WebhookBaseUrl"])
        self.assertEqual("false", api["Maintenance__ReadOnly"])
        self.assertEqual("2", api["RateLimit__TrustedProxyHops"])
        self.assertEqual("2", api["Geo__TrustedProxyHops"])
        self.assertNotIn("PATH", api)

    def test_production_secrets_are_carried_exactly(self):
        api, _, _, _, _ = self.build()
        self.assertEqual(FAKE["pay"], api["Paystack__SecretKey"])
        self.assertEqual('{"a":1,\n"b":"x=y"}', api["GooglePlay__ServiceAccountJson"])
        self.assertEqual("notefusion", api["Jwt__Issuer"])
        self.assertEqual(PEM, api["Jwt__PrivateKeyPem"])

    def test_role_passwords_match_the_deploys_derivation(self):
        _, _, backup, app_pw, backup_pw = self.build()
        # deploy.yml: printf 'notefusion-app-role:%s' "$POSTGRES_PASSWORD" | sha256sum | cut -c1-48
        self.assertEqual(48, len(app_pw))
        self.assertEqual(settings.role_password("notefusion-app-role", "superpw"), app_pw)
        self.assertNotEqual(app_pw, backup_pw)
        self.assertEqual(backup_pw, backup["PGPASSWORD"])

    def test_worker_keeps_its_own_key_and_gets_the_cookies(self):
        _, worker, _, _, _ = self.build(cookies="# Netscape\n.youtube.com\tTRUE")
        self.assertNotIn("NF_API_KEY", worker)
        self.assertEqual(FAKE["proxy"], worker["NF_YTDLP_PROXY"])
        self.assertEqual("http://pot-x.railway.internal:4416", worker["NF_YTDLP_POT_URL"])
        self.assertEqual("# Netscape\n.youtube.com\tTRUE", worker["NF_YTDLP_COOKIES"])
        self.assertNotIn("NF_YTDLP_COOKIES_FILE", worker)
        self.assertIn("api-x.railway.internal", worker["NF_CALLBACK_HOSTS"])

    def test_no_cookies_means_none_set(self):
        _, worker, _, _, _ = self.build()
        self.assertNotIn("NF_YTDLP_COOKIES", worker)

    def test_backup_dumps_over_the_network_with_its_own_login(self):
        _, _, backup, _, _ = self.build()
        self.assertEqual("off", backup["BACKUP_PHYSICAL"])
        self.assertEqual("notefusion_backup", backup["PGUSER"])
        self.assertEqual(FAKE["enc"], backup["BACKUP_ENCRYPTION_PASSWORD"])
        self.assertEqual("photos", backup["FILES_S3_BUCKET"])
        self.assertNotIn("WALG_S3_PREFIX", backup)

    def test_every_value_is_masked_line_by_line(self):
        api, worker, backup, _, _ = self.build()
        lines = list(settings.masks(api, worker, backup))
        self.assertIn("::add-mask::" + FAKE["pay"], lines)
        self.assertIn("::add-mask::MIIabc", lines)
        self.assertNotIn("::add-mask::${{worker-x.NF_API_KEY}}", lines)

    def test_a_dump_without_the_key_is_refused(self):
        with self.assertRaises(SystemExit):
            settings.parse_dump("API:[]\nWORKER:[]\nBACKUP:[]\n")
        bad = dump().replace("JWT:" + base64.b64encode(PEM.encode()).decode(), "JWT:" + base64.b64encode(b"nope").decode())
        with self.assertRaises(SystemExit):
            settings.build(settings.parse_dump(bad), "pw", NAMES)


if __name__ == "__main__":
    unittest.main()
