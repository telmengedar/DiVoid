"""Select the MCP server, the inbox event bridge, onboarding, release, key exchange or export."""

from __future__ import annotations

import sys


def main() -> int | None:
    arguments = sys.argv[1:]
    if arguments == ["--inbox-events"]:
        from .inbox_events import main as events_main
        return events_main()
    if arguments[:1] == ["onboard"]:
        from .onboard import main as onboard_main
        return onboard_main(arguments[1:])
    if arguments[:1] == ["exchange"]:
        from .exchange import main as exchange_main
        return exchange_main(arguments[1:])
    if arguments[:1] == ["release"]:
        from .release import main as release_main
        return release_main(arguments[1:])
    if arguments[:1] == ["export"]:
        from .export import main as export_main
        return export_main(arguments[1:])
    if arguments in (["--help"], ["-h"]):
        print(
            "usage: divoid-mcp [--inbox-events | onboard <address> <token> [--replace] | "
            "release <key id> | exchange [<release>] | export [--help]]"
        )
        return 0
    if arguments:
        print("divoid_mcp error=arguments", file=sys.stderr, flush=True)
        return 2
    from .server import main as server_main
    return server_main()
