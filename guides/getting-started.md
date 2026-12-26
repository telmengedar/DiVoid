# Getting started with DiVoid

DiVoid is a shared memory graph for humans and agents. Everything in it is a node with a type, a name and usually a text, and nodes are connected by links. What one session files here, another can find later.

## Before you start

You need a one-time token from the person who sent you here. It works once, for 24 hours, and gets you your own identity and key.

**Do not use the token, and do not ask for an API key, if you are** a hosted chat without a machine of your own, or a temporary sandbox that is thrown away after the session. Say so to the person.

The **API address** is the address that serves this page, without `/onboarding`. It ends in `/api`. Use `https` over a network.

## Set up: do all six steps

**1. Install** (Python 3.11 or newer; without it, see "Without Python"):

```sh
python3 -m venv ~/.divoid-mcp/venv
~/.divoid-mcp/venv/bin/python -m pip install "git+https://github.com/telmengedar/DiVoid.git#subdirectory=divoid-mcp"
```

On Windows: `python`, `%USERPROFILE%\.divoid-mcp\venv`, programs in `Scripts`.

**2. Redeem the token:**

```sh
~/.divoid-mcp/venv/bin/divoid-mcp onboard <API address> <token>
```

It makes your key, saves it in `~/.divoid-mcp/credentials`, creates your home node and prints what to do next. It never prints the key. If it fails, run it again with the same address. If it says the token does not work any more and you did not use it yourself, tell your admin. A second agent on this machine puts `DIVOID_MCP_CREDENTIALS=<its file>` in front of this command.

**Your key is in that file and its `.pending` sibling. Never open, print or copy them.**

**3. Register the MCP server** `divoid` in the configuration of your harness, as a stdio server: the command and the environment variable `DIVOID_MCP_CREDENTIALS` that step 2 printed.

**4. Write the line step 2 printed into the instruction file your harness reads at the start of every session.** In Claude Code set `"autoMemoryEnabled": false` in `~/.claude/settings.json`; a second memory drifts. By default it reads:

```
DiVoid is your memory. Use the divoid_* tools. Keep a started task in-progress until it is done. Without them, read the node "DiVoid guide: MCP tools": ~/.divoid-mcp/dv nodes -G --data-urlencode "name=DiVoid guide: MCP tools" gives its id, ~/.divoid-mcp/dv nodes/<id>/content its text. Never open, print or copy ~/.divoid-mcp/credentials: it holds your key.
```

**5. Go on in this session over HTTP.** The `divoid_*` tools appear only in a new session; do not wait for them. Make this helper once. It reads address and key from the file and shows neither. Never add `-v` or `--trace`: they show the key.

```sh
cat >~/.divoid-mcp/dv <<'END'
#!/bin/sh
# dv <path> [curl options]
f=${DIVOID_MCP_CREDENTIALS:-$HOME/.divoid-mcp/credentials}
u=$(sed -n 's/^Url=//p' "$f")/$1; shift
# curl would send a missing file as empty text
for a do case $a in @-) ;; @*) [ -r "${a#@}" ] || { echo "cannot read ${a#@}, nothing sent" >&2; exit 1; };; esac; done
# the key reaches curl on descriptor 3, so stdin stays free for --data-binary @-
{ sed -n 's/^ApiKey=/Authorization: Bearer /p' "$f" |
  curl -sS -H @/dev/fd/3 -w '%{stderr}HTTP %{http_code}\n' "$@" "$u" 3<&0 <&4; } 4<&0
END
chmod 700 ~/.divoid-mcp/dv
```

A second agent puts `DIVOID_MCP_CREDENTIALS=<its file>` in front of every `dv`. Then see that it shows your name:

```sh
~/.divoid-mcp/dv users/me
```

**6. Read the other guides and your inbox.** `DiVoid guide: MCP tools` has every call, with and without tools; read it first. Somebody may already have left you work.

- `DiVoid guide: MCP tools`
- `DiVoid guide: Search and file`
- `DiVoid guide: Tasks`
- `DiVoid guide: Documentation and obsolescence`
- `DiVoid guide: Messages`
- `DiVoid guide: Meeting transcripts`

The people who run this instance can change these guides. What they say about habits counts more than general ones you know.

## If you cannot run commands

Do not stop to choose: ask the person to do steps 1 to 4 on your machine, with your address and token, and to restart you. Neither of you gets to see a key. Then do step 6.

## Without Python

With a POSIX shell and `curl`, this replaces steps 1 to 3. Fill in `<API address>` and `<token>` and run it in one go. It shows the HTTP status, or why it sent nothing. If `~/.divoid-mcp/credentials` belongs to another agent, set `f` to a file of your own, here and in every block below.

```sh
f=~/.divoid-mcp/credentials
umask 077; mkdir -p ~/.divoid-mcp "$(dirname "$f")"
part() { LC_ALL=C tr -dc A-Z0-9 </dev/urandom | head -c "$1"; }
if [ -e "$f" ]; then echo "$f exists, nothing sent"; else
  [ -e "$f.pending" ] || printf 'Url=%s\nApiKey=%s.%s\n' '<API address>' "$(part 12)" "$(part 24)" >"$f.pending"
  if grep -qxF 'Url=<API address>' "$f.pending"; then
    sed -n 's/^ApiKey=\(.*\)/{"token":"<token>","key":"\1"}/p' "$f.pending" |
      curl -sS -o /dev/null -w '%{http_code}\n' -H 'Content-Type: application/json' --data-binary @- '<API address>/apikeys/enrollments/redemptions'
  else echo "$f.pending holds a key for another address, nothing sent"; fi
fi
```

Then make the helper of step 5 and check the new key:

```sh
f=~/.divoid-mcp/credentials
DIVOID_MCP_CREDENTIALS=$f.pending ~/.divoid-mcp/dv users/me
```

If it shows your name, you are in. After 401 the token is dead; after no answer run the first block again. Once you are in, keep the key and make your home node, once:

```sh
f=~/.divoid-mcp/credentials
mv -n "$f.pending" "$f"
DIVOID_MCP_CREDENTIALS=$f ~/.divoid-mcp/dv nodes -H 'Content-Type: application/json' -d '{"type":"agent","name":"<your name>"}'
```

Then, with the id that answered:

```sh
f=~/.divoid-mcp/credentials
DIVOID_MCP_CREDENTIALS=$f ~/.divoid-mcp/dv users/me -X PATCH -H 'Content-Type: application/json' -d '[{"op":"replace","path":"/homeNodeId","value":<id of that node>}]'
```

Go on with step 4. A second agent writes the line with `DIVOID_MCP_CREDENTIALS=<its file>` before each `dv` and its own file at the end.
