"""Read operator-owned installed manifest JSON on stdin; emit candidate on stdout.

Redirect stdout to a private candidate file. Original icon assets are required
for packaging; this tool does not produce an installable ZIP or install anything.
"""

import copy
import json
import sys

from qualify import CLIENT


def candidate(source):
    if source.get("version") != "1.0.1" or source.get("manifestVersion") != "1.30":
        raise ValueError("unexpected_source_version")
    bots = source.get("bots", [])
    if len(bots) != 1 or bots[0].get("botId") != CLIENT:
        raise ValueError("unexpected_bot_identity")
    if "authorization" in source or "webApplicationInfo" in source:
        raise ValueError("unexpected_existing_permissions")
    result = copy.deepcopy(source)
    result["version"] = "1.0.2"
    result["webApplicationInfo"] = {"id": CLIENT}
    result["authorization"] = {"permissions": {"resourceSpecific": [
        {"name": "ChatMessage.Read.Chat", "type": "Application"}]}}
    return result


def main():
    try:
        result = candidate(json.load(sys.stdin))
    except (ValueError, TypeError, KeyError, AttributeError):
        print("invalid_source_manifest", file=sys.stderr)
        return 2
    print(json.dumps(result, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
