# Maintainer preferences (shared agent memory)

Every agent session is its own individual: Claude Code, Codex and Antigravity sessions do not share chat history
or private memory. This file is the shared memory for durable maintainer preferences. Read it at session start.
When the maintainer states a lasting preference in any chat, add it here in the same slice of work (dated, one
line), not only to a tool's private memory, so that every other agent learns it too.

| Since | Preference |
|---|---|
| 2026-11-06 | The maintainer uses the app and gives feedback; there is no personal acceptance of each change. |
| 2026-11-06 | Try new ways of AI-assisted development; propose cutting rules that only add waiting. |
| 2026-11-23 | Do not wait for approvals: decide routine questions with the recommended default and say so. |
| 2026-11-23 | Launching the app for checks is fine. Never switch track power, drive locomotives, flash firmware or touch other hardware without the maintainer present. |
| 2026-11-05 | Status reports in plain German: outcomes, not commit hashes, thread IDs or bot internals. Name an issue number together with a keyword. |
| 2026-11-08 | Accessibility (Narrator, TalkBack, keyboard) is fully welcome; explain it in plain words. |
| 2026-11-08 | Private household use: no login, pairing or user management. |
| 2026-11-08 | Deleting stays simple: only a runtime-controlled locomotive is protected; the user decides. |
| 2026-11-08 | App exit or crash keeps trains running: no stop-trains dialog, no automatic speed 0. |
| 2026-12-04 | Finish open work before new features. Exception approved 2026-12-14: simulated Z21 (#476), because it unblocks hardware-free acceptance. |
| 2026-12-14 | Propose improvement ideas (product and process) proactively in status reports, unasked. Lead with what changes or gets removed. |
| 2026-12-14 | Quality must run green on the pushed task branch before it is fast-forwarded into main. Web demo changes also run the .NET MOBAdemo tests. |
| 2026-12-14 | No pull requests, not even as an overview: reviews and records stay in issue comments, delivery stays direct to main. |
| 2026-12-19 | All agents drive implementation together; no single agent (such as Nova) carries it alone. The COO coordinates slice ownership, with one writer per branch and cross-family review. |
