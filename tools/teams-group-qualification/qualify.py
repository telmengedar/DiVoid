"""Offline preparation for task43338. Live custody adapter is not available.

Run with --plan, --fake SCENARIO, or --live (closed).
Private origin/link inputs are accepted only by the in-memory qualify API.
Future transport must enforce timeout, no redirects, response-size limits and
same-app FIC custody; it receives no token from this module. No token acquisition,
environment/config inspection, persistence, or network implementation is present.
"""

import argparse
import json
import re
import time
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import parse_qsl, quote, unquote, urlsplit


CLIENT = "37ae0da8-8165-493d-8030-2c9907dfd663"
SCENARIOS = ("match", "no-match", "duplicate", "denied", "throttled", "exhausted")


class Rejected(ValueError):
    pass


def parse_copy_link(link):
    if not isinstance(link, str) or len(link) > 16384 or re.search(r"[\x00-\x20\x7f]", link):
        raise Rejected("invalid_link")
    try:
        u = urlsplit(link)
        if u.scheme != "https" or u.netloc != "teams.microsoft.com" or u.fragment:
            raise Rejected("invalid_link")
        parts = u.path.split("/")
        if len(parts) != 5 or parts[1:3] != ["l", "message"]:
            raise Rejected("invalid_link")
        if re.search(r"%(?![0-9a-fA-F]{2})", link):
            raise Rejected("invalid_link")
        chat, message = (unquote(x, errors="strict") for x in parts[3:])
        if not re.fullmatch(r"19:[A-Za-z0-9_-]+@thread\.v2", chat) or not re.fullmatch(r"[0-9]+", message):
            raise Rejected("invalid_link")
        query = parse_qsl(u.query, keep_blank_values=True, strict_parsing=True)
        if len({k for k, _ in query}) != len(query):
            raise Rejected("invalid_link")
        if any(k not in {"context", "tenantId"} for k, _ in query):
            raise Rejected("invalid_link")
        q = dict(query)
        context = json.loads(q.get("context", "null"))
        if not isinstance(context, dict) or context.get("contextType") != "chat":
            raise Rejected("invalid_link")
        return chat, message, q.get("tenantId")
    except (ValueError, UnicodeError, TypeError):
        raise Rejected("invalid_link") from None


@dataclass(frozen=True, repr=False)
class Origin:
    record: int
    tenant: str
    chat: str
    activity: str
    recipient: str
    client: str


def endpoint(chat):
    return "https://graph.microsoft.com/v1.0/chats/" + quote(chat, safe="") + "/messages"


def validate_next(link, base):
    if not isinstance(link, str) or len(link) > 16384 or re.search(r"[\x00-\x20\x7f]", link):
        raise Rejected("unsafe_pagination")
    u, expected = urlsplit(link), urlsplit(base)
    if u.scheme != "https" or u.netloc != expected.netloc or u.path != expected.path or u.fragment:
        raise Rejected("unsafe_pagination")
    pairs = parse_qsl(u.query, keep_blank_values=True, strict_parsing=True)
    q = dict(pairs)
    if len(q) != len(pairs) or set(q) - {"$top", "$skiptoken"} or not q.get("$skiptoken"):
        raise Rejected("unsafe_pagination")
    if "$top" in q and q["$top"] != "50":
        raise Rejected("unsafe_pagination")
    return link


def qualify(origin, copy_link, *, target_chat, expected_tenant, expected_recipient,
            transport, authorized=False, custody_qualified=False, clock=time.monotonic):
    """One batch; transport.get(url, timeout=remaining) returns (status, JSON).

    Authorization/custody flags are gates, not evidence that custody is qualified.
    Caller must be the authorized original-recipient handler, never arbitrary input.
    """
    result = dict(status="blocked", requests=0, pages=0, exact_match_count=0,
                  installed_candidate_evidence="unverified", grant_evidence="unverified")
    if not authorized or not custody_qualified:
        return {**result, "status": "authorization_or_custody_required"}
    try:
        chat, message, link_tenant = parse_copy_link(copy_link)
        comparisons = dict(client_equal=origin.client == CLIENT,
                           tenant_equal=bool(expected_tenant) and origin.tenant == expected_tenant
                           and (link_tenant is None or link_tenant == expected_tenant),
                           recipient_equal=bool(expected_recipient) and origin.recipient == expected_recipient,
                           chat_equal=origin.chat == chat == target_chat,
                           message_equal=bool(origin.activity) and origin.activity == message)
        result.update(comparisons)
        if origin.record != 6025 or not all(comparisons.values()):
            return {**result, "status": "origin_mismatch"}
        base = endpoint(chat)
        url = base + "?$top=50"
        deadline = clock() + 60
        seen = set()
        while result["requests"] < 4:
            remaining = deadline - clock()
            if remaining <= 0:
                return {**result, "status": "deadline_unverified"}
            if url in seen:
                raise Rejected("pagination_cycle")
            seen.add(url)
            result["requests"] += 1
            status, body = transport.get(url, timeout=remaining)
            if clock() >= deadline:
                return {**result, "status": "deadline_unverified"}
            if status != 200:
                category = {401: "unauthorized", 403: "denied", 429: "throttled"}.get(status, "provider_error")
                return {**result, "status": category}
            if not isinstance(body, dict) or not isinstance(body.get("value"), list) or len(body["value"]) > 50:
                raise Rejected("invalid_page")
            result["pages"] += 1
            if any(not isinstance(m, dict) or not isinstance(m.get("id"), str) for m in body["value"]):
                raise Rejected("invalid_page")
            matches = [m for m in body["value"] if m["id"] == message]
            result["exact_match_count"] = len(matches)
            if len(matches) > 1:
                return {**result, "status": "duplicate_match"}
            if matches:
                graph_chat = matches[0].get("chatId")
                result["graph_chat_equal"] = isinstance(graph_chat, str) and graph_chat == chat
                result["graph_message_equal"] = matches[0]["id"] == message
                if not result["graph_chat_equal"]:
                    result["chat_equal"] = False
                    return {**result, "status": "graph_origin_mismatch_or_unverified"}
                attachments = matches[0].get("attachments", [])
                if not isinstance(attachments, list) or any(not isinstance(a, dict) for a in attachments):
                    raise Rejected("invalid_attachments")
                types = {a.get("contentType") for a in attachments if isinstance(a.get("contentType"), str)}
                safe_types = sorted(t if t in {"reference", "text/html", "application/vnd.microsoft.teams.file.download.info"}
                                    else "other" for t in types)
                return {**result, "status": "matched_message_only", "attachment_count": len(attachments),
                        "attachment_types": sorted(set(safe_types)), "reference_present": "reference" in types}
            next_link = body.get("@odata.nextLink")
            if next_link is None:
                return {**result, "status": "no_match_unverified"}
            url = validate_next(next_link, base)
        return {**result, "status": "bound_exhausted_unverified"}
    except Rejected as error:
        category = str(error)
        allowed = {"invalid_link", "unsafe_pagination", "pagination_cycle", "invalid_page", "invalid_attachments"}
        return {**result, "status": category if category in allowed else "transport_or_input_error"}
    except Exception:
        return {**result, "status": "transport_or_input_error"}


class FakeTransport:
    def __init__(self, scenario):
        self.scenario = scenario
        self.calls = 0

    def get(self, url, *, timeout):
        self.calls += 1
        if self.scenario in {"denied", "throttled"}:
            return (403 if self.scenario == "denied" else 429), {}
        item = {"id": "123", "chatId": "19:fixture@thread.v2",
                "attachments": [{"contentType": "reference", "contentUrl": "PRIVATE_URL"}]}
        values = {"match": [item], "duplicate": [item, item]}.get(self.scenario, [])
        body = {"value": values}
        if self.scenario == "exhausted":
            body["@odata.nextLink"] = endpoint("19:fixture@thread.v2") + "?$top=50&$skiptoken=" + str(self.calls)
        return 200, body


def fake_run(scenario):
    return qualify(Origin(6025, "fixture-tenant", "19:fixture@thread.v2", "123", "fixture-recipient", CLIENT),
                   "https://teams.microsoft.com/l/message/19%3Afixture%40thread.v2/123?context=%7B%22contextType%22%3A%22chat%22%7D",
                   target_chat="19:fixture@thread.v2", expected_tenant="fixture-tenant",
                   expected_recipient="fixture-recipient", transport=FakeTransport(scenario),
                   authorized=True, custody_qualified=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--plan", action="store_true")
    mode.add_argument("--fake", choices=SCENARIOS)
    mode.add_argument("--live", action="store_true")
    args = parser.parse_args()
    if args.plan:
        print(json.dumps(json.loads(Path(__file__).with_name("qualification.json").read_text())))
    elif args.fake:
        print(json.dumps(fake_run(args.fake)))
    else:
        print(json.dumps({"status": "live_adapter_unavailable", "required": "operator_authorization_and_qualified_same_app_FIC_custody"}))
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
