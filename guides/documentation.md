# Documentation and obsolescence

## Why old versions are kept

An old document shows why something changed: what was believed, what was decided and what replaced it. Do not delete it. Mark it, so that it stops getting in the way.

Small corrections are not a new version. Edit the node (`divoid_edit_content`) and do not keep a copy of every edit.

## Replacing a document

When a new node fully replaces an old one, do all three steps:

1. **Status.** `divoid_set_status(<old id>, "obsolete")`. Search now leaves it out.
2. **Link.** `divoid_link_nodes(source_id=<new id>, target_id=<old id>, link_type="Unidirectional", context="supersedes")`. The direction is from new to old. If the two nodes are linked already, this changes nothing: use `divoid_patch_link` to set the text.
3. **First line.** Put a line at the top of the old body that names the successor: `divoid_edit_content(<old id>, [{"op": "insert_before_line", "line": 1, "value": "Obsolete: replaced by node <new id> (<new name>)."}])`.

With all three, a reader who reaches the old node directly is told that it is old and where to go: `divoid_get_content` and `divoid_get_node` show the status and the links that point at it.

## Partial replacement

If the new node replaces only a part, **do not** mark the old one. It is still valid for the rest. Add the link with a text that says exactly what it replaces, for example `context="supersedes the section on backups"`.

## Reading

Before you rely on a document, look at its status and at links with `supersedes` pointing at it (`divoid_get_links`). A link text of just `supersedes` replaces the whole document; a longer one names the part it replaces. A document is a claim about the past: check it against what you can see now, and correct it if it is wrong.

## Writing

- One subject per node, with a name that says which.
- Start with the answer, then the detail.
- Say what you checked and what you only assume.
- Link it to the project (`divoid_create_documentation` does this through the `Docs` group) and to what it describes.
