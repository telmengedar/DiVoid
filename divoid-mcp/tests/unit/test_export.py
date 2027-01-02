"""Unit tests for `divoid-mcp export`, against an in-memory DiVoid behind the HTTP transport."""

from __future__ import annotations

import hashlib
import io
import json
import os
import re
import stat
import zipfile
from collections.abc import Callable
from pathlib import Path
from typing import Any

import httpx
import pytest
import respx

from divoid_mcp import cli, export, export_source
from divoid_mcp.version import __version__

ADDRESS = "https://divoid.test/api"
KEY = "EXPORTKEY000.SECRETSECRETSECRET000000"
NAME_MARK = "Quarzlampe"
BODY_MARK = "Nebelhorn"


class FakeDivoid:
    """Answers the GET requests of the export from dictionaries which a test may change."""

    def __init__(self, page_cap: int = 500) -> None:
        self.nodes: dict[int, dict[str, Any]] = {}
        self.contents: dict[int, bytes] = {}
        self.links: list[dict[str, Any]] = []
        self.paths: dict[str, list[int]] = {}
        self.requests: list[httpx.Request] = []
        self.hook: Callable[[httpx.Request], httpx.Response | None] = lambda request: None
        self.page_cap = page_cap
        self.touches = 0

    def add(
        self, node_id: int, content: bytes | None = None, **fields: Any
    ) -> dict[str, Any]:
        node = {
            "id": node_id,
            "type": "note",
            "name": f"{NAME_MARK} {node_id}",
            "status": None,
            "rootNodeId": None,
            "x": 1.5,
            "y": -2.0,
            "access": "Read, Write",
            "skipEmbedding": False,
            "ownerId": 5,
            "created": "2030-01-01T10:00:00.1234567",
            "lastUpdate": "2030-01-02T10:00:00.7654321",
            "contentType": None,
            **fields,
        }
        self.nodes[node_id] = node
        if content is not None:
            node["contentType"] = node["contentType"] or "text/plain"
            self.contents[node_id] = content
        return node

    def link(
        self, source: int, target: int, kind: str = "None", context: str | None = None
    ) -> None:
        self.links.append(
            {"sourceId": source, "targetId": target, "linkType": kind, "context": context}
        )

    def touch(self, node_id: int, content: bytes) -> None:
        self.contents[node_id] = content
        self.touches += 1
        self.nodes[node_id]["lastUpdate"] = f"2030-02-01T00:00:00.000000{self.touches}"

    def content_requests(self, node_id: int) -> int:
        return sum(r.url.path == f"/api/nodes/{node_id}/content" for r in self.requests)

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        answer = self.hook(request)
        if answer is not None:
            return answer
        path = request.url.path.removeprefix("/api/")
        if path == "users/me":
            return httpx.Response(200, json={"id": 5, "name": NAME_MARK})
        if path == "nodes":
            return httpx.Response(200, json=self._page(request.url.params))
        match = re.fullmatch(r"nodes/(\d+)/content", path)
        assert match, path
        content = self.contents.get(int(match[1]))
        if content is None:
            return httpx.Response(404, json={"text": NAME_MARK})
        return httpx.Response(200, content=content)

    def _page(self, params: httpx.QueryParams) -> dict[str, Any]:
        rows = sorted(self.nodes.values(), key=lambda n: n["id"])
        if "id" in params:
            ids = {int(v) for v in params.get_list("id")}
            rows = [n for n in rows if n["id"] in ids]
        if "rootNodeId" in params:
            rows = [n for n in rows if n["rootNodeId"] == int(params["rootNodeId"])]
        if params.get("path", "").strip():
            rows = [n for n in rows if n["id"] in self.paths.get(params["path"], [])]
        for key in ("status", "name"):
            patterns = params.get_list(key)
            assert len(patterns) != 1, "a single value would be split at its commas"
            if patterns:
                rows = [n for n in rows if any(_like(p, n[key]) for p in patterns)]
        start = int(params.get("continue", "0"))
        page = rows[start : start + min(int(params["count"]), self.page_cap)]
        with_links = "linkDetails" in params.get_list("fields")
        return {
            "result": [self._row(n, with_links) for n in page],
            "total": len(rows),
        }

    def _row(self, node: dict[str, Any], with_links: bool) -> dict[str, Any]:
        row = {key: value for key, value in node.items() if value is not None}
        if with_links:
            row["linkDetails"] = [
                {key: value for key, value in link.items() if value is not None}
                for link in reversed(self.links)
                if node["id"] in (link["sourceId"], link["targetId"])
                and link["sourceId"] in self.nodes
                and link["targetId"] in self.nodes
            ]
        return row


def _like(pattern: str, value: str | None) -> bool:
    if value is None:
        return False
    expression = "".join(
        ".*" if c == "%" else "." if c == "_" else re.escape(c) for c in pattern
    )
    return re.fullmatch(expression, value, re.DOTALL) is not None


@pytest.fixture(autouse=True)
def credentials(monkeypatch):
    monkeypatch.setenv("DIVOID_MCP_URL", f"{ADDRESS}/")
    monkeypatch.setenv("DIVOID_MCP_API_KEY", KEY)
    pauses: list[float] = []
    monkeypatch.setattr(export_source.time, "sleep", pauses.append)
    return pauses


def _run(fake: FakeDivoid, *arguments: str) -> int:
    with respx.mock as router:
        router.route().mock(side_effect=fake)
        return export.main(list(arguments))


def _lines(target: Path, name: str) -> list[dict[str, Any]]:
    text = (target / name).read_text(encoding="utf-8")
    return [json.loads(line) for line in text.split("\n") if line]


def _ids(target: Path) -> list[int]:
    return [record["id"] for record in _lines(target, "nodes.jsonl")]


def _manifest(target: Path) -> dict[str, Any]:
    return json.loads((target / "manifest.json").read_text(encoding="utf-8"))


def test_main_rootPathAndId_writesUnionOnceWithRoot(tmp_path):
    fake = FakeDivoid()
    fake.add(1)
    fake.add(2, rootNodeId=1)
    fake.add(3)
    fake.add(4)
    fake.add(5)
    fake.paths["[id:9]/[]"] = [2, 3]

    code = _run(
        fake, "--root", "1", "--path", "[id:9]/[]", "--id", "4", "--id", "2",
        "--target", str(tmp_path / "out"),
    )

    assert code == 0
    assert _ids(tmp_path / "out") == [1, 2, 3, 4]


def test_main_exclusions_applyToWholeUnionAndKeepNodesWithoutStatus(tmp_path):
    fake = FakeDivoid()
    fake.add(1)
    fake.add(2, rootNodeId=1, status="done,old")
    fake.add(3, rootNodeId=1, type="scrap")
    fake.add(4, rootNodeId=1, name="draft, second")
    fake.add(5, rootNodeId=1)
    fake.add(6, rootNodeId=1, status="open")
    fake.add(7, status="done,old")
    fake.paths["[type:note]"] = [7]

    code = _run(
        fake, "--root", "1", "--path", "[type:note]", "--id", "2",
        "--exclude-status", "done,old", "--exclude-type", "scrap",
        "--exclude-name", "draft, %", "--exclude-id", "5",
        "--target", str(tmp_path / "out"),
    )

    assert code == 0
    assert _ids(tmp_path / "out") == [1, 6]
    assert _manifest(tmp_path / "out")["selection"] == {
        "roots": [1], "paths": ["[type:note]"], "ids": [2], "excludeStatus": ["done,old"],
        "excludeType": ["scrap"], "excludeName": ["draft, %"], "excludeIds": [5],
        "changedSince": None,
    }


def test_main_changedSince_keepsNodesFromThatInstantOn(tmp_path):
    fake = FakeDivoid()
    fake.add(1, lastUpdate="2030-05-01T11:59:59.9999990")
    fake.add(2, lastUpdate="2030-05-01T12:00:00")
    fake.add(3, lastUpdate="2030-05-02T00:00:00.0000001")

    code = _run(
        fake, "--id", "1", "--id", "2", "--id", "3",
        "--changed-since", "2030-05-01T14:00:00+02:00", "--target", str(tmp_path / "out"),
    )

    assert code == 0
    assert _ids(tmp_path / "out") == [2, 3]
    assert _manifest(tmp_path / "out")["selection"]["changedSince"] == "2030-05-01T12:00:00+00:00"


def test_main_moreThanOnePage_exportsEveryNodeWhateverTheServicePageSizeIs(tmp_path):
    fake = FakeDivoid(page_cap=3)
    for node_id in range(1, 11):
        fake.add(node_id, rootNodeId=100)
    fake.add(100)

    assert _run(fake, "--root", "100", "--target", str(tmp_path / "out")) == 0

    assert _ids(tmp_path / "out") == [*range(1, 11), 100]


def test_main_contentOfEveryKind_isStoredByteForByte(tmp_path):
    archive = io.BytesIO()
    with zipfile.ZipFile(archive, "w") as handle:
        handle.writestr("a.txt", "a")
    contents = {
        1: "Gr\u00fc\u00dfe \u2028 \U0001f600".encode(),
        2: b"first\r\nsecond\r\n",
        3: b"\xff\xfe\x00 not utf-8 \x80",
        4: archive.getvalue(),
        5: b"",
        6: None,
    }
    fake = FakeDivoid()
    arguments = []
    for node_id, content in contents.items():
        fake.add(node_id, content)
        arguments += ["--id", str(node_id)]

    assert _run(fake, *arguments, "--target", str(tmp_path / "out")) == 0

    records = {r["id"]: r for r in _lines(tmp_path / "out", "nodes.jsonl")}
    for node_id, content in contents.items():
        record = records[node_id]
        if content is None:
            assert (record["contentLength"], record["contentSha256"], record["contentFile"]) == (
                None, None, None,
            )
            assert not (tmp_path / "out" / "content" / str(node_id)).exists()
        else:
            assert (tmp_path / "out" / record["contentFile"]).read_bytes() == content
            assert record["contentFile"] == f"content/{node_id}"
            assert record["contentLength"] == len(content)
            assert record["contentSha256"] == hashlib.sha256(content).hexdigest()
    assert _manifest(tmp_path / "out")["counts"]["contents"] == 5


def test_main_completeRun_writesRecordsAndManifest(tmp_path):
    fake = FakeDivoid()
    fake.add(1, substance="short", severity=3, refinement="ready", organizationId=8)
    fake.add(2, b"x", rootNodeId=1, access="None", status="open", type=None)
    fake.add(3, rootNodeId=70, ownerId=6, access="Read")

    assert _run(
        fake, "--id", "1", "--id", "2", "--id", "3", "--target", str(tmp_path / "out")
    ) == 0

    out = tmp_path / "out"
    assert _lines(out, "nodes.jsonl")[0] == {
        "id": 1, "type": "note", "name": f"{NAME_MARK} 1", "status": None, "severity": 3,
        "refinement": "ready", "substance": "short", "rootNodeId": None, "x": 1.5, "y": -2.0,
        "access": "Read, Write", "skipEmbedding": False, "ownerId": 5, "organizationId": 8,
        "created": "2030-01-01T10:00:00.1234567", "lastUpdate": "2030-01-02T10:00:00.7654321",
        "contentType": None, "contentLength": None, "contentSha256": None, "contentFile": None,
    }
    manifest = _manifest(out)
    assert manifest["formatVersion"] == 1
    assert manifest["toolVersion"] == __version__
    assert manifest["userId"] == 5
    assert manifest["started"] <= manifest["finished"]
    assert manifest["counts"] == {
        "nodes": 3, "contents": 1, "links": 0, "borderLinks": 0, "private": 1,
        "byType": [{"type": None, "count": 1}, {"type": "note", "count": 2}],
        "byRoot": [
            {"rootNodeId": None, "count": 1}, {"rootNodeId": 1, "count": 1},
            {"rootNodeId": 70, "count": 1},
        ],
        "byOwner": [{"ownerId": 5, "count": 2}, {"ownerId": 6, "count": 1}],
    }
    assert manifest["rootsOutsidePackage"] == [70]
    assert manifest["checksums"] == {
        name: hashlib.sha256((out / name).read_bytes()).hexdigest()
        for name in ("nodes.jsonl", "links.jsonl", "border.jsonl")
    }
    assert "--changed-since does not find it" in manifest["limits"][1]


def test_main_nodeWithSixHundredLinks_exportsAllFromTheNodeList(tmp_path):
    fake = FakeDivoid()
    fake.add(1)
    for node_id in range(2, 602):
        fake.add(node_id, rootNodeId=1)
        fake.link(1, node_id)

    assert _run(fake, "--root", "1", "--target", str(tmp_path / "out")) == 0

    links = _lines(tmp_path / "out", "links.jsonl")
    assert [link["targetId"] for link in links] == list(range(2, 602))
    assert not any(r.url.path.endswith("/links") for r in fake.requests)


def test_main_linkWithOneEndOutside_goesToBorderListWithoutName(tmp_path):
    fake = FakeDivoid()
    fake.add(1)
    fake.add(2)
    fake.add(3, b"outside body", name="OutsideName")
    fake.link(2, 1, "Unidirectional", "inner label")
    fake.link(3, 2, "Bidirectional", "outer label")
    fake.link(1, 3)

    assert _run(fake, "--id", "1", "--id", "2", "--target", str(tmp_path / "out")) == 0

    out = tmp_path / "out"
    assert _lines(out, "links.jsonl") == [
        {"sourceId": 2, "targetId": 1, "linkType": "Unidirectional", "context": "inner label"}
    ]
    assert _lines(out, "border.jsonl") == [
        {"sourceId": 1, "targetId": 3, "inside": 1, "linkType": "None", "context": None},
        {"sourceId": 3, "targetId": 2, "inside": 2, "linkType": "Bidirectional",
         "context": "outer label"},
    ]
    assert fake.content_requests(3) == 0
    assert not any(
        b"OutsideName" in f.read_bytes() for f in out.rglob("*") if f.is_file()
    )


def _after_first_content(fake: FakeDivoid, change: Callable[[], None]) -> list[int]:
    """Runs `change` once, right after the content of node 1 has been answered."""
    done: list[int] = []

    def hook(request: httpx.Request) -> None:
        if fake.content_requests(1) and request.url.path == "/api/nodes" and not done:
            done.append(1)
            change()

    fake.hook = hook
    return done


def _two_nodes() -> FakeDivoid:
    fake = FakeDivoid()
    fake.add(9)
    fake.add(1, b"old", rootNodeId=9)
    fake.add(2, b"keep", rootNodeId=9)
    return fake


def test_main_contentChangedDuringRun_storesTheNewContent(tmp_path):
    fake = _two_nodes()
    done = _after_first_content(fake, lambda: fake.touch(1, b"new text"))

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 0

    assert done
    assert (tmp_path / "out" / "content" / "1").read_bytes() == b"new text"
    assert _lines(tmp_path / "out", "nodes.jsonl")[0]["contentLength"] == 8
    assert (fake.content_requests(1), fake.content_requests(2)) == (2, 1)


def test_main_nodeAddedDuringRun_isExported(tmp_path):
    fake = _two_nodes()
    done = _after_first_content(fake, lambda: fake.add(3, b"late", rootNodeId=9))

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 0

    assert done
    assert _ids(tmp_path / "out") == [1, 2, 3, 9]
    assert (tmp_path / "out" / "content" / "3").read_bytes() == b"late"


def test_main_nodeDeletedDuringRun_leavesNoRecordAndNoContent(tmp_path):
    fake = _two_nodes()
    done = _after_first_content(fake, lambda: fake.nodes.pop(2))

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 0

    assert done
    assert _ids(tmp_path / "out") == [1, 9]
    assert os.listdir(tmp_path / "out" / "content") == ["1"]
    assert _manifest(tmp_path / "out")["counts"]["contents"] == 1


def test_main_linkAddedDuringRun_isInThePackage(tmp_path):
    fake = _two_nodes()
    done = _after_first_content(fake, lambda: fake.link(1, 2))

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 0

    assert done
    assert [(l["sourceId"], l["targetId"]) for l in _lines(tmp_path / "out", "links.jsonl")] == [
        (1, 2)
    ]


def test_main_contentAnswering404Once_isFetchedAgain(tmp_path):
    fake = _two_nodes()
    refused: list[int] = []

    def hook(request: httpx.Request) -> httpx.Response | None:
        if request.url.path == "/api/nodes/1/content" and not refused:
            refused.append(1)
            return httpx.Response(404)
        return None

    fake.hook = hook

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 0

    assert refused
    assert (tmp_path / "out" / "content" / "1").read_bytes() == b"old"


def test_main_contentAlwaysAnswering404_failsNamingTheNode(tmp_path, capsys):
    fake = _two_nodes()
    del fake.contents[2]

    code = _run(fake, "--root", "9", "--target", str(tmp_path / "out"))

    assert code == 1
    assert "still changed after 3 further rounds: 2\n" in capsys.readouterr().err
    assert fake.content_requests(2) == 4
    assert not (tmp_path / "out" / "manifest.json").exists()


def _changing_on_every_reading(fake: FakeDivoid, times: int) -> list[int]:
    changes: list[int] = []

    def hook(request: httpx.Request) -> None:
        if request.url.path == "/api/users/me":
            return
        if "linkDetails" in request.url.params.get_list("fields"):
            if "rootNodeId" in request.url.params and "continue" not in request.url.params:
                if fake.content_requests(1) and len(changes) < times:
                    changes.append(1)
                    fake.touch(1, f"version {len(changes)}".encode())

    fake.hook = hook
    return changes


def test_main_settlingInTheThirdRound_succeeds(tmp_path):
    fake = _two_nodes()
    changes = _changing_on_every_reading(fake, 3)

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 0

    assert len(changes) == 3
    assert (tmp_path / "out" / "content" / "1").read_bytes() == b"version 3"


def test_main_neverSettling_failsNamingTheNodeAndWritesNoManifest(tmp_path, capsys):
    fake = _two_nodes()
    changes = _changing_on_every_reading(fake, 100)

    code = _run(fake, "--root", "9", "--target", str(tmp_path / "out"))

    assert code == 1
    assert len(changes) == 4
    assert "still changed after 3 further rounds: 1\n" in capsys.readouterr().err
    assert not (tmp_path / "out" / "manifest.json").exists()


def test_main_linksChangingOnEveryReading_failsNamingTheEnds(tmp_path, capsys):
    fake = _two_nodes()
    labels: list[str] = []

    def hook(request: httpx.Request) -> None:
        if "rootNodeId" in request.url.params and "continue" not in request.url.params:
            labels.append(f"label {len(labels)}")
            fake.links.clear()
            fake.link(1, 2, context=labels[-1])

    fake.hook = hook

    code = _run(fake, "--root", "9", "--target", str(tmp_path / "out"))

    assert code == 1
    assert len(labels) == 5
    assert "still changed after 3 further rounds: 1, 2\n" in capsys.readouterr().err
    assert not (tmp_path / "out" / "manifest.json").exists()


def test_main_contentRefusedForNodeWithoutContent_endsTheRun(tmp_path, capsys):
    fake = _two_nodes()
    fake.hook = lambda r: httpx.Response(403) if r.url.path == "/api/nodes/9/content" else None

    code = _run(fake, "--root", "9", "--target", str(tmp_path / "out"))

    assert code == 1
    assert fake.content_requests(9) == 1
    assert capsys.readouterr().err == "export failed: GET nodes/9/content failed: HTTP 403\n"
    assert not (tmp_path / "out" / "manifest.json").exists()


def test_main_moreIdsThanOneRequestTakes_exportsAllOfThem(tmp_path):
    fake = FakeDivoid()
    arguments = []
    for node_id in range(1, 451):
        fake.add(node_id)
        arguments += ["--id", str(node_id)]

    assert _run(fake, *arguments, "--target", str(tmp_path / "out")) == 0

    assert _ids(tmp_path / "out") == list(range(1, 451))
    assert max(len(r.url.params.get_list("id")) for r in fake.requests) == 200


def test_main_exclusions_doNotRelyOnExcludeParametersOfTheService(tmp_path):
    fake = _two_nodes()
    fake.nodes[1]["status"] = "done"

    assert _run(
        fake, "--root", "9", "--exclude-status", "done", "--exclude-name", "% 2",
        "--target", str(tmp_path / "out"),
    ) == 0

    assert _ids(tmp_path / "out") == [9]
    sent = {key for request in fake.requests for key in request.url.params}
    assert {"status", "name"} <= sent
    assert not any(key.startswith("exclude") for key in sent)


def test_main_exclusionMatchingNothing_warnsByOptionAndNumber(tmp_path, capsys):
    fake = _two_nodes()
    fake.nodes[1]["status"] = "done"

    assert _run(
        fake, "--root", "9", "--exclude-status", "done", "--exclude-status", "Done",
        "--exclude-name", "absent", "--exclude-type", "Note", "--exclude-id", "77",
        "--target", str(tmp_path / "out"),
    ) == 0

    assert capsys.readouterr().err == (
        "warning: --exclude-status number 2 matched no node\n"
        "warning: --exclude-name number 1 matched no node\n"
        "warning: --exclude-type number 1 matched no node\n"
        "warning: --exclude-id number 1 matched no node\n"
    )
    assert _ids(tmp_path / "out") == [2, 9]


@pytest.mark.parametrize("blank", ["", " ", "\t\n"])
@pytest.mark.parametrize(
    "option", ["--path", "--exclude-status", "--exclude-type", "--exclude-name", "--target"]
)
def test_main_blankValue_isAWrongCallAndSendsNothing(tmp_path, monkeypatch, option, blank):
    monkeypatch.chdir(tmp_path)
    fake = _two_nodes()
    output = [] if option == "--target" else ["--target", "out"]

    assert _run(fake, "--root", "9", option, blank, *output) == 2
    assert fake.requests == []
    assert os.listdir(tmp_path) == []


@pytest.mark.parametrize("blank", ["", " "])
def test_main_blankPathAsOnlySelection_isAWrongCall(blank):
    fake = _two_nodes()

    assert _run(fake, "--path", blank, "--count-only") == 2
    assert fake.requests == []


def test_main_abortedRun_leavesNoManifestAndASecondRunIsRefused(tmp_path, capsys):
    fake = _two_nodes()
    fake.hook = lambda r: httpx.Response(403) if r.url.path == "/api/nodes/2/content" else None
    target = tmp_path / "out"

    assert _run(fake, "--root", "9", "--target", str(target)) == 1
    assert os.listdir(target / "content") == ["1"]
    assert not (target / "manifest.json").exists()

    fake.hook = lambda r: None
    fake.requests.clear()
    capsys.readouterr()
    assert _run(fake, "--root", "9", "--target", str(target)) == 1
    assert "new or an empty folder" in capsys.readouterr().err
    assert fake.requests == []


def test_main_emptyExistingTarget_isUsedAndMadePrivate(tmp_path):
    fake = _two_nodes()
    target = tmp_path / "out"
    target.mkdir(mode=0o755)

    assert _run(fake, "--root", "9", "--target", str(target)) == 0

    if os.name == "posix":
        assert stat.S_IMODE(target.stat().st_mode) == 0o700
        assert stat.S_IMODE((target / "content").stat().st_mode) == 0o700
        for file in (p for p in target.rglob("*") if p.is_file()):
            assert stat.S_IMODE(file.stat().st_mode) == 0o600, file


@pytest.mark.skipif(os.name == "nt", reason="links need a privilege on Windows")
@pytest.mark.parametrize("spelling", ["link", "link/below", "link/../out"])
def test_main_linkInTargetPath_isRefused(tmp_path, capsys, spelling):
    (tmp_path / "real").mkdir()
    (tmp_path / "link").symlink_to(tmp_path / "real")
    fake = _two_nodes()

    assert _run(fake, "--root", "9", "--target", f"{tmp_path}/{spelling}") == 1

    assert "goes through a link" in capsys.readouterr().err
    assert os.listdir(tmp_path / "real") == []
    assert fake.requests == []


def test_main_twoRunsOnUnchangedData_writeIdenticalFiles(tmp_path):
    fake = _two_nodes()
    fake.link(1, 2, "None", "label")
    fake.link(2, 9)

    for name in ("first", "second"):
        assert _run(fake, "--root", "9", "--target", str(tmp_path / name)) == 0
        fake.links.reverse()

    def files(name: str) -> dict[str, bytes]:
        root = tmp_path / name
        return {
            str(p.relative_to(root)): p.read_bytes()
            for p in root.rglob("*")
            if p.is_file() and p.name != "manifest.json"
        }

    assert len(files("first")) == 5
    assert files("first") == files("second")
    first, second = _manifest(tmp_path / "first"), _manifest(tmp_path / "second")
    for manifest in (first, second):
        del manifest["started"], manifest["finished"]
    assert first == second


def test_main_everyRequest_isAGetWithTheKey(tmp_path):
    fake = _two_nodes()
    fake.paths["[id:9]"] = [9]

    assert _run(
        fake, "--root", "9", "--path", "[id:9]", "--id", "1", "--target", str(tmp_path / "out")
    ) == 0
    assert _run(fake, "--root", "9", "--count-only") == 0

    assert len(fake.requests) > 10
    assert {r.method for r in fake.requests} == {"GET"}
    assert {r.headers["authorization"] for r in fake.requests} == {f"Bearer {KEY}"}


@pytest.mark.parametrize("failure", ["server", "timeout", "connect", "protocol"])
def test_main_passingFailure_isRepeated(tmp_path, credentials, failure):
    fake = _two_nodes()
    failures: list[int] = []

    def hook(request: httpx.Request) -> httpx.Response | None:
        if request.url.path != "/api/nodes/1/content" or len(failures) == 3:
            return None
        failures.append(1)
        if failure == "server":
            return httpx.Response(502)
        error = {
            "timeout": httpx.ReadTimeout,
            "connect": httpx.ConnectError,
            "protocol": httpx.RemoteProtocolError,
        }[failure]
        raise error("failed", request=request)

    fake.hook = hook

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 0

    assert fake.content_requests(1) == 4
    assert credentials == [1.0, 2.0, 4.0]


@pytest.mark.parametrize(
    ("status", "attempts"), [(500, 4), (401, 1), (403, 1), (400, 1), (302, 1)]
)
def test_main_lastingFailure_endsTheRun(tmp_path, capsys, status, attempts):
    fake = _two_nodes()
    fake.hook = lambda r: httpx.Response(
        status, headers={"Location": f"{ADDRESS}/elsewhere"}, json={"text": NAME_MARK}
    )

    assert _run(fake, "--root", "9", "--target", str(tmp_path / "out")) == 1

    assert len(fake.requests) == attempts
    assert capsys.readouterr().err == f"export failed: GET users/me failed: HTTP {status}\n"
    assert not (tmp_path / "out").exists()


def _raise(error: Exception) -> Callable[[httpx.Request], None]:
    def hook(request: httpx.Request) -> None:
        raise error

    return hook


@pytest.mark.parametrize(
    "hook",
    [
        _raise(httpx.ConnectError(f"{ADDRESS} {KEY} {NAME_MARK}")),
        _raise(RuntimeError(f"{ADDRESS} {KEY} {NAME_MARK}")),
        lambda r: httpx.Response(200, content=f"<{ADDRESS} {NAME_MARK}".encode()),
        lambda r: httpx.Response(500, json={"text": f"{ADDRESS} {KEY} {NAME_MARK}"}),
        lambda r: (
            httpx.Response(403, json={"text": BODY_MARK})
            if r.url.path.endswith("/content") else None
        ),
        lambda r: None,
    ],
)
def test_main_anyOutcome_showsNoKeyAddressNameOrContent(tmp_path, capsys, caplog, hook):
    fake = FakeDivoid()
    fake.add(1, BODY_MARK.encode())
    fake.add(2, rootNodeId=1)
    fake.hook = hook

    _run(fake, "--root", "1", "--target", str(tmp_path / "out"))
    _run(fake, "--root", "1", "--count-only")

    assert fake.requests
    output = capsys.readouterr()
    shown = output.out + output.err + caplog.text
    assert shown
    if (tmp_path / "out" / "manifest.json").exists():
        shown += (tmp_path / "out" / "manifest.json").read_text(encoding="utf-8")
    for secret in (KEY, KEY.split(".")[1], "divoid.test", NAME_MARK, BODY_MARK):
        assert secret not in shown


@pytest.mark.parametrize("option", ["--root", "--id"])
def test_main_requestedNodeMissing_failsNamingTheId(tmp_path, capsys, option):
    fake = _two_nodes()

    code = _run(fake, "--root", "9", option, "44", "--target", str(tmp_path / "out"))

    assert code == 1
    assert "do not exist or cannot be read: 44\n" in capsys.readouterr().err
    assert not (tmp_path / "out").exists()


def test_main_pathWithoutMatch_warnsOnceAndSucceeds(tmp_path, capsys):
    fake = _two_nodes()

    code = _run(
        fake, "--id", "1", "--path", "[type:none]", "--target", str(tmp_path / "out")
    )

    assert code == 0
    assert capsys.readouterr().err == "warning: --path number 1 matched no node\n"


def test_main_countOnly_printsNumbersAndWritesNothing(tmp_path, capsys, monkeypatch):
    monkeypatch.chdir(tmp_path)
    fake = _two_nodes()
    fake.add(3, access="None")
    fake.link(1, 2)
    fake.link(2, 3)

    assert _run(fake, "--root", "9", "--count-only") == 0

    assert capsys.readouterr().out == (
        "selected: 3 nodes, 1 links, 1 border links, 0 private nodes\n"
        "root none: 1 nodes\n"
        "root 9: 2 nodes\n"
        "Nodes which the key cannot read are missing, and their number is unknown.\n"
    )
    assert os.listdir(tmp_path) == []
    assert not any(r.url.path.endswith("/content") for r in fake.requests)


@pytest.mark.parametrize(
    "arguments",
    [
        ["--count-only"],
        ["--root", "1"],
        ["--root", "one", "--count-only"],
        ["--root", "1", "--count-only", "--target", "x"],
        ["--root", "1", "--count-only", "--changed-since", "yesterday"],
        ["--root", "1", "--count-only", "--changed-since", "0001-01-01T00:00+14:00"],
        ["--roo", "1", "--count-only"],
    ],
)
def test_main_wrongCall_returnsTwoAndSendsNothing(arguments):
    fake = _two_nodes()

    assert _run(fake, *arguments) == 2
    assert fake.requests == []


def test_main_exportArguments_reachTheExportCommand(monkeypatch, capsys):
    monkeypatch.setattr("sys.argv", ["divoid-mcp", "export", "--help"])

    assert cli.main() == 0

    assert "usage: divoid-mcp export" in capsys.readouterr().out
