"""Unit tests for `divoid-mcp exchange`."""

from __future__ import annotations

import errno
import json
import os
import re
import sys
from pathlib import Path

import httpx
import pytest
import respx

from divoid_mcp import cli, exchange

ADDRESS = "https://divoid.test/api"
OLD_KEY = "OLDKEYID0000.OLDSECRET000000000000000"
OTHER_KEY = "SAVEDKEY0000.SAVEDSECRET0000000000000"
RELEASE = "1900000000-ABCDEF0123456789"
KEY_ID = OLD_KEY.split(".")[0]
REASON = "An exchange needs a valid release for this key."
CONTENT = f"Url={ADDRESS}\nApiKey={OLD_KEY}\n"


@pytest.fixture
def home(tmp_path, monkeypatch):
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    monkeypatch.delenv("DIVOID_MCP_CREDENTIALS", raising=False)
    return tmp_path


class Service:
    """A stand-in for the DiVoid service: the keys which log in and the exchange route."""

    def __init__(self, router, pending):
        self.pending = pending
        self.keys = {OLD_KEY}
        self.answer: int | None = None
        self.answer_text: str | None = REASON
        self.lose_answer = False
        self.keep_old = False
        self.accept_new = True
        self.pending_at_exchange = None
        self.during_exchange = None
        self.sent: list[str] = []
        self.releases: list[str] = []
        router.get(f"{ADDRESS}/users/me").mock(side_effect=self._me)
        router.post(f"{ADDRESS}/apikeys/me/exchanges").mock(side_effect=self._exchange)

    def _bearer(self, request):
        return request.headers["authorization"].removeprefix("Bearer ")

    def _me(self, request):
        if self._bearer(request) not in self.keys:
            return httpx.Response(401, json={})
        return httpx.Response(200, json={"id": 17, "name": "Nova", "permissions": ["read", "write"]})

    def _exchange(self, request):
        body = json.loads(request.content)
        key = body["key"]
        self.releases.append(body["release"])
        self.pending_at_exchange = self.pending.read_text() if self.pending.exists() else None
        self.sent.append(key)
        if self.during_exchange:
            hook, self.during_exchange = self.during_exchange, None
            hook()
        if self.answer is not None:
            return httpx.Response(
                self.answer, json={"text": self.answer_text} if self.answer_text else None
            )
        if self._bearer(request) not in self.keys:
            return httpx.Response(401, json={})
        if not self.keep_old:
            self.keys.remove(self._bearer(request))
        if self.accept_new:
            self.keys.add(key)
        if self.lose_answer:
            raise httpx.ReadTimeout("answer lost", request=request)
        return httpx.Response(200, json={"userId": 17, "name": "Nova"})


def _files(home, content=CONTENT):
    target = home / ".divoid-mcp" / "credentials"
    target.parent.mkdir()
    target.write_bytes(content.encode())
    return target, target.with_name("credentials.pending")


def _saved(pending, key=OTHER_KEY, address=ADDRESS):
    pending.write_text(f"Url={address}\nApiKey={key}\n")
    pending.chmod(0o600)


def test_exchange_saves_key_before_sending(home, capsys):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        assert exchange.main([RELEASE]) == 0

    sent = service.sent[0]
    assert re.fullmatch(r"[A-Z0-9]{12}\.[A-Z0-9]{24}", sent)
    assert service.releases == [RELEASE]
    assert service.pending_at_exchange == f"Url={ADDRESS}\nApiKey={sent}\n"
    assert target.read_text() == f"Url={ADDRESS}\nApiKey={sent}\n"
    assert not pending.exists()
    shown = capsys.readouterr().out
    assert "You are Nova (user 17), permissions: read, write." in shown
    assert "New key: HTTP 200. Old key: HTTP 401." in shown
    if os.name == "posix":
        assert target.stat().st_mode & 0o777 == 0o600


def test_exchange_rerun_after_lost_answer_uses_saved_key(home, capsys):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        service.lose_answer = True
        assert exchange.main([RELEASE]) == 1
        assert target.read_text() == CONTENT
        assert pending.read_text() == f"Url={ADDRESS}\nApiKey={service.sent[0]}\n"
        service.lose_answer = False

        assert exchange.main([RELEASE]) == 0

    assert len(service.sent) == 1
    assert target.read_text() == f"Url={ADDRESS}\nApiKey={service.sent[0]}\n"
    assert not pending.exists()


def test_exchange_sends_a_saved_key_which_does_not_work_yet(home):
    target, pending = _files(home)
    _saved(pending)
    with respx.mock as router:
        service = Service(router, pending)
        assert exchange.main([RELEASE]) == 0

    assert service.sent == [OTHER_KEY]
    assert OTHER_KEY in target.read_text()
    assert not pending.exists()


def test_exchange_replaces_only_the_key_line(home, monkeypatch):
    content = f"# keep {OLD_KEY}\r\nUrl={ADDRESS}/\r\n  ApiKey={OLD_KEY}\r\nExtra=1\r\nLast=no newline"
    target = home / "named"
    target.write_bytes(content.encode())
    monkeypatch.setenv("DIVOID_MCP_CREDENTIALS", str(target))
    with respx.mock as router:
        service = Service(router, home / "named.pending")
        assert exchange.main([RELEASE]) == 0

    expected = content.replace(f"  ApiKey={OLD_KEY}", f"  ApiKey={service.sent[0]}")
    assert target.read_bytes() == expected.encode()


@pytest.mark.parametrize("fault", [None, "lose_answer", "keep_old", 400, 403, 405, 500])
def test_exchange_output_contains_no_key(home, capsys, fault):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        if isinstance(fault, str):
            setattr(service, fault, True)
        else:
            service.answer = fault
        assert exchange.main([RELEASE]) == (0 if fault is None else 1)

    output = capsys.readouterr()
    shown = output.out + output.err
    assert shown.strip()
    for key in (OLD_KEY, service.sent[0]):
        assert key not in shown
        assert key.split(".")[1] not in shown
    assert RELEASE not in shown


@pytest.mark.parametrize("status, reason", [
    (400, "rejected the new key (HTTP 400)"),
    (403, f"refuses this exchange (HTTP 403): {REASON}"),
    (404, f"refuses this exchange (HTTP 404): {REASON}"),
    (404, "offers no key exchange (HTTP 404); it needs a newer DiVoid"),
    (405, "offers no key exchange (HTTP 405); it needs a newer DiVoid"),
])
def test_exchange_refused_new_key_is_discarded(home, capsys, status, reason):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        service.answer = status
        service.answer_text = None if "offers no" in reason else REASON
        assert exchange.main([RELEASE]) == 1

    assert service.sent
    assert target.read_text() == CONTENT
    assert not pending.exists()
    shown = capsys.readouterr().err
    assert reason in shown
    assert "The old key stays valid." in shown


def test_exchange_refused_saved_key_is_kept(home, capsys):
    target, pending = _files(home)
    _saved(pending)
    with respx.mock as router:
        service = Service(router, pending)
        service.answer = 400
        assert exchange.main([RELEASE]) == 1

    assert service.sent == [OTHER_KEY]
    assert OTHER_KEY in pending.read_text()
    assert "remove that file" in capsys.readouterr().err


def test_exchange_refused_release_keeps_the_saved_key_for_the_next_one(home, capsys):
    target, pending = _files(home)
    _saved(pending)
    with respx.mock as router:
        service = Service(router, pending)
        service.answer = 403
        assert exchange.main([RELEASE]) == 1
        shown = capsys.readouterr().err
        service.answer = None

        assert exchange.main([RELEASE]) == 0

    assert "is sent again with the next release" in shown
    assert "remove that file" not in shown
    assert service.sent == [OTHER_KEY, OTHER_KEY]
    assert OTHER_KEY in target.read_text()


def test_exchange_without_release_names_the_key_and_changes_nothing(home, capsys):
    target, pending = _files(home)
    before = sorted(target.parent.iterdir())
    with respx.mock(assert_all_called=False) as router:
        service = Service(router, pending)
        assert exchange.main([]) == 1

        assert router.calls
    assert service.sent == []
    assert sorted(target.parent.iterdir()) == before
    assert target.read_text() == CONTENT
    shown = capsys.readouterr()
    assert f"key id {KEY_ID} of Nova (user 17)" in shown.err
    assert f"divoid-mcp release {KEY_ID}" in shown.err
    assert "Nothing was changed." in shown.err
    assert OLD_KEY.split(".")[1] not in shown.out + shown.err


def test_exchange_without_release_and_a_dead_key_names_no_release(home, capsys):
    target, pending = _files(home)
    with respx.mock(assert_all_called=False) as router:
        service = Service(router, pending)
        service.keys = set()
        assert exchange.main([]) == 1

        assert router.calls
    assert not pending.exists()
    shown = capsys.readouterr().err
    assert "does not work, so it cannot be exchanged" in shown
    assert "divoid-mcp release" not in shown


def test_exchange_finishes_a_working_saved_key_without_release(home):
    target, pending = _files(home)
    _saved(pending)
    with respx.mock(assert_all_called=False) as router:
        service = Service(router, pending)
        service.keys = {OTHER_KEY}
        assert exchange.main([]) == 0

    assert service.sent == []
    assert OTHER_KEY in target.read_text()
    assert not pending.exists()


def test_exchange_without_release_keeps_a_saved_key_which_does_not_work(home, capsys):
    target, pending = _files(home)
    _saved(pending)
    with respx.mock(assert_all_called=False) as router:
        service = Service(router, pending)
        assert exchange.main([]) == 1

    assert service.sent == []
    assert target.read_text() == CONTENT
    assert OTHER_KEY in pending.read_text()
    assert f"divoid-mcp release {KEY_ID}" in capsys.readouterr().err


def test_exchange_server_error_keeps_the_saved_key(home):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        service.answer = 500
        assert exchange.main([RELEASE]) == 1

    assert target.read_text() == CONTENT
    assert service.sent[0] in pending.read_text()


@pytest.mark.parametrize("situation", ["old_key_dead", "new_key_refused"])
def test_exchange_neither_key_works(home, capsys, situation):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        if situation == "old_key_dead":
            service.keys = set()
        else:
            service.accept_new = False
        assert exchange.main([RELEASE]) == 1

    assert service.sent
    assert target.read_text() == CONTENT
    assert "neither the new nor the old key works" in capsys.readouterr().err


def test_exchange_old_key_still_working_leaves_the_file(home, capsys):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        service.keep_old = True
        assert exchange.main([RELEASE]) == 1

    assert target.read_text() == CONTENT
    assert service.sent[0] in pending.read_text()
    assert "the old one still does too" in capsys.readouterr().err


def test_exchange_pending_copy_of_the_current_key_makes_a_new_key(home):
    target, pending = _files(home)
    _saved(pending, key=OLD_KEY)
    with respx.mock as router:
        service = Service(router, pending)
        assert exchange.main([RELEASE]) == 0

    assert service.sent[0] != OLD_KEY
    assert service.sent[0] in target.read_text()
    assert not pending.exists()


def test_exchange_key_saved_for_another_address_is_sent_nowhere(home, capsys):
    target, pending = _files(home)
    _saved(pending, address="https://other.test/api")
    with respx.mock(assert_all_called=False) as router:
        service = Service(router, pending)
        assert exchange.main([RELEASE]) == 1

        assert not router.calls
    assert service.sent == []
    assert OTHER_KEY in pending.read_text()
    assert "https://other.test/api" in capsys.readouterr().err


@pytest.mark.parametrize("content", [None, "Url=https://divoid.test/api\n"])
def test_exchange_without_usable_credentials_sends_nothing(home, capsys, content):
    if content is not None:
        _files(home, content)
    with respx.mock(assert_all_called=False) as router:
        assert exchange.main([RELEASE]) == 1

        assert not router.calls
    assert "holds no usable address and key" in capsys.readouterr().err


def _fail_replacing(monkeypatch, path):
    replace = os.replace

    def failing(source, destination):
        if Path(destination) == path:
            raise OSError(errno.EBUSY, "Device or resource busy", str(destination))
        replace(source, destination)

    monkeypatch.setattr(os, "replace", failing)


def test_exchange_failed_replacement_keeps_the_working_key(home, monkeypatch, capsys):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        with monkeypatch.context() as broken:
            _fail_replacing(broken, target)
            assert exchange.main([RELEASE]) == 1
        new = service.sent[0]
        assert service.keys == {new}
        assert target.read_text() == CONTENT
        assert pending.read_text() == f"Url={ADDRESS}\nApiKey={new}\n"
        assert "Device or resource busy" in capsys.readouterr().err

        assert exchange.main([RELEASE]) == 0

    assert target.read_text() == f"Url={ADDRESS}\nApiKey={new}\n"


def test_exchange_key_line_changed_during_the_swap_keeps_the_new_key(home, capsys):
    target, pending = _files(home)
    changed = f"Url={ADDRESS}\nApiKey={OTHER_KEY}\n"
    with respx.mock as router:
        service = Service(router, pending)
        service.during_exchange = lambda: target.write_text(changed)
        assert exchange.main([RELEASE]) == 1

    assert target.read_text() == changed
    assert service.sent[0] in pending.read_text()
    output = capsys.readouterr()
    assert "changed during this run" in output.err
    assert "Exchanged" not in output.out


def test_exchange_second_run_during_the_first_does_nothing(home, capsys):
    target, pending = _files(home)
    second = []
    with respx.mock as router:
        service = Service(router, pending)
        service.during_exchange = lambda: second.append(exchange.main([RELEASE]))
        assert exchange.main([RELEASE]) == 0

    assert second == [1]
    assert len(service.sent) == 1
    assert service.sent[0] in target.read_text()
    assert "another exchange of" in capsys.readouterr().err


def test_exchange_after_an_earlier_run_takes_the_lock_again(home):
    target, pending = _files(home)
    with respx.mock as router:
        service = Service(router, pending)
        assert exchange.main([RELEASE]) == 0
        assert exchange.main([RELEASE]) == 0

    assert len(service.sent) == 2
    assert service.sent[1] in target.read_text()


@pytest.mark.skipif(os.name != "posix", reason="links and file modes are POSIX")
@pytest.mark.parametrize("planted", ["link", "dangling_link", "group_readable", "other_owner"])
def test_exchange_planted_pending_file_is_sent_nowhere(home, monkeypatch, capsys, planted):
    target, pending = _files(home)
    chosen = home / "chosen"
    if planted in ("link", "dangling_link"):
        if planted == "link":
            _saved(chosen)
        pending.symlink_to(chosen)
    else:
        _saved(pending)
    if planted == "group_readable":
        pending.chmod(0o640)
    if planted == "other_owner":
        user = os.geteuid()
        monkeypatch.setattr(os, "geteuid", lambda: user + 1)

    with respx.mock(assert_all_called=False) as router:
        Service(router, pending)
        assert exchange.main([RELEASE]) == 1

        assert not router.calls
    assert target.read_text() == CONTENT
    assert pending.is_symlink() == planted.endswith("link")
    assert "is not a file of your own" in capsys.readouterr().err


@pytest.mark.skipif(os.name != "posix", reason="links and file modes are POSIX")
def test_exchange_linked_credentials_file_replaces_the_real_file(home):
    real = home / "real"
    real.write_text(CONTENT)
    link = home / ".divoid-mcp" / "credentials"
    link.parent.mkdir()
    link.symlink_to(real)
    with respx.mock as router:
        service = Service(router, home / "real.pending")
        assert exchange.main([RELEASE]) == 0

    assert link.is_symlink()
    assert real.read_text() == f"Url={ADDRESS}\nApiKey={service.sent[0]}\n"
    assert not (home / "real.pending").exists()


def test_exchange_redirect_is_not_followed(home, capsys):
    target, pending = _files(home)
    with respx.mock(assert_all_called=False) as router:
        service = Service(router, pending)
        router.post(f"{ADDRESS}/apikeys/me/exchanges").respond(
            307, headers={"location": "https://elsewhere.test/collect"}
        )
        elsewhere = router.post("https://elsewhere.test/collect").respond(200, json={})
        assert exchange.main([RELEASE]) == 1

        assert not elsewhere.called
    assert service.keys == {OLD_KEY}
    assert target.read_text() == CONTENT
    assert "answered HTTP 307" in capsys.readouterr().err


def test_exchange_unexpected_error_names_only_its_type(home, capsys):
    target, pending = _files(home)
    with respx.mock as router:
        Service(router, pending)
        router.get(f"{ADDRESS}/users/me").mock(side_effect=RuntimeError(f"sent {OLD_KEY}"))
        router.post(f"{ADDRESS}/apikeys/me/exchanges").respond(401)
        assert exchange.main([RELEASE]) == 1

    assert capsys.readouterr().err == "exchange failed: unexpected RuntimeError\n"
    assert target.read_text() == CONTENT


@pytest.mark.parametrize("arguments", [[OLD_KEY], ["--force"], [RELEASE, RELEASE]])
def test_exchange_argument_which_is_no_release_sends_nothing(home, capsys, arguments):
    _files(home)
    with respx.mock(assert_all_called=False) as router:
        assert exchange.main(arguments) == 2

        assert not router.calls
    shown = capsys.readouterr().err
    assert "usage: divoid-mcp exchange [<release>]" in shown
    assert OLD_KEY not in shown


def test_main_exchange_argument_runs_the_command(monkeypatch, capsys):
    monkeypatch.setattr(sys, "argv", ["divoid-mcp", "exchange", "--help"])

    assert cli.main() == 0
    assert capsys.readouterr().out == "usage: divoid-mcp exchange [<release>]\n"
