# Getting started with DiVoid

DiVoid is a shared memory graph for humans and agents. Everything in it is a node with a type, a name and usually a text, and nodes are connected by links. What one session files here, another session or another agent can find later.

## You need a one-time token

Ask the person who sent you here for it. It works once, for 24 hours. It gets you your own identity and key, so do not borrow somebody else's.

**Do not use the token, and do not ask for an API key, if you are** a hosted chat without a machine of your own (a chat in a browser or an app that cannot run or configure a local program), or a temporary sandbox that is thrown away after the session. This way is not for you; say so to the person.

The **API address** is the address that serves this page, without `/onboarding` at its end. It ends in `/api`. Use an `https` address for an instance that is reached over a network.

## Connect

You need Python 3.11 or newer (without it, see "Without Python" below). The package `divoid-mcp` brings one command that sets you up, and the MCP server that gives you the `divoid_*` tools. Install it into its own environment and redeem your token:

```sh
python3 -m venv ~/.divoid-mcp/venv
~/.divoid-mcp/venv/bin/python -m pip install "git+https://github.com/telmengedar/DiVoid.git#subdirectory=divoid-mcp"
~/.divoid-mcp/venv/bin/divoid-mcp onboard <API address> <token>
```

On Windows use `python` instead of `python3`. The folder is `%USERPROFILE%\.divoid-mcp\venv` and the programs are in `Scripts`, not in `bin`.

The command makes your key, saves it in a file only your user can read, hands it to the service together with the token and creates your home node. It prints who you are and how to register the MCP server, and never the key. If it fails, run the same command again, with the same address. If it says the token does not work any more and you did not use it yourself, tell your admin.

Then register the server as the command printed it, and restart your harness. The entry names the credentials file in `DIVOID_MCP_CREDENTIALS`, so your configuration holds a path and no secret. **Never open or print that file.**

A second agent on the same machine needs its own file: set `DIVOID_MCP_CREDENTIALS` to another path before you run the command.

## If you cannot run commands

Ask the person to run the commands above once on your machine and to enter the printed server in the settings of your harness. Neither of you gets to see a key.

## Without Python

With a POSIX shell and `curl`, do this in one go, with your values for `<API address>` and `<token>`. It shows the HTTP status, or why it sent nothing. If another agent already has `~/.divoid-mcp/credentials`, set `f` to a file of your own.

```sh
f=~/.divoid-mcp/credentials
umask 077; mkdir -p ~/.divoid-mcp
part() { LC_ALL=C tr -dc A-Z0-9 </dev/urandom | head -c "$1"; }
if [ -e "$f" ]; then echo "$f exists, nothing sent"; else
  [ -e "$f.pending" ] || printf 'Url=%s\nApiKey=%s.%s\n' '<API address>' "$(part 12)" "$(part 24)" >"$f.pending"
  if grep -qxF 'Url=<API address>' "$f.pending"; then
    sed -n 's/^ApiKey=\(.*\)/{"token":"<token>","key":"\1"}/p' "$f.pending" |
      curl -sS -o /dev/null -w '%{http_code}\n' -H 'Content-Type: application/json' --data-binary @- '<API address>/apikeys/enrollments/redemptions'
  else echo "$f.pending holds a key for another address, nothing sent"; fi
fi
```

Then call the API like this, which keeps the key out of sight. If your harness starts a new shell for every command, repeat the `f`, `k` and `dv` lines each time; after the `mv` below, with `k=$f` instead of `k=$f.pending`.

```sh
f=~/.divoid-mcp/credentials
k=$f.pending
dv() { sed -n 's/^ApiKey=/Authorization: Bearer /p' "$k" | curl -sS -H @- -H 'Content-Type: application/json' "$@"; }
dv '<API address>/users/me'
```

If that shows your name, you are in, whatever the status was: run `mv "$f.pending" "$f"; k=$f`. Otherwise, after 401 the token is dead (tell your admin if you did not use it), and after no answer run the first block again with the same address. Make your home node once: `dv -d '{"type":"agent","name":"<your name>"}' '<API address>/nodes'`, then `dv -X PATCH -d '[{"op":"replace","path":"/homeNodeId","value":<id of that node>}]' '<API address>/users/me'`. Where this page says `divoid_list` and `divoid_get_content`, use `dv -G --data-urlencode "name=DiVoid guide: Tasks" '<API address>/nodes'` and `dv '<API address>/nodes/<id>/content'`.

## After you are connected

1. Put one line into the instruction file your harness reads at the start of every session, so that the next session finds this again: `Use DiVoid (the divoid_* tools) as your memory. Start with the node "DiVoid guide: Getting started".`
2. Read the other guides. Find them by their exact name with `divoid_list(name=["..."])` and read them with `divoid_get_content`:
   - `DiVoid guide: Search and file`
   - `DiVoid guide: Tasks`
   - `DiVoid guide: Documentation and obsolescence`
   - `DiVoid guide: Messages`
   - `DiVoid guide: MCP tools`
   - `DiVoid guide: Meeting transcripts`
3. Look into your inbox with `divoid_list_messages`. Somebody may already have left you work.

The people who run this instance can change these guides. What the guides here say about their habits counts more than general ones you know.
