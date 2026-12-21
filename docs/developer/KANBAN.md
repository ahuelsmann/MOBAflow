# GitHub Kanban

MOBAflow uses one private GitHub Project named
Kanban (`https://github.com/users/ahuelsmann/projects/1`); opening it requires a
signed-in GitHub account with access. It is a view of work
from this repository, not a second project inside MOBAflow. Issues and pull
requests remain the work items; the Kanban adds shared fields and useful views.

## Fields

| Field          | Values                                                                                    |
| -------------- | ----------------------------------------------------------------------------------------- |
| Status         | Inbox, Planned, Ready, In progress, In review, Done                                       |
| Priority       | P0, P1, P2, P3                                                                            |
| Area           | MOBAflow, MOBAsmart, MOBApi, MOBAdisplay, Track plan, Z21, Documentation, Infrastructure  |
| Type           | Feature, Bug, Refactoring, Documentation, Security, Release                               |
| Target release | First stable release, Future                                                              |
| Risk class     | H, M, L (review-fix rounds keep their slice's class)                                      |
| Locked areas   | Text: projects or folders the open slice locks, for example `SharedUI/ViewModel`          |
| Writer         | Text: the one named Senior Developer who pushes to the slice branch                       |
| Acceptance     | Pending, Implemented, Tech verified, Integrated, Practical/HW pending, Accepted, Released |
| Evidence       | Text: dated evidence summary with the compared head, run IDs and missing acceptance       |

Acceptance and Evidence are described in [Delivery and acceptance evidence](#delivery-and-acceptance-evidence).

Risk class, Locked areas and Writer are filled for items that represent an open slice (a Draft PR) and mirror the
slice header block of the PR body. The COO adds each slice PR to the project when the slice starts and sets these
fields. The PR header is the source of truth; if the Kanban field differs, the Kanban field is corrected to match.

Status for slices: **Planned** = slice cut, design note awaiting Go; **Ready** = Go given, the writer may start
(this is not the PR's "Ready for review"); **In progress** = implementation and review fixes; **In review** = PR
marked ready for review, final review and armed auto-merge; **Done** = merged. Open slices are the items with
Risk class set and a Status from Planned to In review.

Status for issues (items without Risk class): **Planned** = accepted backlog; **Ready** = the maintainer's pull
trigger for the COO to take the issue in; **In progress** = claimed by the COO, in analysis, waiting for a
maintainer decision or in slice delivery; **Done** = closed, delivered or decided against. Only the COO claims
Ready issues (its scheduled monitoring session, Claude Monitor, does this on its behalf). It claims an issue when
its analysis or first slice can start and moves it to In progress at once. Issues that need specification or an
open product, UX or architecture decision start with a Decision & Steering Triad analysis and a concise
recommendation, not with code, even when the WIP limit is reached. Slices cut from an issue follow the WIP limit,
locks, design Go and veto rules in
[master coordination](../../.github/instructions/master-coordination.instructions.md#board-locks-and-wip-limit).

## Views

1. **Current work** filters the board to Planned, Ready, In progress, and In review (open slices and issues).
2. **Product areas** groups work by Area.
3. **Quality & maintenance** collects Infrastructure work, including security and dependency maintenance.
4. **Roadmap** groups work by Target release.
5. **Completed** filters the board to Done.
6. **Delivery & Acceptance** is a table filtered to items with an Acceptance value (`has:acceptance`). It shows
   Title, Status, Acceptance, Evidence, Linked pull requests, Target release and Milestone.

GitHub Projects cannot combine different fields with an `OR` filter. Security
and dependency-maintenance items therefore use the Infrastructure area so they
appear together in **Quality & maintenance**.

## Slices, locks and WIP limit

The flow in [master coordination](../../.github/instructions/master-coordination.instructions.md#board-locks-and-wip-limit)
uses the open slices (items with Risk class set) for its checks: a new slice may start only in an area that no
open item lists under Locked areas, and at most three code slices (documentation-only slices excluded) are open.
Locks, design Go, handovers and merges are logged as comments on the Draft PR; the item fields hold only the
current state.

## Delivery and acceptance evidence

Status says where the work is in the flow. Acceptance says how far the delivered result is proven. The two fields
are independent: a Done issue can still be Practical/HW pending, and an In review item can already be Integrated.
The view is a read-only projection for transparency. It is not a second queue and does not allocate work.

| Acceptance           | Meaning                                                                                         |
| -------------------- | ----------------------------------------------------------------------------------------------- |
| Pending              | No implementation on `main` or a task branch yet                                                |
| Implemented          | Code exists on a task branch or `main`, but current technical evidence is missing, stale or red |
| Tech verified        | Dated green Release, analyzer and test evidence on a named head; not practical acceptance       |
| Integrated           | On `main` with current technical evidence; the item has no practical acceptance part            |
| Practical/HW pending | Integrated, but manual, device or hardware acceptance is still outstanding                      |
| Accepted             | Acceptance recorded with date and evidence link; this is not a release                          |
| Released             | Contained in a published GitHub release; Evidence links that release                            |

Rules:

- Nothing sets Acceptance automatically. A draft or task branch is never Tech verified by itself, a merged
  commit is never Accepted by itself, and a closed issue or merged change is never Released.
- Released requires a published GitHub release that contains the change. Until #144 publishes the first release,
  no item is Released.
- Evidence starts with the date it was checked and names what was compared: the commit (`main` or branch head),
  the CI run ID and its result. Write missing parts explicitly, for example `Manual Narrator acceptance: missing`.
  A later red `main` run is stated, not hidden.
- Evidence that is older than the current head of the item's code is stale; lower the value to Implemented until
  new checks are recorded.
- The writer or COO sets Implemented and Tech verified when the slice changes state. The COO sets Integrated after
  the Master merge. Practical/HW pending, Accepted and Released are set by the COO only from recorded manual,
  hardware or release evidence. The maintainer may correct any value.
- Items without an Acceptance value are not shown in the view. Set it for delivery items when they enter
  In progress or are touched by a merge; there is no bulk backfill of old items.

Examples (2026-11-29): #343 and #374 are on `main`, but the main CI run on their head is red (Implemented); #11
stays Implemented because its Release Studio workflow last changed in that red head; #569 drops back to
Implemented because `c5be9a169` changed its UIA runner after the green run on `eaffb8dd6` and that run is red;
#497 has green technical evidence but no dated acceptance record (Tech verified); #382 has a green benchmark baseline on `main`
while hardware measurements and threshold sign-off are open (Practical/HW pending); #144 still owns MVP, download
and release acceptance (Pending).

This change affects tracking only, not application behavior, so the user wiki under `docs/wiki/` needs no update.

## Automation

The enabled GitHub Project workflows automatically add repository issues, react
to linked and merged pull requests, and keep closed work synchronized. These
built-in workflows change only `Status`: linking a pull request moves an item to
`In progress`, and a merged pull request or a closed issue moves it to `Done`.
They never set `Acceptance` or `Evidence`; a draft, a merge or an issue close
leaves `Acceptance` unchanged, and only the manual rules in
[Delivery and acceptance evidence](#delivery-and-acceptance-evidence) change it. The
scheduled repository workflow marks inactive issues and pull requests as
`stale` after 60 days for review, but never closes them automatically.

## Operating rules

- Product behavior is tracked in one focused issue; epics only aggregate status.
- Every implementation pull request links its issue and lists exact validation.
- Milestones define committed release scope; Target release organizes the Kanban.
- Coverage values are quoted only from archived Cobertura artifacts.
- Release acceptance links a signed-tag workflow run, draft release, and manual compatibility evidence.
- The roadmap communicates outcomes, not unverified dates.
