# Development

`codux-duck` is a standalone C# / .NET Framework application. All source,
assets, scripts, and checks live in this repository. Building it does not require
Codux source, Rust, Node.js, or an npm release. The optional installer connects it
to the shared Codex/Codux completion notification.

## Build and try

From the repository root on Windows x64:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1 -Check
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/run.ps1
```

The build uses the Windows .NET Framework C# compiler; no Rust, Node.js, or Python
runtime is needed by the duck. Output is stored in `.build/`. You can also
open `.build/CoduxDuck.exe` directly. Keep its three asset files beside it.

The duck appears near the cursor, flaps, falls, lands, quacks once, then walks.
It can run and jump between neighboring side-by-side monitor work areas.
The last 60 ms of the run use a crouched pose while still moving; takeoff has no
stationary pause at the monitor edge.
Left-click the duck once to show its session title in a pixel speech bubble.
Movement and sound stop while the title is visible. Left-click the duck or its
bubble again to dismiss only that duck. Right-click does nothing.
The bubble reads the latest matching name from `session_index.jsonl` in the configured
Codex home. It does not read conversation messages or the database. If no name is
available, it shows the project directory and a short thread ID; manual launches
show `Codux Duck`. Long names use at most two lines, and the bubble stays within
the monitor work area's horizontal edges. Titles are not written to diagnostics.
Each manual launch creates a separate duck. Completion notifications are deduplicated
by thread ID and turn ID, including repeat delivery after dismissal. Different
completed turns can have separate ducks, even in the same session. Simultaneous
ducks get separate initial offsets. If another duck is quacking, the new duck's
quack is silent. It should not take keyboard focus.
The window keeps its native topmost state on creation, after showing, when the
foreground app changes, and with a one-second refresh. These requests preserve
keyboard focus, window geometry, and the owner's window order.

## Connect completion notifications locally

This uses the shared Codex/Codux user-level `notify` setting. It applies to both
applications and preserves the existing notification command, including a
computer-use wrapper. It does not replace the installed CLI or its background
server. Run these commands in a normal terminal; Python 3.11+ is needed only for
installation and removal, not for notification handling.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/install.ps1 -Action Enable
```

Restart the Codux/Codex session after enabling. A supported `agent-turn-complete`
event with a thread ID and turn ID can create one duck. The hook forwards all
events unchanged to the previous notifier before applying its own filters.
It does not wait for the previous handler to exit.

Since 0.1.2, internal-request filtering happens before a window, audio, replay
lease, or rollout observer starts. It matches the single-input request envelopes
used by Codex 0.172.0: the recap instruction header and ordered section markers,
or the full title-generation instructions and input delimiter. It accepts LF and
CRLF. Recap requests are ignored even if their response is empty or malformed.
An answer's heading/JSON shape, a missing session title, and an unavailable
rollout file are not reasons to hide a notification. These signatures cannot
identify every future internal task or distinguish a user who submits the exact
internal envelope; unknown formats retain the normal notification behavior.

Since 0.1.3, the hook checks the first `session_meta` record for the matching
thread ID before showing a window, playing audio, or claiming a replay key.
It ignores subagent and internal sessions even when they produce a
`final_answer`. A user fork alone does not indicate a subagent. For other
sessions the hook rejects aborted turns and notifications identified as
`commentary` or `partial_answer` by an explicit phase or an exact message
hash in the same turn. If the message is omitted, a completed turn with
only progress can also be filtered. Missing session files and inconclusive
phase evidence retain the ordinary completion alert. A filtered update
leaves the same turn's final notification eligible for display.

Use `-Silent` with Enable to disable duck sounds. To inspect or disable:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/install.ps1 -Action Status
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/install.ps1 -Action Disable
```

The installer copies the small runtime to `%LOCALAPPDATA%/Codux/Duck/`, backs up
`$CODEX_HOME/config.toml` (or `~/.codex/config.toml`), and changes only its root
`notify` value. Disable restores the original notification command while keeping
later unrelated config edits. If another app has replaced the notifier, Disable
refuses to overwrite it. A computer-use `--previous-notify` wrapper around the exact
registered duck hook is supported: Status recognizes it, Enable updates the inner
hook, and Disable removes only that hook while preserving the outer wrapper.
An identical computer-use handler already outside the duck is not forwarded twice.
Unknown wrappers or a duck belonging to a different installation are not rewritten.
Runtime versions are immutable so an already visible duck
can finish using its old files. No public release is uploaded by these commands.

The installation directory intentionally remains `%LOCALAPPDATA%/Codux/Duck/`
when migrating from the former Codux companion. Its ownership record, prior
notification handler, replay history, and logs remain usable. Enable upgrades the
existing registered hook rather than registering a second notification chain.

For a bounded, muted desktop check:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/run.ps1 -Silent -CloseAfter 15
```

`-Build` rebuilds first. `-JumpDemo` starts near an edge to exercise monitor
transfers without waiting for a full walk. `-Silent` preserves the audio clock
while sending silent samples to the audio device. It does not mute other apps.

## Diagnostics and verification

- `build.ps1 -Check` runs deterministic motion and asset checks without showing a
  window or playing audio. It is not a substitute for a desktop check.
- On exit, `.build/traces/<event-hash>.json` records motion events, cursor-read success,
  monitor geometry, audio failures, window activation, and the dismissal reason.
- `.build/error.log` records runtime errors. These files remain local.
- Installed hooks store these diagnostics in `%LOCALAPPDATA%/Codux/Duck/` instead.
  Only hashed event, thread, turn, and working-directory identities are retained;
  the notification's prompt, answer, and session title are never recorded.
  Replay markers are bounded to 512 events / 30 days, and completed traces to 128.
- `diagnostics/<UTC-time>-<launch-id>.json` is created on receipt, before a window is
  shown, and updated atomically through forwarding, suppression, display, and exit.
  It records manual versus notification launch, client/event type, message count,
  answer presence, process ID, binary SHA-256, and the available ancestor executable
  names/PIDs. It does not record command lines, full payloads, or other processes.
  Ancestors may already have exited; an unavailable parent is not proof of a manual
  launch. At most 256 invocation records / 30 days are retained.
  This distinguishes fresh completions, duplicate delivery, and old ducks still
  walking around. The shared hook can receive completions from other Codex sessions
  and clients; it does not run on a timer. Existing ducks use the runtime that
  originally created them, so reconnect and restart Codux/Codex after updating.
- Since 0.1.1, schema 2 records the duck version and `notification_evidence`:
  the message's SHA-256, length, line count, a known Codex recap prompt match, and
  the `{summary, next_action}` output shape. A recap heading is a separate hint.
  Only booleans, hashes, counts, and fixed labels are stored, never the text.
  The prompt signature comes from Codex 0.172.0. A future prompt change may not
  match, and user-requested JSON can have the same shape; these are diagnostic
  hints, not authoritative source or phase labels.
- Since 0.1.2, `notification_evidence.internal_request_kind` reports the stricter
  filter match. A blocked invocation ends with `phase: suppressed` and reason
  `internal-recap` or `internal-thread-title`. It has no shown event or rollout
  observations. The original notifier still receives the original payload.
- Since 0.1.3, additional suppression reasons include `session-subagent`,
  `session-internal`, `turn-aborted`, `turn-commentary`, and `turn-partial-answer`.
  The hook reads up to 128 KiB of the first line even for long sessions.
  An identified subagent or internal session needs no transcript scan.
- For phase checks, `turn_evidence.observations` compares the exact
  thread and turn with local `sessions/` or `archived_sessions/` records. It
  records response phases and event phases separately, exact notification-text
  hash matches, turn start/completion/abort markers, and compaction markers.
  `notification_phase` is inferred only from exact matches within an identified
  turn; absent phases stay `unknown`, and conflicting matches are `ambiguous`.
  Counts from the response and event streams must not be added together.
- Each observation reads at most the last 2 MiB. The initial check happens
  before display and may retry once after 250 ms if the file or turn has
  not been written yet. A shown duck rechecks after two seconds on a
  background thread for diagnostics only. Directory
  lookup is bounded to 512 directories and a 300 ms traversal budget per attempt;
  no session database is opened. Early dismissal can leave
  `awaiting-second-observation`.
  There is no additional persistent process or polling service.
- `not-found`, `lookup-limit`, `lookup-unavailable`, `access-denied`, truncated
  windows, and unfinished JSON lines indicate incomplete evidence. Recap threads
  can be ephemeral and have no rollout file. `final_answer_observed: false` means
  no final was observed in that scoped window, not proof that none existed.
  Hidden markup stripped from notifications can also prevent an exact hash match.
  A negative `notify_minus_completion_ms` means notification preceded the saved
  completion timestamp. Timing alone does not suppress notifications.
- When investigating an unexpected duck, compare its `received_utc`, client,
  event key, `notification_evidence`, and observations with the shown/closed
  history. This distinguishes a new internal request from an old visible duck
  or duplicate delivery. Old schema 1 records cannot recover missing evidence.
- An unchanged foreground window immediately after showing and zero activation
  events help check focus behavior. The final foreground comparison alone is not
  conclusive if the user switched apps during the test.
- Traces also record topmost refreshes, native failures, and the last Windows error
  code. The self-test checks native topmost recovery and focus preservation using
  an unshown window; visible stacking still needs a desktop check.

Desktop acceptance checks: visible transparent sprite; appearance near the real
cursor; no keyboard-focus theft; first left-click shows the title and stops movement;
second left-click dismisses; right-click does nothing; no duplicate for the same turn;
and transfers across the user's actual monitors. Mixed-DPI and vertically stacked
monitor arrangements need further work. The sprite currently has a fixed physical
size of 128 by 128 pixels. Motion parameters are still in C#; the JSON provides
assets and the mouth-animation timeline, not a complete runtime settings editor.

## Repository and integration boundary

The repository contains maintained source and runtime assets. Build outputs,
handoff notes, personal session history, old concepts, and desktop test reports
stay ignored. Pull requests run `Check codux-duck`. A push to `main` runs
`Release codux-duck`: native tests, isolated installer tests, packaging, and the
packaged executable's self-check. Only this project is built.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1 -Check
python -m unittest discover -s tests -v
```

These checks use temporary test configuration and do not change the installed
notification hook. Run them before enabling a new build. Native self-tests also
write synthetic speech-bubble previews under `.build/` for visual inspection.

Completion integration uses an explicit enable/disable setting.

## Windows release

The downloadable EXE is a setup window with Enable notifications, Disable
notifications, Test duck, and Mute quack. It bundles the small native duck and a
Python/Tcl/Tk runtime with PyInstaller. End users do not install Python. The duck
itself still runs directly on .NET Framework; Python is used only while setup is
open. Closing setup does not stop installed notifications.

To package locally, use Windows x64 with Python 3.12 and its Tcl/Tk component:

```powershell
python -m pip install -r scripts/requirements-build.txt
python scripts/package.py
```

This writes an EXE and SHA256SUMS.txt under `dist/`. The package check runs the
downloadable EXE with no Python on PATH, exercises install/upgrade/disable with
temporary configuration, runs the native tests, and instantiates the bundled UI
without displaying it. It never updates the developer's real notification hook.

To release, update `VERSION` and push to `main`. The release workflow publishes a
new version only after all checks pass. It uploads both files to a draft, then
publishes the draft. An already published version is never overwritten. No npm
package or Codux release is involved. The workflow uses its repository-scoped
GitHub token and needs no personal token or additional secrets. Pull requests
cannot run the publishing job. Manual workflow dispatch on `main` is available
for retrying a failed build. The executable is currently unsigned.

Setup keeps `%LOCALAPPDATA%/Codux/Duck/` for compatibility with existing users.
Preview stages a runtime but does not edit `notify`. Disable restores the prior
notifier; it does not remove runtime files or logs or close already visible ducks.
Updates are manual: download a newer setup EXE, enable, and restart Codex/Codux.

## Assets

The white duck sprites were generated for this project. The current atlas has
29 frames of 64 by 64 pixels. The WAV is "QUACK 4" by Stu9, converted to mono
PCM16 at 22,050 Hz and synchronized to the mouth timeline. See [NOTICE](../NOTICE)
for its source and Pixabay Content License. The code's Apache-2.0 license does
not apply to this recording. Packaged Python and Tcl/Tk license notices are
collected from the build toolchain, bundled, and copied beside installed settings.
