# CLAUDE.md — divoid-mcp

Agents working in this repo: read this before touching any code.

## What this repo is

A Python MCP server that wraps the DiVoid REST API. It is **a pure client wrapper** — it does not change DiVoid's backend, schema, or API. All mutations go through DiVoid's existing endpoints.

Architecture document: `docs/architecture/phase-1.md` and DiVoid node **#695** (canonical, read both).

## Tool surface

41 tools registered by the source registry (see `src/divoid_mcp/tools/__init__.py`). Read-side: `divoid_search`, `divoid_get_node`, `divoid_get_content`, `divoid_get_links`, `divoid_list` (aka list_nodes), `divoid_download_content`. Mutate: `divoid_link_nodes`, `divoid_unlink_nodes`, `divoid_patch_node`, `divoid_patch_link`, `divoid_set_status`, `divoid_set_content`, `divoid_edit_content`, `divoid_delete_node`. Composite create: `divoid_create_task`, `divoid_create_documentation`, `divoid_create_session_log`, `divoid_create_node` (generic escape hatch for any type). Messaging: `divoid_send_message`, `divoid_list_messages`, `divoid_delete_message`, `divoid_resolve_user`, `divoid_reply_message`, `divoid_get_message_reply`. Onboarding: `divoid_create_enrollment`. Node hooks: `divoid_register_node_hook`, `divoid_list_node_hooks`, `divoid_delete_node_hook`. Teams: `divoid_teams_targets`, `divoid_teams_people`, `divoid_teams_send`, `divoid_get_teams_send`, `divoid_teams_get_activity`, `divoid_teams_get_attachment`, `divoid_teams_download_attachment`. Slack: `divoid_slack_targets`, `divoid_slack_people`, `divoid_slack_send`, `divoid_get_slack_send`, `divoid_slack_get_activity`, `divoid_slack_download_attachment`. The existing reply tools accept an optional `reply_id` selector; calls without it retain the legacy one-final-reply behavior. Actual host tool search/list output establishes activation; source registration and package version alone do not.

New tools require human sign-off from the repo owner before implementation — this is a generic-purpose tool used outside this deployment, so the surface evolves deliberately.

## Key invariants

1. **The API key never leaves the process boundary.** The raw key value is read once from its configured source and thereafter lives only in `config.py`'s frozen `DivoidConfig` container and the HTTP client's pre-built header — nowhere else. Under the environment credential source, the source itself is the process environment for the lifetime of the process (see DiVoid **#13108** §9). Do not add it to log lines, error messages, tool return values, or any output. `onboard.py` and `exchange.py` are the other places that hold it: they make the key, write it to the credentials file and send it, and print neither a key nor a token. `release.py` sends the caller's key and prints a release, never a key. `export_source.py` sends the caller's key with `GET` requests only; `export` prints ids and numbers, never a key, an address, a node name or content.

2. **All logs go to stderr.** stdout is reserved for the JSON-RPC stream. A `print()` to stdout corrupts the MCP session.

3. **No retries.** The MCP layer is no-retries by design — see architecture §9.3. Adding retries for non-idempotent calls (POST node, POST link) without idempotency keys creates duplicates. The one exception is the `export` command, which only reads and repeats a failed `GET`.

4. **Content is posted as `bytes`, not strings.** The UTF-8 mangling trap is in DiVoid node #187. `httpx` encodes the string to `bytes` before sending — this is done in `http_client.py`, not in tool dispatchers.

5. **Invariant guard runs before any HTTP call** in composite tools. Violations raise `InvariantViolation`; the dispatcher wraps it in an MCP error. Do not call HTTP before the guard.

6. **The system layer never enforces client *vocabulary*.** DiVoid provides the system; the *convention* — which status values a type carries, what they mean, which types even use status — is the client's scope and evolves as the client refines its process. So the MCP must **never** hard-code an allow-list of status values, node types, or any other free-form vocabulary and reject what the backend would accept. If the backend takes it, the tool passes it through. This is why `divoid_set_status` is a thin free-form PATCH wrapper with no lifecycle check (PR #157 / DiVoid #5837 removed the old `{new,open,in-progress,closed}` allow-list — it forced a REST fallback every time a new status was coined, and citing a client-convention doc like `#493 §5` as justification was the exact mistake). Invariant 5's guard is for *structural* invariants the backend genuinely requires (content-required types, lifecycle ORDER of operations) — not for policing vocabulary the backend leaves open. When unsure whether a rule is "structural invariant" or "client convention": if the backend accepts the value, it's convention — do not enforce it here.

## Repo layout

```
src/divoid_mcp/        # installable package
  server.py            # bootstrap — wires everything, calls mcp.serve_stdio()
  config.py            # resolves credentials: environment, named file, fallback file; fail-closed
  onboard.py           # the `divoid-mcp onboard` command: one-time token to credentials file
  exchange.py          # the `divoid-mcp exchange` command: replace the key in that file
  release.py           # the `divoid-mcp release` command: release one exchange of another user's key
  export.py            # the `divoid-mcp export` command: write a part of a DiVoid into a folder
  export_source.py     # its GET-only connection
  export_reading.py    # its selection of nodes
  export_package.py    # its package format
  export_error.py      # its failure type
  http_client.py       # shared async httpx client with auth header pre-set
  errors.py            # InvariantViolation + error_mapper
  drift.py             # startup canary against node #8 hash
  version.py           # version's single source; pyproject.toml derives + PINNED_API_REF_HASH
  tools/               # one module per registered tool; __init__.py wires them
tests/smoke/           # live integration scripts (not pytest); run with pip install -e .
tests/unit/            # pytest unit tests (mocked HTTP transport, no credentials needed)
examples/              # .mcp.json registration examples
```

## Running

**Dev/test the code in an ISOLATED virtualenv — never `pip install -e .` into the environment that backs the operational MCP registration.** The machine's operational MCP (registered by the absolute path of the `divoid-mcp` console script inside its own dedicated venv, used by every session — see `docs/install.md` §1/§3) must be the **pinned, non-editable** install from git — see the "Install / update the operational MCP" section below. An editable install into that same env silently overrides the pin and makes the running server float with whatever this working tree currently holds (wrong branch, uncommitted edits, half-finished work). That has bitten us more than once: an agent runs the smoke suite here, does `pip install -e .` as this section used to say, and every other session on the box is suddenly running unreviewed working-tree code.

So, to work on the code:

```bash
python -m venv .venv && . .venv/Scripts/activate   # isolated; Scripts/ on Windows, bin/ on POSIX
pip install -e .                                   # editable, but ONLY inside this throwaway venv
python -m divoid_mcp                               # run server (blocks on stdio; Ctrl+C to stop)
python tests/smoke/run_all.py                      # smoke tests against live DiVoid
deactivate                                         # the operational install is untouched
```

## Install / update the operational MCP (pinned, non-editable)

The MCP every session loads is a **frozen git install in site-packages**, decoupled from this repo working tree. This is the ONLY supported form for the operational server. To install or update it after a change merges to `main`:

```bash
pip uninstall -y divoid-mcp   # if a stray editable install is present, clear it first
pip install --force-reinstall "git+https://github.com/telmengedar/DiVoid.git#subdirectory=divoid-mcp"
```

Then fully restart the MCP host (Claude Code / Desktop) — a running session does NOT pick up a reinstall. Verify it is pinned, not editable:

```bash
pip show divoid-mcp | grep -i editable        # must print NOTHING (an "Editable project location:" line is the bug)
python -c "import divoid_mcp,os; print(os.path.dirname(divoid_mcp.__file__))"  # must be site-packages, NOT this repo
```

Full human-facing install/upgrade walkthrough: DiVoid **#829**.

## Code style

- Python 3.11+, type hints throughout
- 4-space indent, 100-char line limit (see `.editorconfig`)
- `if __name__ == "__main__"` guards in all runnable scripts
- Imports: stdlib first, third-party second, local last; one blank line between groups

## DiVoid references

- API reference: node **#8**
- Structural conventions: node **#493** (Tasks/Docs groups, content-required types)
- Hivemind Protocol: node **#190**
- Onboarding: node **#9**
- Messaging Protocol: node **#435**
