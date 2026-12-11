# Windows smoke test: input transformation

A short manual checklist for the one part of UAM that cannot be covered by the
test suite: the Windows low-level mouse hook. Run it on a Windows machine, in a
normal user session (not elevated, not a service).

Use a harmless application as the boundary — `notepad.exe` is the default
example. Do not start with a competitive game.

## 0. Build

```powershell
dotnet build UAM.slnx
```

Expect 0 warnings and 0 errors. `UAM.Input.Windows` is plain `net10.0` with no
Windows-specific targeting, so the same build works everywhere; only the
behaviour in this checklist is Windows-specific.

## 1. Gates refuse before anything is hooked

```powershell
dotnet run --project src/UAM.Cli -- transform --boundary notepad.exe --x-gain 1.2
```

- [ ] With no `uam-experimental.json` beside the database: prints
      `Decision: TransformationRequiresExplicitActivation`, exits `2`, and the
      pointer behaves normally.
- [ ] With Experimental Mode enabled in the app (Settings): prints
      `Adapter: windows (available)`, `Decision: Allowed`.
- [ ] `--boundary` omitted: usage error, exit `1`.
- [ ] No gains other than 1.0: usage error, exit `1`.
- [ ] `--boundary UAM.Desktop.exe` (also `UAM.Cli.exe`, and a path form such as
      `C:\tools\UAM.Desktop.exe`, in any case): prints `error: the transformation
      boundary may not name UAM's own process.`, exits `1`, and nothing is
      hooked. The same is true on the Settings page.
- [ ] Start a calibration session (or any Lab block) in the app, then run the
      same command: it prints `error: A study session (…) is running, so input
      transformation cannot be started.` and exits `2`. The pointer is
      untouched. Abort the session and rerun: it starts.

## 2. Hook installs and the boundary matches

```powershell
dotnet run --project src/UAM.Cli -- transform --boundary notepad.exe --x-gain 1.5 --seconds 30
```

- [ ] The command prints `Transforming 'notepad.exe'` and does not throw
      `SetWindowsHookEx failed`.
- [ ] With Notepad focused, moving the mouse right is noticeably faster than
      outside it; the pointer still moves in the direction you move the mouse.
- [ ] With another window focused (Explorer, a browser), movement is unchanged.
      That is the boundary working, not a bug.
- [ ] Moving between applications immediately before entering Notepad produces
      no jump: the physical position is re-baselined outside the boundary.
- [ ] `--y-gain 1.0 --x-gain 1.5` changes only horizontal movement.

## 3. Stop and unhook cleanly

- [ ] After `--seconds` elapses, the command prints the transformed and
      passed-through counts and exits `0`.
- [ ] With no `--seconds`, Ctrl+C stops within a second and prints the counts.
- [ ] Immediately after stopping, the pointer speed is back to normal in
      Notepad. If it is not, the hook is still installed — close the process and
      re-check.
- [ ] Run the same command twice in a row. Both sessions start; the second must
      not inherit the first one's state (the counts start at zero).

## 4. The in-app start and stop

Settings → **Input transformation**:

- [ ] The adapter line reads `A low-level mouse hook can scale movement …` and
      the requirement text is visible.
- [ ] Start is disabled until a boundary is typed.
- [ ] Gains that are not numeric, or outside `0.1`–`10`, report an error and
      start nothing.
- [ ] Start with `notepad.exe`. With Notepad focused, move the mouse: the
      `… movements replaced, … passed through` line rises **while the page
      stays open** (it re-reads about every second; no reload is needed).
- [ ] Type `UAM.Desktop.exe` as the boundary and start: the error says the
      boundary may not name UAM's own process, and nothing starts.
- [ ] Start a study session or Lab block, come back to Settings: Start is
      disabled, the card names the running session beside it, and the study
      checklist row **No input transformation running** reads Missing. Invoking
      the command anyway reports the running session by id and starts nothing.
- [ ] Abort the block with Settings still open: the reason clears on its own
      within a second and Start becomes available again.
- [ ] Stop the transformation (or abort the block) and confirm the other side
      starts immediately: the block is refused only while the hook is live.
- [ ] **Stop transformation** returns the status to `Not running` and the
      pointer speed to normal.
- [ ] **Disable experimental mode** while a session is running stops it in the
      same click, and the status shows `Not running`.

## 5. Failure paths

- [ ] Set both gains to `1.0`: an error is shown and no session starts.
- [ ] Delete `uam-experimental.json`, reopen Settings, and start: the error says
      Experimental Mode must be enabled.
- [ ] On macOS, the same page reports that transformation is implemented for
      Windows and Linux only, and no session can start. On Linux, the card
      reports the evdev/uinput status instead of the Windows hook detail.
- [ ] `exclude-session <id> --reason input-transformation-active` is accepted;
      any text outside the enumerated reasons is still refused with the allowed
      list.

## The lease file

Both starts share one file beside the database, `uam-input-activity.json`. It
records which activity owns the host (`StudySession` or `InputTransformation`),
the owning session id or boundary, and the owning process. It is opened
exclusively for each change, so the CLI and the app cannot both take it.

- A record whose process is gone (crash, kill, closed terminal) is stale and is
  reclaimed by the next start; it must not block the machine.
- The transformation counter in the file is kept across releases. A session
  that began with a lower count and ends with a higher one is tagged
  `input-transformation-active`, which History shows as Excluded.
- Deleting the file stops nothing that is already running; it only removes the
  record both sides use to refuse each other. Do not use it as a way to run a
  transformation during a study session.

## What this does not cover

- Games that read raw device input (Raw Input, DirectInput) are **not**
  transformed: the hook moves the cursor, and such a game never reads it. UAM
  ships no virtual HID driver.
- Anti-cheat may detect injected movement. Use an offline or single-player
  application, and check its terms first.
- Gains are approximate: the application's own pointer acceleration applies to
  the injected movement.
- High-polling-rate mice (1000 Hz+) are not measured by this checklist. If
  movement feels jittery, lower the polling rate and retest, then record what
  you saw.
