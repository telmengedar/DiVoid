"""Unit tests for `divoid-mcp release`."""

from __future__ import annotations

import sys

import httpx
import pytest
import respx

from divoid_mcp import cli, release

ADDRESS = "https://divoid.test/api"
OWN_KEY = "OWNKEYID0000.OWNSECRET000000000000000"
KEY_ID = "TARGETID0000"
RELEASE = "1900000000-ABCDEF0123456789"
ANSWER = {
    "release": RELEASE,
    "expiresAt": "2030-03-17T17:46:40Z",
    "keyId": KEY_ID,
    "userId": 17,
    "name": "Nova",
    "permissions": ["read", "write"],
}


@pytest.fixture
def credentials(monkeypatch):
    monkeypatch.setenv("DIVOID_MCP_URL", f"{ADDRESS}/")
    monkeypatch.setenv("DIVOID_MCP_API_KEY", OWN_KEY)


def test_release_prints_user_and_release_but_no_key(credentials, capsys):
    with respx.mock as router:
        route = router.post(f"{ADDRESS}/apikeys/{KEY_ID}/releases").respond(200, json=ANSWER)
        assert release.main([KEY_ID]) == 0

    request = route.calls.last.request
    assert request.headers["authorization"] == f"Bearer {OWN_KEY}"
    assert request.content == b""
    output = capsys.readouterr()
    assert f"Release for key {KEY_ID} of Nova (user 17), permissions: read, write." in output.out
    assert "until 2030-03-17T17:46:40Z" in output.out
    assert f"\n{RELEASE}\n" in output.out
    assert "divoid-mcp exchange <release>" in output.out
    assert "Never send it through DiVoid" in output.out
    assert "proves nothing" in output.out
    assert "Compare the name above" in output.out
    assert OWN_KEY.split(".")[1] not in output.out + output.err


def test_release_uses_the_credentials_file_of_the_server(tmp_path, monkeypatch):
    for name in ("DIVOID_MCP_URL", "DIVOID_MCP_API_KEY"):
        monkeypatch.delenv(name, raising=False)
    file = tmp_path / "credentials"
    file.write_text(f"Url={ADDRESS}\nApiKey={OWN_KEY}\n")
    monkeypatch.setenv("DIVOID_MCP_CREDENTIALS", str(file))
    with respx.mock as router:
        route = router.post(f"{ADDRESS}/apikeys/{KEY_ID}/releases").respond(200, json=ANSWER)
        assert release.main([KEY_ID]) == 0

    assert route.calls.last.request.headers["authorization"] == f"Bearer {OWN_KEY}"


@pytest.mark.parametrize("status, body, shown", [
    (400, {"text": "A disabled key."}, "refuses (HTTP 400): A disabled key."),
    (401, {"text": "API key not recognised"}, "refuses (HTTP 401): API key not recognised"),
    (403, {"text": "Not your own."}, "refuses (HTTP 403): Not your own."),
    (404, {"text": "No such key."}, "refuses (HTTP 404): No such key."),
    (404, {}, "offers no release (HTTP 404); it needs a newer DiVoid"),
    (405, {}, "offers no release (HTTP 405); it needs a newer DiVoid"),
    (500, {}, "answered HTTP 500"),
])
def test_release_refused_shows_the_reason(credentials, capsys, status, body, shown):
    with respx.mock as router:
        router.post(f"{ADDRESS}/apikeys/{KEY_ID}/releases").respond(status, json=body)
        assert release.main([KEY_ID]) == 1

    output = capsys.readouterr()
    assert shown in output.err
    assert output.out == ""
    assert OWN_KEY.split(".")[1] not in output.err


def test_release_redirect_is_not_followed(credentials, capsys):
    with respx.mock(assert_all_called=False) as router:
        redirect = router.post(f"{ADDRESS}/apikeys/{KEY_ID}/releases").respond(
            307, headers={"location": "https://elsewhere.test/collect"}
        )
        elsewhere = router.post("https://elsewhere.test/collect").respond(200, json=ANSWER)
        assert release.main([KEY_ID]) == 1

        assert redirect.called
        assert not elsewhere.called
    assert "answered HTTP 307" in capsys.readouterr().err


@pytest.mark.parametrize("arguments", [
    [], [""], [OWN_KEY], ["--force"], [KEY_ID, KEY_ID],
    [KEY_ID[:11]], [KEY_ID + "A"], [KEY_ID.lower()], ["TARGET/D0000"], [f"{KEY_ID}\n"],
    [OWN_KEY.split(".")[1]],
])
def test_release_wrong_arguments_send_nothing(credentials, capsys, arguments):
    with respx.mock(assert_all_called=False) as router:
        assert release.main(arguments) == 2

        assert not router.calls
    output = capsys.readouterr()
    assert "usage: divoid-mcp release <key id>" in output.err
    shown = (output.out + output.err).replace("usage: divoid-mcp release <key id>", "")
    assert not any(argument and argument in shown for argument in arguments)


def test_release_unexpected_error_names_only_its_type(credentials, capsys):
    with respx.mock as router:
        router.post(f"{ADDRESS}/apikeys/{KEY_ID}/releases").mock(
            side_effect=RuntimeError(f"sent {OWN_KEY}")
        )
        assert release.main([KEY_ID]) == 1

    assert capsys.readouterr().err == "release failed: unexpected RuntimeError\n"


def test_release_without_answer_says_so(credentials, capsys):
    with respx.mock as router:
        router.post(f"{ADDRESS}/apikeys/{KEY_ID}/releases").mock(
            side_effect=httpx.ConnectError("refused")
        )
        assert release.main([KEY_ID]) == 1

    assert "no answer from" in capsys.readouterr().err


def test_main_release_argument_runs_the_command(monkeypatch, capsys):
    monkeypatch.setattr(sys, "argv", ["divoid-mcp", "release", "--help"])

    assert cli.main() == 0
    assert capsys.readouterr().out == "usage: divoid-mcp release <key id>\n"
