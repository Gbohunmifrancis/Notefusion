#!/usr/bin/env python3
"""The few Railway API calls the move and the deploys need (docs/RAILWAY.md), standard library only.

Reads RAILWAY_TOKEN (a workspace or account token) and the project's ids from RAILWAY_PROJECT_ID and
RAILWAY_ENVIRONMENT_ID. Services are named by their ids, never their names. Values are never printed:
`get` prints one value for the caller to mask, and `set` reads them from a JSON file.

    railway.py set SERVICE_ID FILE.json [--deploy]   upsert variables (skipping a deploy unless --deploy)
    railway.py unset SERVICE_ID NAME...              delete variables
    railway.py get SERVICE_ID NAME                   print one variable's value
    railway.py redeploy SERVICE_ID                   redeploy the latest build; prints the new deployment id
    railway.py wait DEPLOYMENT_ID [--timeout S]      until SUCCESS (exit 0) or a failed state (exit 1)
    railway.py await-log DEPLOYMENT_ID PATTERN [--timeout S]
                                                     until a log line matches; prints it; exit 1 when it says FAILED
    railway.py stop SERVICE_ID                       remove the running deployment (the service stays)
    railway.py domain SERVICE_ID PORT                print the service's railway.app address, making one if none
    railway.py custom-domain SERVICE_ID DOMAIN PORT  add a custom domain; prints the DNS records it needs
"""
import argparse
import json
import os
import re
import sys
import time
import urllib.error
import urllib.request

URL = "https://backboard.railway.com/graphql/v2"
FAILED_STATES = {"FAILED", "CRASHED", "REMOVED", "SKIPPED"}


def gql(query, variables=None):
    body = json.dumps({"query": query, "variables": variables or {}}).encode()
    request = urllib.request.Request(URL, data=body, method="POST", headers={
        "Content-Type": "application/json",
        "Authorization": "Bearer " + os.environ["RAILWAY_TOKEN"],
        # Railway's edge refuses Python's default "Python-urllib/3.x".
        "User-Agent": "notefusion-ops/1",
    })
    for attempt in range(4):
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                answer = json.load(response)
            break
        except (urllib.error.URLError, TimeoutError) as error:
            if attempt == 3:
                raise SystemExit(f"Railway did not answer: {error}")
            time.sleep(2 ** attempt * 3)
    if answer.get("errors"):
        raise SystemExit("Railway refused: " + "; ".join(e.get("message", "?") for e in answer["errors"]))
    return answer["data"]


def ids():
    return os.environ["RAILWAY_PROJECT_ID"], os.environ["RAILWAY_ENVIRONMENT_ID"]


def set_vars(service, path, deploy):
    project, environment = ids()
    with open(path, encoding="utf-8") as handle:
        values = json.load(handle)
    values = {k: str(v) for k, v in values.items() if v is not None}
    gql("mutation($i: VariableCollectionUpsertInput!){ variableCollectionUpsert(input:$i) }",
        {"i": {"projectId": project, "environmentId": environment, "serviceId": service,
               "variables": values, "skipDeploys": not deploy}})
    print(f"set {len(values)} variables")


def unset_vars(service, names):
    project, environment = ids()
    current = get_all(service)
    for name in names:
        if name in current:
            gql("mutation($i: VariableDeleteInput!){ variableDelete(input:$i) }",
                {"i": {"projectId": project, "environmentId": environment, "serviceId": service, "name": name}})
    print(f"unset {len([n for n in names if n in current])} variables")


def get_all(service):
    project, environment = ids()
    return gql("query($p: String!, $e: String!, $s: String!){ variables(projectId:$p, environmentId:$e, serviceId:$s) }",
               {"p": project, "e": environment, "s": service})["variables"]


def latest_deployment(service):
    project, environment = ids()
    edges = gql("query($i: DeploymentListInput!){ deployments(first:1, input:$i){ edges { node { id status } } } }",
                {"i": {"projectId": project, "environmentId": environment, "serviceId": service}})["deployments"]["edges"]
    return edges[0]["node"] if edges else None


def redeploy(service):
    """A new deployment of the newest build with the service's settings as they are now (serviceInstanceRedeploy).
    After `stop` removed the running one, by the old deployment's id instead (deploymentRedeploy), which keeps
    that deployment's own start command but takes the variables as they are now."""
    _, environment = ids()
    before = latest_deployment(service)
    if before is None:
        raise SystemExit("the service has never been deployed: upload it first (railway up)")
    if before["status"] in FAILED_STATES:
        made = gql("mutation($d: String!){ deploymentRedeploy(id:$d){ id } }", {"d": before["id"]})
        print(made["deploymentRedeploy"]["id"])
        return
    gql("mutation($e: String!, $s: String!){ serviceInstanceRedeploy(environmentId:$e, serviceId:$s) }",
        {"e": environment, "s": service})
    deadline = time.time() + 120
    while time.time() < deadline:
        now = latest_deployment(service)
        if now and now["id"] != before["id"]:
            print(now["id"])
            return
        time.sleep(3)
    raise SystemExit("Railway did not start a new deployment within two minutes")


def wait(deployment, timeout):
    deadline = time.time() + timeout
    status = "?"
    while time.time() < deadline:
        status = gql("query($d: String!){ deployment(id:$d){ status } }", {"d": deployment})["deployment"]["status"]
        if status == "SUCCESS":
            print("SUCCESS")
            return
        if status in FAILED_STATES:
            raise SystemExit(f"deployment {deployment} ended {status}")
        time.sleep(10)
    raise SystemExit(f"deployment {deployment} still {status} after {timeout} s")


def log_lines(deployment):
    logs = gql("query($d: String!){ deploymentLogs(deploymentId:$d, limit:5000){ message } }",
               {"d": deployment})["deploymentLogs"]
    return [line["message"] for line in logs]


def await_log(deployment, pattern, timeout):
    wanted = re.compile(pattern)
    deadline = time.time() + timeout
    while time.time() < deadline:
        for line in log_lines(deployment):
            if wanted.search(line):
                print(line)
                if "FAILED" in line:
                    raise SystemExit(1)
                return
        time.sleep(15)
    raise SystemExit(f"no log line matched {pattern!r} within {timeout} s")


def stop(service):
    now = latest_deployment(service)
    if now and now["status"] not in FAILED_STATES:
        gql("mutation($d: String!){ deploymentRemove(id:$d) }", {"d": now["id"]})
        print(f"removed deployment {now['id']}")
    else:
        print("nothing running")


def domain(service, port):
    project, environment = ids()
    found = gql("query($p: String!, $e: String!, $s: String!){ domains(projectId:$p, environmentId:$e, serviceId:$s){ serviceDomains { domain } } }",
                {"p": project, "e": environment, "s": service})["domains"]["serviceDomains"]
    if found:
        print(found[0]["domain"])
        return
    made = gql("mutation($i: ServiceDomainCreateInput!){ serviceDomainCreate(input:$i){ domain } }",
               {"i": {"serviceId": service, "environmentId": environment, "targetPort": port}})
    print(made["serviceDomainCreate"]["domain"])


def custom_domain(service, name, port):
    project, environment = ids()
    made = gql("""mutation($i: CustomDomainCreateInput!){ customDomainCreate(input:$i){
                    domain status { dnsRecords { hostlabel recordType requiredValue currentValue status } } } }""",
               {"i": {"projectId": project, "environmentId": environment, "serviceId": service,
                      "domain": name, "targetPort": port}})["customDomainCreate"]
    print(json.dumps(made, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    p = sub.add_parser("set"); p.add_argument("service"); p.add_argument("file"); p.add_argument("--deploy", action="store_true")
    p = sub.add_parser("unset"); p.add_argument("service"); p.add_argument("names", nargs="+")
    p = sub.add_parser("get"); p.add_argument("service"); p.add_argument("name")
    p = sub.add_parser("redeploy"); p.add_argument("service")
    p = sub.add_parser("wait"); p.add_argument("deployment"); p.add_argument("--timeout", type=int, default=1800)
    p = sub.add_parser("await-log"); p.add_argument("deployment"); p.add_argument("pattern"); p.add_argument("--timeout", type=int, default=3600)
    p = sub.add_parser("stop"); p.add_argument("service")
    p = sub.add_parser("domain"); p.add_argument("service"); p.add_argument("port", type=int)
    p = sub.add_parser("custom-domain"); p.add_argument("service"); p.add_argument("domain"); p.add_argument("port", type=int)
    a = parser.parse_args()

    if a.command == "set":
        set_vars(a.service, a.file, a.deploy)
    elif a.command == "unset":
        unset_vars(a.service, a.names)
    elif a.command == "get":
        value = get_all(a.service).get(a.name)
        if value is None:
            raise SystemExit(f"{a.name} is not set")
        sys.stdout.write(value)
    elif a.command == "redeploy":
        redeploy(a.service)
    elif a.command == "wait":
        wait(a.deployment, a.timeout)
    elif a.command == "await-log":
        await_log(a.deployment, a.pattern, a.timeout)
    elif a.command == "stop":
        stop(a.service)
    elif a.command == "domain":
        domain(a.service, a.port)
    elif a.command == "custom-domain":
        custom_domain(a.service, a.domain, a.port)


if __name__ == "__main__":
    main()
