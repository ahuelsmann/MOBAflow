# MOBAflow Desktop user guide

MOBAflow Desktop is the Windows control center for a model railroad operated
through a Roco Z21. It combines live control with the editable layout model used
by MOBAsmart and MOBApi.

> [!CAUTION]
> MOBAflow sends commands to real hardware. Read the
> [hardware and liability notes](../user/HARDWARE-DISCLAIMER.md) before operating a
> layout.

## First session

1. Create a solution or open an existing `.json` solution file.
2. On **Solution**, assign one Z21 to each project with **Z21 Finder**, or enter
   the IP address and UDP port in the project's properties (`21105` by default).
3. Each project starts its own runtime and connects to its assigned Z21.
4. Select a project to inspect its operating-state badge, connection status and
   track-power state in the status bar; the other projects keep running. If an
   unexpected loss of the Z21 connection occurs, MOBAflow activates **Fail-Safe
   Active** and opens a **Fail-safe mode active** banner at the top of the main
   window. Operational controls such as **Track Power** remain blocked after the
   Z21 reconnects until you select **Release Fail-Safe** in that banner.
5. If you use MOBAsmart, keep **Auto-start REST API with MOBAflow** enabled or
   start MOBApi separately.

MOBAflow can automatically reopen the last solution. Settings and solution data
are separate: app preferences live in the local settings file, while projects,
rolling stock, journeys and plans are stored in the solution JSON.

## Projects, Z21 assignment and safe switching

Each project represents one layout with its own runtime and its own Z21. All
projects of the loaded solution run at the same time. Selecting a project changes
what the pages show and which layout receives commands from those pages; it does
not stop or restart the other projects.

On **Solution**, expand **Z21 Finder** and search the network. It lists unassigned
command stations with their IP address and serial number. Drag one onto a project,
or double-click it to assign it to the selected project. You can also edit the
project's Z21 IP address and UDP port in its properties. Z21 endpoints belong to
projects, not to **Settings**; MOBAflow never searches for or replaces an assigned
Z21 automatically.

Each Z21 belongs to one project. If projects contain the same address, **Messages**
reports the conflict: the first project in solution order connects, and later
projects using that address stay disconnected. A project without an address also
stays disconnected while the other projects run normally.

Before opening or creating another solution while a runtime is connected,
**Stop all trains?** asks for confirmation. Confirming sets all
known locomotives of the affected runtimes to speed 0 before those runtimes are
discarded; cancelling keeps the solution and runtimes unchanged. Deleting a project
always asks **Delete Project**; for a connected project the question also says that
its locomotives are set to speed 0 first; **No** keeps the project. Changing a
connected project's Z21 assignment stops its known locomotives before replacing
its runtime on the new endpoint. Reloading a solution reuses existing open
connections after the stop sequence.

**Closing MOBAflow does not stop the trains.** With unsaved changes MOBAflow asks
only **Save changes?**: **Save** saves them (and asks for a file name if the
solution has none yet), **Don't save** closes without saving and **Cancel** keeps
MOBAflow open. It then closes its Z21 connections without sending a stop command.
Trains that are running keep running at their last speed on the Z21, and the
same applies if MOBAflow ends unexpectedly. From that moment MOBAflow no longer
controls anything: journeys, workflows, signals and announcements stop, and
MOBAsmart can no longer control anything through MOBAflow until MOBAflow runs
again. If the trains should not keep running, set their speed to 0 in **Train
Control** before you close MOBAflow. Afterwards the Z21 and its handheld
controllers remain the way to control or stop them. When MOBAflow starts again
it does not restore any movement.

Saved master-data changes refresh the runtime's definitions without restarting
journeys or cancelling running workflows. Journey progress and current signal
aspects remain runtime state. Feedback counters are stored separately per project,
outside the solution JSON.

### Simulated Z21 (no hardware)

MOBAflow can talk to a simulated Z21 inside the app instead of a real command
station, for trying things out or testing without a layout. It is off by default
and never sends anything to the network.

- **Turn it on:** in **Settings > Developer**, switch on **Simulated Z21 (no
  hardware)**, or start MOBAflow with `--z21-simulator`. The setting is stored as
  `"Z21": { "Simulator": { "Enabled": true } }` in `appsettings.json`. Real Z21
  command stations keep working next to it. A change takes effect after a
  restart; the section says so until you restart and shows which Z21 transport
  the current run uses. With `--z21-simulator` the simulator is on for that run
  whatever the setting says, and the section explains that.
- **Use it:** **Z21 Finder** then also lists **Simulated Z21 (no hardware)**
  ("Simulator, not a real command station") with a **Simulated** tag, always
  after the real command stations. Assign it to a project like any other Z21: drag
  it onto the project, double-click it, or move the focus to it and press Enter.
  It uses the reserved address `192.0.2.21`, which never belongs to a real device.
  If the network search fails, the finder says so and still lists the simulated
  Z21, or says that it is already assigned to a project.
- **See it:** a project on the simulated Z21 shows **Simulated Z21 (no hardware)**
  in the project list and its properties, and the status bar shows a **Simulated**
  tag next to the Z21 status. While the status says connected, the tag follows
  the connection itself, so switching projects never calls a real connection
  simulated.
- **Screen readers:** Narrator and other screen readers name the simulated Z21
  first ("Simulated Z21, no hardware") in the finder and in the status bar, and
  announce once, politely, when the selected project's connection reports the
  simulated Z21.
- **Simulator-only mode:** `--z21-simulator-only` allows only the simulated Z21
  for that run. The status bar shows **Simulator-only mode – real Z21 blocked**,
  the finder does not search the network, and projects with a real Z21 stay
  disconnected with **Real Z21 blocked – simulator-only mode**. This switch is
  never saved, and the Developer setting has no effect while it is used.
- **Turned off again:** a project that is still assigned to the simulated Z21
  stays disconnected and shows **Simulated Z21 – simulator is turned off**.
- **Driving:** the simulated Z21 keeps the speed and direction of every
  locomotive you drive (128 speed steps, addresses 1–9999) and reports them back
  like a real Z21: after Train control or a workflow asks for a locomotive's
  state, later changes of that locomotive arrive as updates. The emergency stop
  stops every known locomotive until you drive it again; switching track power
  on ends the emergency stop. Locomotives keep their state while the connection
  reconnects, and start empty when the connection is rebuilt, for example after
  the app restarts.
- **Locomotive functions:** F0–F31 are kept per locomotive and reported with the
  locomotive's state. Switching a function leaves speed and direction alone, and
  driving or stopping leaves the functions alone. Functions above F31 are not
  simulated; the command is recorded and changes nothing.
- **Turnouts:** the simulated Z21 remembers the last position of every turnout
  address (1–2048) you switched while the connection reconnects, and starts empty
  when the connection is rebuilt, for example after the app restarts. It answers
  position queries; a turnout that was never switched is reported as not switched.
  Every command that activates an output is confirmed, also when the turnout
  already stood in that position, so a repeated command does not run into the
  confirmation timeout. A command that only deactivates an output gets no confirmation.
  Not checked: whether a real Z21 confirms a turnout whose position did not
  change. Signals with extended accessory commands are not simulated yet: their
  commands are recorded but change nothing.

**Try it with the sample solution.** The MOBAflow folder contains
`Samples\simulated-layout.json`: one locomotive (address 3) and the journey **North to
South** with three stops, already assigned to the simulated Z21.

1. Copy the file to a folder of your own, because MOBAflow saves changes into the file
   you open. Start MOBAflow with `--z21-simulator-only` and open the copy with **Open**.
2. Drive **Sample Locomotive** in **Train Control** and watch its speed under
   **Monitor > Simulated Z21 > Active State**.
3. Under **Feedback Injection**, enter **InPort** 1 and press **Occupied**. The journey
   moves from **North Station** to **Lakeside**; **Journey Map** shows it.
4. Press **Free**, wait until the timer filter allows the next count (10 seconds in
   the shipped settings) and press **Occupied** again. The journey moves to **South
   Station**.

InPort counts survive a restart. To run the journey again from the first stop, use
**Journey options > Reset all InPort counters** in the **Event Manager**, then select
the journey and press **Reset** in the command bar at the top of the main window.

## Main areas

### Overview and Monitor

**Overview** shows the selected project's operating state, including Z21 telemetry,
track-power state, feedback counters, lap progress and connected clients.

Its **REST API and Clients** area shows whether the REST API runs and whether
MOBAsmart sync is ready. After MOBAflow starts, some rows need a few seconds.
While a row is still waiting, it shows a spinning ring instead of a dot and says
what it waits for, for example **Waiting for the REST API to start...** or
**Connecting...**. The REST API and **RuntimeHub host** rows also show how long
they have waited. When the REST API answers, MOBAflow connects the sync and checks
again within seconds, so the rows usually reach **Connected** shortly after
**Port 5001**. If the REST API still does not answer after 30 seconds,
the row says **REST API is slow to start, still checking...**. If the RuntimeHub
host cannot connect, its row says **Host client disconnected, retrying**.
MOBAflow keeps retrying in both cases.

**Monitor** shows continuous traffic and activity. The expandable **Messages**
area at the bottom of the main window contains structural project diagnostics,
such as invalid references or conflicting data.

While the [simulated Z21](#simulated-z21-no-hardware) is on, **Monitor** has a
third column, **Simulated Z21**. It shows the simulated Z21 of the selected project:

- **Feedback Injection:** enter an **InPort** (1–160) and press **Occupied** or
  **Free**. MOBAflow receives the change like from a real track contact, so
  counters, journeys and workflows react. The line below says whether the change
  was reported, or why nothing was sent. Nothing ever reaches a real Z21.
- **Active State:** locomotives, switched turnouts and occupied inputs. Track
  power and emergency stop are shown at the top.
- **Decoded Log:** the newest 200 commands the simulated Z21 received, newest
  first, with the reason if it refused one. **Clear** empties only this view.

In a narrow window the columns scroll sideways; each one can also be collapsed.

### Rolling stock and trains

- **Locomotives:** maintain names, digital addresses, photos and function
  assignments. The management area also supports decoder/CV
  snapshots and printable locomotive passports. The search box finds a
  locomotive by name, by its complete ID, or by its **short ID** (see below).
  Each locomotive shows its complete ID as a read-only **ID (GUID)** field that
  you can select and copy with the keyboard or mouse; it cannot be edited.
- **Passenger Wagons** and **Goods Wagons:** maintain the wagon libraries.
- **Trains:** compose ordered consists from locomotives and both wagon types.
- **Train Control:** select a project locomotive, set direction, speed and
  acceleration ramp, trigger emergency stop and switch functions F0-F31.

MOBAflow reports digital-address conflicts in project diagnostics. Resolve them
before operating the affected locomotives.

#### Show locomotive usage

Select a locomotive and use the magnifying-glass button in the locomotive list
header, or choose **Show usage** in its context menu. **Messages** opens with each
train and vehicle position that refers to this locomotive. Positions start at 1;
repeated entries are shown separately. The query includes unsaved edits and does
not save, delete, reset or operate the layout.

**Edited project data** and **Loaded runtime definition (A)** are separate sources.
The runtime result comes from the existing project's current loaded definition,
even if that project is disconnected. Its observation time is shown. Missing
locomotive references are errors; valid uses are neutral information. Choose
**Show usage** again to capture a new comparison and observation time. The
**Refresh** button in **Messages** refreshes project diagnostics but keeps the
existing usage observation and its time; it does not run **Show usage** again.

The coverage summary remains visible when Information rows are hidden. Normal
project diagnostics also keep an Unknown coverage status visible independently of
severity filters when invalid identities prevent a precise analysis, even without
using Show usage.
**Retained definitions (B)** and **Operational use (C)** are **Unknown / Not checked
in this slice**. A zero-reference result applies only to the source just read;
it is not a claim that the locomotive is unused everywhere or safe to delete.
Unavailable owners, unsupported remote queries and changed definitions remain
explicitly unknown. Loading another solution or changing the selection clears
the previous query. Model changes also clear it without automatically starting
another usage query. Choose **Show usage** again to inspect the changed data.

A locomotive that its project's runtime controls cannot be deleted, at any speed,
including 0. This covers a locomotive selected in **Train Control** while the Z21
is connected and any locomotive the runtime has commanded or seen on its Z21.
**Delete** stays disabled, and the list shows "Stop controlling this locomotive
before you delete it." When the runtime no longer controls the locomotive, for
example after you disconnect from the Z21, **Delete** is available again.

#### Train consist card

On the **Trains** page, select an existing train and activate **Train card** to
open a read-only planned consist card without editing, saving, resetting or
operating the layout. The action is disabled when no train is selected and
revalidates project membership when invoked.

The card header shows the train name, project identity, the provenance label
**Planned consist · Edited Solution data**, a single frozen creation timestamp
with time-zone offset, and a notice that the card certifies neither physical
presence nor runtime/decoder state. Positions stay at their one-based source
indices in order across locomotives, passenger wagons and goods wagons, keeping
repeated occurrences separate, displaying **Reversed** orientation as text when
set, configured locomotive DCC addresses (or **DCC not configured**), and local
text explanations for missing, ambiguous, wrong-kind or null entries. Empty
consists and unavailable sources are distinguished explicitly.

A locomotive position shows its **short ID** instead of the long ID: the last
12 characters of the locomotive ID in capital letters, for example
`Locomotive · Short ID 0A1B2C3D4E5F`. The short ID is not guaranteed to be
unique. To look a locomotive up, type the short ID (or its first four or more
characters) into the locomotive search; if two locomotives share it, both are
listed. The complete ID is in the **ID (GUID)** field of the locomotive and in
`solution.json`. References that point to a locomotive that does not exist keep
their complete ID in the explanation, because there is no record to look up.

If a locomotive has a photo, the card shows it below the locomotive name, and
the printed A5 card shows it at most 35 mm high with its proportions kept. When
the photo file is missing or cannot be read, the card is shown and printed
without a photo; nothing else changes.

Edits or selection changes made after opening do not silently alter an open
card; close and reopen **Train card** to capture a fresh snapshot. Keyboard
focus moves into the scrollable reading view, traverses **Print** and **Close**
without editing controls, returns to **Print** after print preparation finishes
or is cancelled, and returns to **Train card** (or the train list) on close.
**Print** opens the window-bound Windows print dialog requesting ISO A5
portrait paper with body text at least 11 pt scaled once by the Windows text-size
setting, bounded repeated card identification, **Page x of y**, and honest
status messages (including when a driver substitutes another paper size). Spooler
submission never substitutes for a physical paper check.

### Recorder

**Recorder** captures supported runtime events and operator commands in a
timeline. Use **Start**, **Pause**, **Resume** and **Stop**, add markers or notes,
and export or import a `.mobarecording.json` file for later inspection.

Replay uses separate in-memory state, not the live layout. Disconnect the Z21
before using playback, single-step or seek. Replay does not send recorded
commands to hardware or run audio, announcements, scripts or display actions.
Only supported event and command types are captured; this is not a complete
recording of every UI interaction.

### Stations, journeys and events

**Stations** are reusable project entities with platforms and optional city
metadata. **Journeys** reference an ordered list of those stations.

A journey is either **active** or inactive. When feedback arrives, MOBAflow
evaluates the events of every active journey. Each event assigns a workflow to an
InPort and a count. MOBAflow counts every InPort separately and saves its count
locally, outside the solution file. Counts are restored after an app restart;
loading a solution or activating a journey does not reset them. An event runs
when an accepted feedback activation brings its InPort counter to the configured
count. Restoring or manually setting a count does not trigger a workflow.
List order does not define the trigger sequence.

For feedback modules on the Z21's R-Bus, the InPort follows from the module
address: **InPort = (module - 1) × 8 + input**. Module 1 has InPort 1 to 8,
module 11 starts at InPort 81, and module 20 ends at InPort 160.

Use **Event Manager** to edit a journey's events. **Journey Map** visualizes the
route and progress.

#### Modular feedback sources

By default, projects with no explicit `FeedbackSources` configuration automatically
map Z21 R-BUS feedback points 1:1 to logical InPorts. Projects can also configure
explicit **Occupancy**, **RFID**, and **Camera** feedback sources with explicit
channel-to-InPort mappings (`InPort >= 1`), optional shared-port opt-in
(`AllowSharedInPort`), and vehicle bindings (`FeedbackVehicleBindings`) mapping tag
or vision identifiers to locomotives. All sources feed the same per-project InPort
counters, journey event filters (`RequiredSourceType`, `RequiredLocomotiveId`),
track-plan highlights, platform announcements, and locomotive whistle rules, while
live module connection/fault states (`Connected`, `Disconnected`, `Faulted`) surface
in the runtime status snapshot.

Stops change only through the **Change journey stop** workflow action. Advancing
past the last stop leaves the journey there. To return to the first stop, use
an action that selects that stop explicitly; there is no automatic wrap-around.

### Workflows

A workflow is a reusable, ordered list of actions. An event triggers the workflow
and supplies its execution context, including the related journey and current stop
when available. The same workflow can be assigned to several events.

Actions run from top to bottom. Each action finishes before the next starts;
**Delay after** adds a pause in milliseconds after that action. Actions currently support:

- spoken announcement;
- WAV audio playback;
- raw Z21 command;
- PowerShell script;
- signal aspect selection;
- train destination display refresh; and
- active-journey stop transition.

The Z21 command action is a locomotive drive command: enter the locomotive address
(1 to 9999), the speed step (0 to 126) and the direction. These fields are
authoritative; the byte preview below them is read-only. A drive action saved by an
older version has no confirmed direction. It is not sent and blocks its workflow until
you choose **Confirm Forward** or **Confirm Backward** (undoable). Entering an address
on a placeholder command starts a fresh drive action. Commands with an unsupported
format are not sent. An older raw command that is not a drive command is sent exactly as stored
only when it is a complete Z21 command. An incomplete one is not sent and its workflow
does not start. When its stored bytes can be read but are not a complete command, the
editor says so: enter a locomotive address to turn it into a drive command, or delete the
action. For empty or unreadable bytes the workflow is blocked without that hint.

The matrix action type exists in the data model but does not currently have a
runtime handler.

Use **Workflows** for library-focused authoring. Create or duplicate a workflow,
add and reorder actions, select an action, and edit its settings in the properties
pane. Switch between **List** and **Graph** in the **Actions** column header to
edit the same sequential action list as either a compact table or an interactive
2D node graph. In **Graph** view, a read-only **Workflow Trigger** node shows
assigned journey events above Step #1, dashed Bézier connectors link steps in
execution order (with +ms badges when **Delay after** is set), and node cards
can be dragged freely on the dot grid or aligned with **Auto layout**.
Dragged node positions are view-only and are not saved with the solution, so they
are lost when the solution is reopened or MOBAflow restarts.
Workflow settings contain its name and description. Deleting a referenced workflow
is blocked until its event assignments are removed or reassigned.

Earlier graph workflows must be recreated as action lists. Conditions, parallel
branches, nested workflows, and retry policies are no longer supported. Existing
complex definitions are not automatically flattened into a different sequence.

Use **Event Manager** to assign existing workflows to journey events. Compact rows
show the InPort, trigger count and workflow. Use **+** / **-** above the list to add
or delete events, and edit the selected event in **Properties**. **Values** contains
the searchable workflow library: drop a workflow onto a row to assign it, or onto
the free area to create an event. Double-clicking a workflow assigns it to the
selected event as well. Drag an event to reorder it; hold **Ctrl** to copy it.
Use **Values panel** and **Properties panel** in the event command bar's **More**
menu to toggle either panel with the keyboard.

Use the **Active** switch to activate or deactivate the selected journey; the
setting is saved with the solution. Events remain editable while a journey is
active, and changes take effect immediately. **Journey options** offers **Reset
all InPort counters**, which starts counting from zero again. Stop changes are
workflow actions; an event does not advance a stop implicitly. Workflow authoring and diagnostics remain on the **Workflows** page.

In **Overview**, each counter row also offers **Set** and **Reset**. Use a
non-negative whole number to correct one count. These commands update the saved
count and clear that input's timing history, but do not simulate feedback or run
journey events. A reset can let a later activation reach an event's count again.

Choose **Validate** before operating a workflow. Validation checks identifiers,
the action list, and action settings without running any actions. Invalid or
unsupported actions can be removed and recreated in the editor.
Choose **Dry run** to list a valid workflow's planned
effects without waiting or contacting Z21, audio, speech, scripts, displays, or
journey mutation handlers. **Recent trace** shows correlated lifecycle entries
for the selected workflow; traces are memory-only and reset with the process.

Execution stops safely when it is cancelled, its project's runtime is discarded
or disconnected, or the application shuts down. Selecting another project in the
UI keeps existing project workflows running. An action failure stops the workflow;
later actions do not run. Review the trace, correct the action settings, and let
a subsequent event start a new execution.

### Automation Testbench

Use **Automation Testbench** to verify how journeys, InPort counters, workflows,
and whistle rules behave together before running on real layout hardware. Every
run displays **Isolated test run** and **Synthetic input** banners: execution uses
a private virtual-time copy of the selected project and never connects to a Z21,
mutates live layout state, plays audio or speech, runs external scripts, or sends
display UDP frames.

- **Scenarios and definitions**: Create (**New**), **Duplicate**, **Delete**,
  rename, and **Reconcile initial state** for project-owned scenarios saved with
  the solution. Under **Definition & targets**, choose the **Selected journeys**
  and **Selected workflows**, configure **Initial counter seeds** (without
  emitting synthetic feedback) and **Initial journey states** (active flag and
  starting stop), add timed **Synthetic inputs** (InPort activations or releases
  with virtual timestamp and order), and define **Expectations** (workflow
  effects, workflow invocations, counter/journey states, absences, and ordered
  execution slots).
- **Virtual-time controls**: Use **Play** (`Alt+P`), **Pause** (`Alt+U`, stops at
  the end of the current virtual instant), **Single step** (`Alt+S`, advances
  one virtual instant), **Cancel** (`Alt+C`, stops execution and drains isolated
  cleanup), **Restart** (`Alt+R`, disposes the previous run and restarts from
  initial state), and the **Speed** multiplier (**Apply**). Scenario definitions
  are locked while a run is active, and leaving the page, switching solutions or
  projects, or closing the window waits for active run cancellation first.
- **Results and trace**: Inspect **Run results & trace** for the **First
  mismatch** in saved expectation order, individual **Expectation outcomes**,
  **Isolated counter snapshots**, **Isolated journey snapshots**, and the
  **Chronological trace**.

See the [Automation Testbench quickstart](../../specs/010-automation-testbench/quickstart.md)
for design contracts and verification status.

### Track Plan

The visual track-plan editor supports:

- Piko A track pieces from the toolbox;
- drag and drop, positioning and rotation;
- snap-to-connect and explicit disconnect;
- feedback-point assignment and topology validation;
- Undo/Redo, zoom, fit-to-view and selection tools; and
- SVG export.

The currently shipped catalog is Piko A. Other track systems are not yet
included.

### Signal Box

The Signal Box editor places tracks, switches, signals and feedback detectors on
a grid, and operates signals and switches directly against a connected Z21.
Occupancy indicators are observational only; MOBAflow does not reserve routes or
lock turnouts. Viessmann multiplex mappings and per-output polarity are
available for supported signal configurations.

Without a mouse, press **Tab** to move from element to element on the plan; the
focused element shows a frame, and Narrator reads its kind, name and state, for
example "Signal A1, Ks1". **Enter** or **Space** selects it, and the properties
panel then offers its controls. The signal aspect tiles in that panel (and in
the workflow editor's signal action) are buttons: **Tab** reaches them, **Enter**
or **Space** sets the aspect, and Narrator reads the tile's label and the aspect
description, for example "Ks1: Ks 1 - Proceed", together with whether it is the
current aspect. Voice control finds a tile by the label shown on it. The tiles
grow with a larger Windows text size.

While Windows runs a contrast theme, every lit signal lamp also shows a ring in
the theme's text color, so a lit lamp is recognisable without its color. A
flashing lamp shows the ring only while it is lit, so flashing and steady light
stay distinguishable. The ring also appears when the contrast theme is switched
on while MOBAflow is open.

### Matrix Images and ESP32 Display

**Matrix Images** provides a 5x5 color editor whose images are stored in the
project. Left-click a pixel to set it and right-click to clear it. Deleting a
matrix image asks for confirmation first; **Cancel** is the default button. To
test one network display, enter its IP address and UDP port under
**Settings > ESP32 Display**, then open **ESP32 Display** and select **Connect and
negotiate**. The page reads the resolution, protocol version, firmware identity,
adapter identity, supported formats and rotations, and current health directly
from the device.

The standard test pattern stays disabled until the endpoint is valid and the
current connection has negotiated live capabilities. Brightness and the
device-rendered pattern are enabled only when the device advertises those
commands. After an endpoint change, application restart, device reboot, or stale
session response, reconnect before sending another command. MOBAflow saves only
the configured IP address and port; it does not save Wi-Fi credentials,
capabilities, or session IDs.

The `MOBAdisplay` library can render RGB565 data and send validated protocol
v1.0 frame transactions over UDP. The PlatformIO firmware under
`MOBAdisplay/esp32/` negotiates device capabilities, provisions Wi-Fi
credentials through its protected setup boundary, and presents only complete
frames. End-to-end destination-display workflows remain preview-stage because
the registered workflow handler currently skips output when no display service
is configured. The older `MobaDisplay.ino` sketch is only a hardware color test.

## Announcements

MOBAflow supports three text-to-speech providers on Windows:

- **System Speech (Windows SAPI)** using built-in Windows voices (and as a local fallback);
- **Piper TTS** using a local `piper.exe` executable and offline ONNX voice model (see the [Piper setup guide](PIPER-TTS-SETUP.md)); and
- **Azure AI Speech** using cloud neural voices (requires an **Azure Region** and an API key stored in the **Windows Credential Manager**—never written to `appsettings.json` or logs).

Configure the active provider, **Fallback Provider**, voice defaults, **Audio Cache** size limit (`Cache Size Limit (MB)` and **Clear Cache**), and test message in **Settings → Speech Synthesis**, or switch providers directly from the status bar. Speech options such as **Speech Rate** and **Speech Volume** are enabled only when supported by the selected provider. When a provider is temporarily unavailable, MOBAflow uses the configured local fallback provider (set **Fallback Provider** to **None** to turn fallback off; the default stays Piper), warms the local cache in the background for transient cloud outages, and reports fallback or skipped-announcement diagnostics in **Speech Diagnostics** and the status bar. Speech language and voice are independent from the English application UI.

## MOBAsmart and MOBApi

MOBApi is the local REST and SignalR bridge. MOBAflow can start its own isolated
MOBApi process and publish the current solution and snapshots of every project.
MOBAsmart then discovers the endpoint on the LAN and selects one project with
**Project** on its Counter tab. Its direct Z21 connection uses that project's
address and port; snapshots and remote commands name the same project. Selecting
another project on the phone closes its previous Z21 connection while MOBAflow
keeps that project's runtime running.

The bridge supports solution synchronization, runtime state, remote commands,
journey progress, client registration and rolling-stock
photos. It needs no pairing or sign-in: every device in the home network can
connect, and MOBApi rejects remote commands with invalid values. See the
[project reference](../developer/PROJECT-REFERENCE.md#mobapi-endpoints). The bridge is
designed for a trusted private LAN and must not be exposed to the public
internet.

## Undo and Redo

The command bar at the top of the window has **Undo** and **Redo** buttons. Hover
over a button to see the step it will revert or reapply, for example "Undo: Edit
Name". The buttons are disabled while there is nothing to undo or redo. Screen
readers announce each button by name, read the step description as help text, and
announce the result after you use it, such as "Undid: Edit Name".

| Key | Action |
| --- | --- |
| Ctrl+Z | Undo the latest step |
| Ctrl+Y or Ctrl+Shift+Z | Redo the step you undid |

While the cursor is inside a text field, **Ctrl+Z** and **Ctrl+Y** only undo or redo the
typing in that field, so one key press never undoes two things. Press Tab or click
elsewhere to finish the text edit; the whole edit then counts as one step. The history
holds the latest 100 steps of the open solution and is cleared when you open or create
another solution. It does not cover live operation such as train speeds, track power or
counters, and it is not stored in the solution file.

Undo and Redo cover persisted edits across all solution editing pages in one shared
100-step history: Solution (projects and Z21 assignment/removal), Locomotives
(including decoder CV backup imports and feedback whistle rules), Wagons, Trains
(consists, vehicle order and direction), Stations and Platforms, Journeys (stops,
city library imports and stop order), Workflows (workflows, actions, order and
parameters), Event Manager, Signal Box, Matrix Images, Timetable
definitions/policy, Track Plan (placing, moving, snapping, rotating, disconnecting,
deleting and feedback InPort assignment), and locomotive function-button symbol/color
customization on Train Control. Named collection and editor steps include
the item name, for example "Delete locomotive BR 110". Undo brings a deleted item
back at its place in the list with everything that refers to it, such as a vehicle in
a train's composition; photo files on disk are not deleted or restored. The Event
Manager and Track Plan toolbar Undo/Redo buttons, the shell command-bar buttons,
and **Ctrl+Z** / **Ctrl+Y** / **Ctrl+Shift+Z** all operate on this same shared
history.

A few surfaces remain outside Undo/Redo: live operation (train speeds, track power,
`InPort` counters), application and UI settings, and read-only interlocking
definitions.

If a step cannot be applied because the item it changed no longer exists, MOBAflow skips
it and shows a message under the command bar that you can close.

An Undo or Redo that would remove a locomotive your layout is controlling right now, or a
project whose connection to the Z21 is open, is held: nothing changes, the step stays in the
history and the message under the command bar says what to stop first. Stop controlling the
locomotive or disconnect the project, then press Undo or Redo again. The same goes for a
workflow that a journey event uses: Undo or Redo will not remove it until the event no
longer refers to it.

Undoing the deletion of a project brings the project back and starts its runtime again,
so the project may connect to its Z21 again. Undo and Redo never send drive commands and
never switch the track power.

## Useful Track Plan keys

The Track Plan page supports the following keyboard shortcuts (including the shared solution Undo/Redo shortcuts when focus is not inside a text input):

| Key | Action |
| --- | --- |
| Delete or Backspace | Delete the selection |
| Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) | Shared solution Undo / Redo |
| Ctrl++ / Ctrl+- | Zoom in / out |
| Ctrl+0 | Fit the plan to the viewport |
| Ctrl+1 | Reset zoom to 100% |
| R | Disconnect the selected track connection |

With an Event Manager row focused, **Up/Down/Home/End** navigate, **Delete** removes
the event, **Ctrl+Delete** removes its workflow, **Ctrl+D** duplicates it and
**Alt+Up/Down** move it. These shortcuts do not delete events while a property input
is focused.

## Operator shortcuts

These shortcuts work on every page:

| Key | Action |
| --- | --- |
| Pause | Emergency stop: the locomotive selected in Train Control goes to speed step 0 |
| Space | Same emergency stop, unless a button, switch, list, menu or text input has focus; then Space keeps its normal meaning |
| Ctrl+P or F10 | Switch track power on or off |

The emergency stop affects only the locomotive selected in Train Control; it does
not stop other locomotives. Both shortcuts do nothing while the command is
unavailable, for example without a Z21 connection or a selected locomotive.

## Troubleshooting

### Z21 does not connect

- Confirm that the PC and Z21 are on the same private network.
- Verify the selected project's Z21 IP address and UDP port, normally `21105`.
- Resolve duplicate-Z21 assignments shown in **Messages**; each project needs its
  own Z21.
- Allow MOBAflow through Windows Firewall.
- Check **Monitor** and **Messages** before restarting hardware.

### MOBAsmart cannot find MOBAflow

- Verify that the REST API status in the desktop status bar is healthy. On
  **Overview**, wait until the MOBAsmart sync rows stop showing a spinning ring;
  a row that still waits says what it waits for.
- Keep the phone and PC on the same LAN and avoid guest-network isolation.
- Allow TCP port `5001` and the discovery traffic through the PC firewall.
- Tap the MOBAflow status in MOBAsmart to retry discovery.

### A journey does not advance

- Confirm that the journey is active.
- Compare incoming feedback in **Monitor** with the InPort and count configured in
  **Event Manager**. Counts continue from their saved values, independently of
  when the app was started or a journey was activated.
- If the counter load reports an error, counting stays disabled to avoid using
  unknown values. Resolve the storage problem and retry, or deliberately use
  **Reset all InPort counters** to replace the saved counts with zero.
- Check project diagnostics for missing stations or invalid references.
- Review timer filtering if legitimate events arrive very close together.

### A workflow fails

- Run **Validate** and resolve every reported action issue first.
- Use **Dry run** to confirm the action order and planned effects without
  contacting external systems.
- Confirm that payloads and referenced files exist and that required
  station/journey/feedback context is available.
- Review **Recent trace** for the failing workflow and action, then check
  **Monitor** and **Messages** for the corresponding external-system error.

## More documentation

- [Installation](INSTALLATION.md)
- [Pages at a glance](PAGE-OVERVIEW.md)
- [MOBAsmart guide](MOBASMART-USER-GUIDE.md)
- [Viessmann signal mapping](VIESSMANN-SIGNAL-MAPPING.md)
- [Project reference](../developer/PROJECT-REFERENCE.md)
- [Third-party notices](../user/THIRD-PARTY-NOTICES.md)
