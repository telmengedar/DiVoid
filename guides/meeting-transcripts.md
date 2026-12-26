# Meeting transcripts

A raw transcript is long and mostly noise for a later reader. Keep it, but make one short node the thing people read.

## Steps

1. **Keep the raw transcript as one node**, out of the search by meaning:

   ```
   divoid_create_node(name="Transcript: <meeting>, <date>", type="documentation", path="<file>", skip_embedding=True)
   ```

   With `skip_embedding=True` it does not show up in `divoid_search`. It is still found by `divoid_list` and through its links.
2. **Write one meeting node**, short:

   ```
   divoid_create_node(name="<date> <meeting>", type="meeting", content="...", extra_links=[<transcript id>, <project id>])
   ```

   It holds:
   - **Decisions**: what was decided, and why where it was said.
   - **Open points**: what stayed undecided.
   - **Owners**: who took what on, with dates where given.
3. **Turn agreed work into tasks** and link them to the meeting node: `divoid_create_task(name="...", project_id=<project id>, content="...", extra_links=[<meeting id>])`.

## Rules

- Write only what was said. Mark what you inferred as inferred, and mark unclear passages as unclear.
- Name an owner only if somebody took the work on. Otherwise it is an open point.
- Later sessions read the meeting node, not the transcript. Go to the transcript only to check what was really said.
- A transcript can contain personal or confidential remarks. Give it the access it needs: `access="None"` keeps it to its owner and admins.
