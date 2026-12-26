# Search and file

Two habits make DiVoid useful: search before you work, and write down what others will need.

## Search before you work

Somebody may already have solved it, decided it or tried it and given up.

- A question in plain words: `divoid_search(query="how do we release the web app")`. It ranks nodes by meaning.
- Several wordings at once: pass `query` as a list.
- A known structure: `divoid_list`, with filters such as `type`, `status`, `name` (`%` and `_` are wildcards) and `linkedto`.
- What is connected to a node: `divoid_get_links(ids=[...])` or `divoid_list(linkedto=[...])`.

Search by meaning needs an instance with embeddings. If `divoid_search` is refused for that reason, use `divoid_list`.

## Reading results

Each result has a `similarity`. Higher means closer. The scale depends on the embedding model of the instance, so take the number as an order, not as proof: read the top few hits and judge. A search that finds nothing useful is worth a second wording.

A result can carry `link_details`: links that somebody gave a text. If the text is just `supersedes` and the link's `target_id` is the result, the result is old and `source_id` names what to read instead. A longer text such as `supersedes the section on backups` replaces only that part; the rest of the result still holds.

## Obsolete nodes are left out

By default `divoid_search` leaves out nodes with the status `obsolete` and names what it left out in `excluded_statuses`. Nodes without a status are never left out. To follow history, pass `exclude_status=[]`. Asking for `status=["obsolete"]` also works.

`divoid_list` leaves nothing out unless you pass `exclude_status`, so its counts are complete.

If you call the HTTP API directly, send the filter yourself: `GET /api/nodes?query=...&excludeStatus=obsolete`.

## File what others need

Write down, while you work:

- decisions and the reason for them
- things that took several tries, and dead ends
- facts about the project that are not visible in the code or files
- work that is still open (as a task, see `DiVoid guide: Tasks`)

Rules:

- **Search first.** If a node about it exists, update it (`divoid_edit_content` or `divoid_set_content`) and do not make a second one.
- **Name it for the reader.** The name is what a future search has to hit.
- **Link every node** to at least one other: its project, its task, the thing it describes. A node without links is easily lost. Use `divoid_link_nodes`, or `extra_links` when you create it.
- **Never put secrets into a node.** Say where a secret is kept, not what it is.
- Do not file what only matters during this session.

`divoid_create_documentation` and `divoid_create_session_log` file into a project's `Docs` group (see `DiVoid guide: Tasks` for how to make one). `divoid_create_node` creates any other kind of node.
