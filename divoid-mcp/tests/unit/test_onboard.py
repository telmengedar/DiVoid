"""Unit tests for `divoid-mcp onboard` and the DIVOID_MCP_CREDENTIALS source."""

from __future__ import annotations

import io
import json
import os
import re
import shlex
import sys
from pathlib import Path

import httpx
import pytest
import respx

from divoid_mcp import cli, onboard
from divoid_mcp.config import load_secret

ADDRESS = "https://divoid.test/api"
TOKEN = "TOKENID00000.TOKENSECRET0000000000000"
OLD = "Url=https://divoid.test/api\nApiKey=OLDKEYID0000.OLDSECRET000000000000000\n"


@pytest.fixture
def home(tmp_path, monkeypatch):
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    monkeypatch.delenv("DIVOID_MCP_CREDENTIALS", raising=False)
    monkeypatch.delenv("DIVOID_MCP_HOME_NODE_TYPE", raising=False)
    return tmp_path


class Service:
    """A stand-in for the DiVoid service: one token, registered keys, one user."""

    def __init__(self, router, pending, permissions=("read", "write")):
        self.pending = pending
        self.permissions = list(permissions)
        self.keys: set[str] = set()
        self.token_open = True
        self.lose_answer = False
        self.pending_at_redemption = None
        self.redemptions: list[str] = []
        self.home_node = None
        self.nodes: list[dict] = []
        self.name = "Nova"
        _healthy(router)
        router.post(f"{ADDRESS}/apikeys/enrollments/redemptions").mock(side_effect=self._redeem)
        router.get(f"{ADDRESS}/users/me").mock(side_effect=self._me)
        router.patch(f"{ADDRESS}/users/me").mock(side_effect=self._patch)
        router.get(f"{ADDRESS}/nodes").mock(side_effect=self._list)
        self.create = router.post(f"{ADDRESS}/nodes").mock(side_effect=self._create)

    def _redeem(self, request):
        body = json.loads(request.content)
        assert "authorization" not in request.headers
        if not re.fullmatch(r"[A-Z0-9]{12}\.[A-Z0-9]{24}", body["key"]):
            return httpx.Response(400, json={})
        self.pending_at_redemption = (
            self.pending.read_text() if self.pending.exists() else None
        )
        self.redemptions.append(body["key"])
        if not self.token_open or body["token"] != TOKEN:
            return httpx.Response(401, json={"code": "unauthorized"})
        self.token_open = False
        self.keys = {body["key"]}
        if self.lose_answer:
            raise httpx.ReadTimeout("answer lost", request=request)
        return httpx.Response(200, json={"userId": 7, "name": "Nova"})

    def _authorized(self, request):
        return request.headers["authorization"].removeprefix("Bearer ") in self.keys

    def _me(self, request):
        if not self._authorized(request):
            return httpx.Response(401, json={})
        return httpx.Response(200, json={
            "id": 7, "name": self.name, "permissions": self.permissions,
            "homeNodeId": self.home_node,
        })

    def _patch(self, request):
        self.home_node = json.loads(request.content)[0]["value"]
        return httpx.Response(200, json={"id": 7})

    def _list(self, request):
        unknown = set(request.url.params.get_list("fields")) - {"id", "name", "ownerId"}
        if unknown:
            return httpx.Response(400, json={"code": "badparameter"})
        return httpx.Response(200, json={"result": self.nodes})

    def _create(self, request):
        return httpx.Response(200, json={"id": 99})


def _healthy(router):
    router.get(f"{ADDRESS}/health").respond(200, json="Backend")


def _paths(home):
    target = home / ".divoid-mcp" / "credentials"
    return target, target.with_name("credentials.pending")


def test_onboard_saves_key_before_sending(home):
    target, pending = _paths(home)
    with respx.mock as router:
        service = Service(router, pending)
        assert onboard.main([ADDRESS, TOKEN]) == 0

    sent = service.redemptions[0]
    assert service.pending_at_redemption == f"Url={ADDRESS}\nApiKey={sent}\n"
    assert target.read_text() == f"Url={ADDRESS}\nApiKey={sent}\n"
    assert not pending.exists()
    assert service.home_node == 99
    if os.name == "posix":
        assert target.stat().st_mode & 0o777 == 0o600


@pytest.mark.skipif(os.name != "posix", reason="the helper is a POSIX shell script")
def test_onboard_tells_the_next_session_what_the_guide_tells_it(home, capsys):
    guide = Path(__file__).parents[3] / "guides" / "getting-started.md"
    written = re.search(r"```\n(DiVoid is your memory.*?)\n```", guide.read_text("utf-8"), re.S)
    with respx.mock as router:
        Service(router, _paths(home)[1])
        assert onboard.main([ADDRESS, TOKEN]) == 0

    shown = capsys.readouterr().out
    assert f"     {written.group(1)}" in shown.splitlines()
    assert written.group(1).endswith(
        "Never open, print or copy ~/.divoid-mcp/credentials: it holds your key."
    )
    assert (
        "**Your key is in that file and its `.pending` sibling. Never open, print or copy them.**"
        in guide.read_text("utf-8")
    )
    assert f"environment: DIVOID_MCP_CREDENTIALS={_paths(home)[0]}" in shown
    assert "Do not wait for them" in shown


@pytest.mark.skipif(os.name != "posix", reason="the helper is a POSIX shell script")
def test_onboard_memory_line_of_a_second_agent_names_its_own_file(home, capsys, monkeypatch):
    own = home / "my agent" / "second"
    monkeypatch.setenv("DIVOID_MCP_CREDENTIALS", str(own))
    with respx.mock as router:
        Service(router, own.with_name("second.pending"))
        assert onboard.main([ADDRESS, TOKEN]) == 0

    shown = capsys.readouterr().out
    line = next(l for l in shown.splitlines() if "DiVoid is your memory" in l)
    assert line.count(f"DIVOID_MCP_CREDENTIALS='{own}' ~/.divoid-mcp/dv") == 2
    assert line.endswith(f"Never open, print or copy {own}: it holds your key.")
    registration = next(l for l in shown.splitlines() if "In Claude Code:" in l)
    assert f"DIVOID_MCP_CREDENTIALS={own}" in shlex.split(registration)


def test_onboard_rerun_after_lost_answer_uses_saved_key(home, capsys):
    target, pending = _paths(home)
    with respx.mock as router:
        service = Service(router, pending)
        service.lose_answer = True
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert not target.exists()

        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert len(service.redemptions) == 1
    assert target.read_text() == f"Url={ADDRESS}\nApiKey={service.redemptions[0]}\n"
    assert "token was not needed" in capsys.readouterr().out


def test_onboard_output_contains_neither_key_nor_token(home, capsys, caplog):
    target, pending = _paths(home)
    caplog.set_level("DEBUG")
    with respx.mock as router:
        service = Service(router, pending)
        assert onboard.main([ADDRESS, TOKEN]) == 0
        assert onboard.main([ADDRESS, TOKEN, "--replace"]) == 1
        target.unlink()
        assert onboard.main([TOKEN, ADDRESS]) == 1
        assert onboard.main([ADDRESS, TOKEN, "extra"]) == 2
        assert onboard.main([ADDRESS, f"--{TOKEN}"]) == 2
        router.get(f"{ADDRESS}/users/me").mock(side_effect=RuntimeError(f"{TOKEN} leaks"))
        _leave(pending, f"Url={ADDRESS}\nApiKey={service.redemptions[0]}\n")
        assert onboard.main([ADDRESS, TOKEN]) == 1

    captured = capsys.readouterr()
    shown = captured.out + captured.err + caplog.text
    assert "Ready. You are Nova" in captured.out
    assert f"DIVOID_MCP_CREDENTIALS={target}" in captured.out
    for secret in [TOKEN, *service.redemptions]:
        for part in secret.split("."):
            assert part not in shown


@pytest.mark.parametrize("refusal", [401, 400, 500])
def test_failed_onboard_keeps_existing_credentials(home, capsys, refusal):
    target, pending = _paths(home)
    target.parent.mkdir()
    target.write_text(OLD)
    with respx.mock as router:
        _healthy(router)
        router.post(f"{ADDRESS}/apikeys/enrollments/redemptions").respond(refusal, json={})
        assert onboard.main([ADDRESS, TOKEN, "--replace"]) == 1

    assert target.read_text() == OLD
    assert pending.exists() == (refusal != 400)
    if refusal == 401:
        assert "tell your admin now" in capsys.readouterr().err


def test_onboard_without_replace_spends_nothing_when_credentials_exist(home, capsys):
    target, pending = _paths(home)
    target.parent.mkdir()
    target.write_text(OLD)
    with respx.mock as router:
        _healthy(router)
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert [c.request.method for c in router.calls] == ["GET"]

    assert target.read_text() == OLD
    assert not pending.exists()
    assert "--replace" in capsys.readouterr().err


def test_onboard_rerun_finishes_a_failed_home_node(home):
    target, pending = _paths(home)
    with respx.mock as router:
        service = Service(router, pending)
        service.create.mock(return_value=httpx.Response(500, json={}))
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert target.exists() and pending.exists()

        service.create.mock(side_effect=service._create)
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert service.home_node == 99
    assert len(service.redemptions) == 1
    assert not pending.exists()


def test_onboard_reuses_only_an_own_home_node_of_its_name(home):
    with respx.mock as router:
        service = Service(router, _paths(home)[1])
        service.nodes = [
            {"id": 3, "name": "Nova", "ownerId": 8},
            {"id": 4, "name": "Novalis", "ownerId": 7},
            {"id": 5, "name": "Nova", "ownerId": 7},
        ]
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert service.home_node == 5
    assert not service.create.called


def test_onboard_home_node_type_comes_from_the_setting(home, monkeypatch):
    monkeypatch.setenv("DIVOID_MCP_HOME_NODE_TYPE", "person")
    with respx.mock as router:
        service = Service(router, _paths(home)[1])
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert json.loads(service.create.calls.last.request.content) == {
        "type": "person", "name": "Nova",
    }


def test_onboard_read_only_gets_no_home_node_and_says_so(home, capsys):
    with respx.mock as router:
        service = Service(router, _paths(home)[1], permissions=("read",))
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert service.home_node is None
    assert not service.create.called
    assert "may not write" in capsys.readouterr().out


def test_onboard_accepts_the_onboarding_page_address(home):
    with respx.mock as router:
        Service(router, _paths(home)[1])
        assert onboard.main([f"{ADDRESS}/onboarding/", TOKEN]) == 0


def test_onboard_does_not_follow_redirects(home):
    with respx.mock as router:
        _healthy(router)
        router.post(f"{ADDRESS}/apikeys/enrollments/redemptions").respond(
            307, headers={"Location": "https://elsewhere.test/take"}
        )
        elsewhere = router.post("https://elsewhere.test/take").respond(200, json={"userId": 1})
        assert onboard.main([ADDRESS, TOKEN]) == 1

    assert not elsewhere.called


@pytest.mark.parametrize("answer", [
    httpx.Response(401, json={"text": "Authorization header missing"}),
    httpx.Response(200, html="<html></html>"),
])
def test_onboard_wrong_address_saves_and_sends_nothing(home, capsys, answer):
    with respx.mock as router:
        router.get("https://divoid.test/health").mock(return_value=answer)
        assert onboard.main(["https://divoid.test", TOKEN]) == 1
        assert len(router.calls) == 1

    assert not (home / ".divoid-mcp").exists()
    assert "sent no key and no token" in capsys.readouterr().err


OTHER = "https://other.test/api"
SAVED = f"Url={ADDRESS}\nApiKey=SAVEDKEYID00.SAVEDSECRET0000000000000\n"


def _leave(path, content):
    path.parent.mkdir(exist_ok=True)
    path.write_text(content)
    path.chmod(0o600)


def test_onboard_at_another_address_keeps_the_saved_key_and_sends_it_nowhere(home, capsys):
    target, pending = _paths(home)
    with respx.mock as router:
        service = Service(router, pending)
        service.lose_answer = True
        assert onboard.main([ADDRESS, TOKEN]) == 1
        saved = pending.read_text()
        capsys.readouterr()

        router.get(f"{OTHER}/health").respond(200, json="Backend")
        elsewhere = router.route(url__startswith=f"{OTHER}/")
        assert onboard.main([OTHER, TOKEN]) == 1
        assert not elsewhere.called
        assert pending.read_text() == saved
        assert ADDRESS in capsys.readouterr().err

        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert target.read_text() == saved


@pytest.mark.skipif(os.name != "posix", reason="links and file modes are POSIX")
@pytest.mark.parametrize("planted", ["link", 0o640, 0o620, 0o604, 0o602])
def test_onboard_planted_pending_file_is_sent_nowhere(home, capsys, planted):
    target, pending = _paths(home)
    if planted == "link":
        _leave(home / "chosen", SAVED)
        pending.parent.mkdir()
        pending.symlink_to(home / "chosen")
    else:
        _leave(pending, SAVED)
        pending.chmod(planted)
    with respx.mock(assert_all_called=False) as router:
        Service(router, pending)
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert [call.request.url.path for call in router.calls] == ["/api/health"]

    assert not target.exists()
    assert pending.exists()
    error = capsys.readouterr().err
    assert "is not a file of your own" in error
    assert "Do not delete it yet" in error and "only working key" in error


def test_onboard_keeps_an_unusable_pending_file(home, capsys):
    target, pending = _paths(home)
    _leave(pending, "not credentials")
    with respx.mock as router:
        _healthy(router)
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert len(router.calls) == 1

    assert pending.read_text() == "not credentials"
    assert "holds no usable key" in capsys.readouterr().err


def test_onboard_without_replace_keeps_credentials_beside_an_unfinished_run(home, capsys):
    target, pending = _paths(home)
    _leave(target, OLD)
    _leave(pending, SAVED)
    with respx.mock as router:
        _healthy(router)
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert len(router.calls) == 1

    assert (target.read_text(), pending.read_text()) == (OLD, SAVED)
    error = capsys.readouterr().err
    assert "with --replace" in error and "did not use the token" in error


@pytest.mark.parametrize("status", [500, 503])
def test_onboard_unanswered_check_of_the_saved_key_redeems_nothing(home, status):
    target, pending = _paths(home)
    _leave(pending, SAVED)
    with respx.mock as router:
        _healthy(router)
        router.get(f"{ADDRESS}/users/me").respond(status, json={})
        redemption = router.post(f"{ADDRESS}/apikeys/enrollments/redemptions").respond(401)
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert not redemption.called

    assert pending.read_text() == SAVED


def test_onboard_rejected_saved_key_is_kept(home):
    target, pending = _paths(home)
    _leave(pending, SAVED)
    with respx.mock as router:
        _healthy(router)
        router.get(f"{ADDRESS}/users/me").respond(401, json={})
        router.post(f"{ADDRESS}/apikeys/enrollments/redemptions").respond(400, json={})
        assert onboard.main([ADDRESS, TOKEN]) == 1

    assert pending.read_text() == SAVED


def test_onboard_does_not_overwrite_a_key_saved_during_its_run(home, monkeypatch):
    target, pending = _paths(home)
    make = onboard._new_key

    def make_while_another_run_saves():
        _leave(pending, SAVED)
        return make()

    monkeypatch.setattr(onboard, "_new_key", make_while_another_run_saves)
    with respx.mock as router:
        _healthy(router)
        assert onboard.main([ADDRESS, TOKEN]) == 1
        assert len(router.calls) == 1

    assert pending.read_text() == SAVED


def test_onboard_makes_a_key_of_the_service_format(home):
    with respx.mock as router:
        service = Service(router, _paths(home)[1])
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert re.fullmatch(r"[A-Z0-9]{12}\.[A-Z0-9]{24}", service.redemptions[0])


def test_onboard_keeps_an_existing_home_node(home):
    with respx.mock as router:
        service = Service(router, _paths(home)[1])
        service.home_node = 12
        patch = router.patch(f"{ADDRESS}/users/me")
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert service.home_node == 12
    assert not patch.called and not service.create.called


def test_onboard_sends_a_name_with_a_comma_twice_so_it_is_not_split(home):
    with respx.mock as router:
        service = Service(router, _paths(home)[1])
        service.name = "No,va"
        assert onboard.main([ADDRESS, TOKEN]) == 0
        listing = next(c.request for c in router.calls if c.request.url.path == "/api/nodes")

    assert listing.url.params.get_list("name") == ["No,va", "No,va"]


def test_onboard_succeeds_when_the_console_cannot_encode_the_name(home, monkeypatch):
    raw = io.BytesIO()
    console = io.TextIOWrapper(raw, encoding="cp1252", newline="\n")
    monkeypatch.setattr(sys, "stdout", console)
    with respx.mock as router:
        service = Service(router, _paths(home)[1])
        service.name = "\u0141una \u65e5\u672c"
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert b"DIVOID_MCP_CREDENTIALS=" in raw.getvalue()


def test_onboard_leaves_out_a_path_the_console_cannot_show(home, monkeypatch):
    monkeypatch.setenv("DIVOID_MCP_CREDENTIALS", str(home / "\u0141ukasz" / "credentials"))
    pending = home / "\u0141ukasz" / "credentials.pending"
    raw = io.BytesIO()
    monkeypatch.setattr(sys, "stdout", io.TextIOWrapper(raw, encoding="cp1252", newline="\n"))
    with respx.mock as router:
        service = Service(router, pending)
        assert onboard.main([ADDRESS, TOKEN]) == 0
        shown = raw.getvalue().decode("cp1252")
        assert "PYTHONIOENCODING=utf-8" in shown
        assert "u0141" not in shown and "claude mcp add" not in shown

        raw = io.BytesIO()
        monkeypatch.setattr(sys, "stdout", io.TextIOWrapper(raw, encoding="utf-8", newline="\n"))
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert "\u0141ukasz" in raw.getvalue().decode("utf-8")
    assert len(service.redemptions) == 1
    assert not pending.exists()


def test_onboard_saves_the_key_on_a_file_system_without_hard_links(home, monkeypatch):
    def refuse(*arguments):
        raise PermissionError(1, "Operation not permitted")

    monkeypatch.setattr(onboard.os, "link", refuse)
    target, pending = _paths(home)
    with respx.mock as router:
        service = Service(router, pending)
        assert onboard.main([ADDRESS, TOKEN]) == 0

    saved = f"Url={ADDRESS}\nApiKey={service.redemptions[0]}\n"
    assert (service.pending_at_redemption, target.read_text()) == (saved, saved)
    assert not list(target.parent.glob("*.tmp"))


def test_onboard_rerun_prints_a_report_that_could_not_be_written(home, monkeypatch, capsys):
    target, pending = _paths(home)
    report = onboard._report

    def broken(*arguments):
        raise BrokenPipeError(32, "Broken pipe")

    with respx.mock as router:
        Service(router, pending)
        monkeypatch.setattr(onboard, "_report", broken)
        assert onboard.main([ADDRESS, TOKEN]) == 1
        monkeypatch.setattr(onboard, "_report", report)
        assert onboard.main([ADDRESS, TOKEN]) == 0

    assert "Ready. You are Nova" in capsys.readouterr().out


def test_cli_dispatches_onboard(monkeypatch):
    seen = []
    monkeypatch.setattr(onboard, "main", lambda arguments: seen.append(arguments) or 0)
    monkeypatch.setattr(sys, "argv", ["divoid-mcp", "onboard", ADDRESS, TOKEN])

    assert cli.main() == 0
    assert seen == [[ADDRESS, TOKEN]]


def _credentials(tmp_path, name, key):
    path = tmp_path / name
    path.write_text(f"Url=https://{name}.test/api\nApiKey={key}\n")
    return path


def test_named_credentials_file_wins_over_legacy_and_loses_to_environment(tmp_path):
    named = _credentials(tmp_path, "named", "NAMED.KEY")
    legacy = _credentials(tmp_path, "legacy", "LEGACY.KEY")

    config = load_secret(env={"DIVOID_MCP_CREDENTIALS": str(named)}, path=legacy)
    assert (config.api_key, config.source) == ("NAMED.KEY", f"credentials:{named}")

    env = {
        "DIVOID_MCP_CREDENTIALS": str(named),
        "DIVOID_MCP_URL": "https://env.test/api",
        "DIVOID_MCP_API_KEY": "ENV.KEY",
    }
    assert load_secret(env=env, path=legacy).api_key == "ENV.KEY"


def test_unusable_named_credentials_file_does_not_fall_back(tmp_path, caplog):
    legacy = _credentials(tmp_path, "legacy", "LEGACY.KEY")

    with pytest.raises(SystemExit):
        load_secret(env={"DIVOID_MCP_CREDENTIALS": str(tmp_path / "absent")}, path=legacy)

    assert "absent does not exist" in caplog.text
