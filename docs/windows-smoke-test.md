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
behaviour is Windows-only.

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
- [ ] Start with `notepad.exe`, then reload the page (Re-check database): the
      status line reports a non-zero count of replaced movements.
- [ ] **Stop transformation** returns the status to `Not running` and the
      pointer speed to normal.
- [ ] **Disable experimental mode** while a session is running stops it in the
      same click, and the status shows `Not running`.

## 5. Failure paths

- [ ] Set both gains to `1.0`: an error is shown and no session starts.
- [ ] Delete `uam-experimental.json`, reopen Settings, and start: the error says
      Experimental Mode must be enabled.
- [ ] On a non-Windows machine, the same page shows the "Windows only" detail
      and no session can start.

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
