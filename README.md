# codux-duck

A small desktop duck that tells you when Codex or Codux finishes a task.
It lands near your cursor, quacks, and wanders between neighboring monitors.

![A duck arrives, quacks, hops between displays, shows the session title on the first click, and disappears on the second click.](docs/media/demo.gif)

**[Download for Windows](https://github.com/eun0571/codux-duck/releases/latest)**

## Install

1. Download the Windows x64 `.exe` from Releases and open it.
2. Click **Enable notifications**. Choose **Mute quack** if you prefer.
3. Restart Codex/Codux so it loads the notification change.

Windows 10/11 x64 is supported. Python, npm, Rust, and a Codux build are not needed.
The setup file is not digitally signed. No administrator access is required.
Use **Test duck** to try it before enabling notifications.

- First left click: show the session title and stop movement and sound.
- Second left click: dismiss that duck. Right click does nothing.
- Different completed turns can create separate ducks. Duplicate events are ignored.

The shared Codex `notify` setting can receive completions from the CLI and the
desktop app. The existing notification handler is preserved. The duck runs only
when notified; there is no background polling service or startup task. Clicking
does not navigate to a session or terminal.

The duck listens for Codex's `agent-turn-complete` notification. Before it
appears, it checks local session records to skip subagent completions,
internal tasks, progress updates, partial answers, and aborted turns. A
subagent can finish while the main answer is still in progress. Its own
final answer stays silent. Recognized recap and automatic title requests
also stay silent. If the session or phase can't be identified, the duck
keeps the normal completion alert so a real answer isn't lost.
Local diagnostics record the decision without saving conversation content.

## Update or disable

Download the latest setup file and click **Enable notifications** to update.
Open the setup file and click **Disable notifications** to stop future ducks,
then restart Codex/Codux. Dismiss existing ducks with two left clicks.
Keep the setup file, or download it again when needed. Updates are manual.

Settings and local diagnostics are stored under `%LOCALAPPDATA%/Codux/Duck/`.
Existing installations from the former Codux companion are upgraded in place.
Disabling restores the previous notifier and preserves unrelated configuration.
Runtime files and logs are kept after disabling; they can then be removed manually.
No conversation content is uploaded or written to diagnostic logs.

## Build from source

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1 -Check
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/run.ps1
```

See [development](docs/DEVELOPMENT.md) for source installation, packaging, tests,
and diagnostic details. This is an independent project; Codux source is not required.

## License

Source code: [Apache-2.0](LICENSE). Audio: Pixabay Content License; see [NOTICE](NOTICE).
This is not an official OpenAI product.
