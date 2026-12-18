import copy
from dataclasses import replace
import json
import socket
import unittest
from pathlib import Path
from unittest.mock import patch

import prepare_manifest
import qualify as q


class QualificationTests(unittest.TestCase):
    def setUp(self):
        self.net = patch.object(socket.socket, "connect", side_effect=AssertionError("external IO blocked"))
        self.net.start()
        self.addCleanup(self.net.stop)
        self.origin = q.Origin(6025, "tenant", "19:fixture@thread.v2", "123", "recipient", q.CLIENT)
        self.link = "https://teams.microsoft.com/l/message/19%3Afixture%40thread.v2/123?context=%7B%22contextType%22%3A%22chat%22%7D"

    def run_batch(self, transport, **overrides):
        args = dict(target_chat=self.origin.chat, expected_tenant="tenant", expected_recipient="recipient",
                    authorized=True, custody_qualified=True)
        args.update(overrides)
        return q.qualify(self.origin, self.link, transport=transport, **args)

    def test_manifest_preserves_every_unrelated_field(self):
        source = {"version": "1.0.1", "manifestVersion": "1.30", "bots": [{"botId": q.CLIENT}],
                  "icons": {"color": "original.png"}, "unknown": {"nested": [1, 2]}}
        before = copy.deepcopy(source)
        result = prepare_manifest.candidate(source)
        self.assertEqual(source, before)
        self.assertEqual(result.pop("version"), "1.0.2")
        self.assertEqual(result.pop("webApplicationInfo"), {"id": q.CLIENT})
        self.assertEqual(result.pop("authorization"), {"permissions": {"resourceSpecific": [
            {"name": "ChatMessage.Read.Chat", "type": "Application"}]}})
        before.pop("version")
        self.assertEqual(result, before)

    def test_manifest_refuses_existing_authority(self):
        for field in ("authorization", "webApplicationInfo"):
            with self.assertRaises(ValueError):
                prepare_manifest.candidate({"version": "1.0.1", "manifestVersion": "1.30",
                                            "bots": [{"botId": q.CLIENT}], field: {}})

    def test_concrete_candidate_matches_generator(self):
        candidate = json.loads(Path(__file__).with_name("manifest-1.0.2.json").read_text())
        source = copy.deepcopy(candidate)
        source["version"] = "1.0.1"
        del source["authorization"], source["webApplicationInfo"]
        self.assertEqual(prepare_manifest.candidate(source), candidate)

    def test_copy_link_exact_once_decode(self):
        self.assertEqual(q.parse_copy_link(self.link), (self.origin.chat, "123", None))
        for bad in (self.link.replace("%3A", "%253A"), self.link.replace("teams.microsoft.com", "evil.test"),
                    self.link.replace("/123?", "/?"), self.link + "#fragment", self.link.replace("%3A", "%QQ"),
                    self.link.replace("contextType", "other"), self.link.replace("https:", "http:")):
            with self.subTest(bad=bad), self.assertRaises(q.Rejected):
                q.parse_copy_link(bad)

    def test_origin_mismatch_and_gates_never_call_transport(self):
        for overrides in ({"expected_tenant": "wrong"}, {"target_chat": "wrong"},
                          {"expected_recipient": "wrong"}, {"authorized": False}, {"custody_qualified": False}):
            transport = q.FakeTransport("match")
            self.run_batch(transport, **overrides)
            self.assertEqual(transport.calls, 0)
        self.link = self.link.replace("/123?", "/124?")
        transport = q.FakeTransport("match")
        self.assertEqual(self.run_batch(transport)["status"], "origin_mismatch")
        self.assertEqual(transport.calls, 0)

    def test_fake_scenarios(self):
        for scenario, expected, requests in (("match", "matched_message_only", 1),
                ("no-match", "no_match_unverified", 1), ("duplicate", "duplicate_match", 1),
                ("denied", "denied", 1), ("throttled", "throttled", 1),
                ("exhausted", "bound_exhausted_unverified", 4)):
            with self.subTest(scenario=scenario):
                result = q.fake_run(scenario)
                self.assertEqual(result["status"], expected)
                self.assertEqual(result["requests"], requests)

    def test_wrong_client_blocks_before_transport(self):
        self.origin = replace(self.origin, client="wrong-client")
        transport = q.FakeTransport("match")
        result = self.run_batch(transport)
        self.assertEqual(result["status"], "origin_mismatch")
        self.assertFalse(result["client_equal"])
        self.assertEqual(transport.calls, 0)
        self.assertEqual(result["requests"], 0)

    def test_wrong_retained_record_blocks_before_transport(self):
        self.origin = replace(self.origin, record=6026)
        transport = q.FakeTransport("match")
        result = self.run_batch(transport)
        self.assertEqual(result["status"], "origin_mismatch")
        self.assertEqual(transport.calls, 0)
        self.assertEqual(result["requests"], 0)

    def test_wrong_link_tenant_blocks_before_transport(self):
        self.link += "&tenantId=wrong-tenant"
        transport = q.FakeTransport("match")
        result = self.run_batch(transport)
        self.assertEqual(result["status"], "origin_mismatch")
        self.assertFalse(result["tenant_equal"])
        self.assertEqual(transport.calls, 0)
        self.assertEqual(result["requests"], 0)

    def test_host_path_query_paging_guards(self):
        base = q.endpoint(self.origin.chat)
        for link in ("https://evil.test/messages?$skiptoken=PRIVATE_TOKEN", base + "/other?$skiptoken=x",
                     base + "?$skiptoken=x&$filter=private", base + "?$skiptoken=x&$top=51",
                     base + "?$skiptoken=x&$skiptoken=y", base + "?$skiptoken=x#secret"):
            class Transport:
                def get(self, url, *, timeout):
                    return 200, {"value": [], "@odata.nextLink": link}
            result = self.run_batch(Transport())
            self.assertEqual(result["status"], "unsafe_pagination")
            self.assertEqual(result["requests"], 1)

    def test_deadline_and_oversize_page(self):
        transport = q.FakeTransport("match")
        result = self.run_batch(transport, clock=iter([0, 0, 61]).__next__)
        self.assertEqual(result["status"], "deadline_unverified")
        class Oversize:
            def get(self, url, *, timeout):
                return 200, {"value": [{"id": "123"}] * 51}
        self.assertEqual(self.run_batch(Oversize())["status"], "invalid_page")

    def test_second_page_match_stops_and_cycle_is_blocked(self):
        class Paged:
            calls = 0

            def get(inner, url, *, timeout):
                inner.calls += 1
                if inner.calls == 1:
                    return 200, {"value": [{"id": "other"}], "@odata.nextLink":
                                 q.endpoint(self.origin.chat) + "?$top=50&$skiptoken=PRIVATE_TOKEN"}
                return 200, {"value": [{"id": "123", "chatId": self.origin.chat}]}
        transport = Paged()
        result = self.run_batch(transport)
        self.assertEqual(result["status"], "matched_message_only")
        self.assertEqual(transport.calls, 2)
        self.assertNotIn("PRIVATE_TOKEN", json.dumps(result))
        class Cycle:
            def get(inner, url, *, timeout):
                return 200, {"value": [], "@odata.nextLink": q.endpoint(self.origin.chat) + "?$skiptoken=x"}
        self.assertEqual(self.run_batch(Cycle())["status"], "pagination_cycle")

    def test_provider_data_and_exception_never_escape(self):
        marker = "PRIVATE_TOKEN_BODY_FILENAME_URL"
        class Transport:
            def get(self, url, *, timeout):
                return 200, {"value": [{"id": "123", "chatId": "19:fixture@thread.v2", "body": marker, "attachments": [
                    {"contentType": marker, "name": marker, "contentUrl": marker}]}]}
        result = self.run_batch(Transport())
        self.assertNotIn(marker, json.dumps(result))
        self.assertEqual(result["attachment_types"], ["other"])
        class Broken:
            def get(self, url, *, timeout):
                raise RuntimeError(marker)
        self.assertNotIn(marker, json.dumps(self.run_batch(Broken())))
        class TypedBroken:
            def get(self, url, *, timeout):
                raise q.Rejected(marker)
        self.assertNotIn(marker, json.dumps(self.run_batch(TypedBroken())))

    def test_fake_modes_have_independently_blocked_network(self):
        with patch.object(socket, "getaddrinfo", side_effect=AssertionError("DNS blocked")):
            for scenario in q.SCENARIOS:
                q.fake_run(scenario)

    def test_graph_chat_must_match_exactly_and_be_present(self):
        for chat in ("19:OTHER@thread.v2", None, 1, ""):
            class Transport:
                def get(inner, url, *, timeout):
                    return 200, {"value": [{"id": "123", "chatId": chat, "attachments": []}]}
            result = self.run_batch(Transport())
            self.assertEqual(result["status"], "graph_origin_mismatch_or_unverified")
            self.assertFalse(result["chat_equal"])
            self.assertFalse(result["graph_chat_equal"])
            self.assertNotIn("attachment_count", result)
        result = q.fake_run("match")
        self.assertTrue(result["graph_chat_equal"])
        self.assertTrue(result["graph_message_equal"])


if __name__ == "__main__":
    unittest.main()
