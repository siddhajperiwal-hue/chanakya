# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Clap Wake is a Windows tray app (C#, .NET Framework 4, WinForms) controlled by claps and by voice commands that start with "Chanakya". This folder is both the install location and the source: the running app is `ClapWake.exe`, the code is in `src\`. `engine\`, the built exe and logs are not in git, so a fresh clone needs `engine\` before voice works.

## Git

The remote is `https://github.com/siddhajperiwal-hue/chanakya.git`, branch `main`. Commit normally, but **push only when the user says "push" after the commit**. One push request covers the commits that exist at that point, not later ones. Never commit the PIN, `pin.dat` or logs.

## Build, install, test

Built with the `csc.exe` that ships with Windows, so **only C# 5 syntax works** (no `?.`, `$""`, `nameof`, expression-bodied members, `out var`). New source files and references must be added to the command line in `src\build.ps1`.

```powershell
# Build to a temporary file (with no argument it writes over ClapWake.exe, which fails while the app is running)
powershell -NoProfile -ExecutionPolicy Bypass -File src\build.ps1 C:\path\to\new.exe

# Clap detector tests. Optional arguments: 16 kHz mono WAV files that must not trigger it
$f="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$f\csc.exe" /nologo /out:$env:TEMP\claptest.exe src\Test.cs src\Detector.cs; & "$env:TEMP\claptest.exe"
```

The exit code is the number of failures. There is no single-test switch; `Test.cs` is one `Main` with a list of `Check(...)` calls.

To install: build to a temporary file, stop the `ClapWake` process, then copy over `ClapWake.exe`. The file stays locked for a moment after the process exits, so retry the copy and compare hashes. A failed copy otherwise silently restarts the old version.

`csc` does not fail the script on error, so check that the output file exists. Voice, matching and take-control have no permanent tests: compile a small console harness against the relevant files (`Voice.Dir` must point to `engine\`; `Matcher.Match` and `Control.Clean` are pure functions and easy to check with text).

## Architecture

Audio flow, all on one mic stream opened by `Listener` in `ClapWake.cs` (the device whose name contains "Karnage", 16 kHz mono):

```
Listener -> Detector (claps)  -> App.Claps  -> light sleep / wake
         -> Voice -> Segmenter (cuts phrases) -> speech model -> Matcher -> App.Command -> Commands.Run
                                                              -> Control.Text (only during "take control")
```

- **`App` in `ClapWake.cs`** owns all state: display on/off (from a power notification), locked, tray menu, settings in `HKCU\Software\ClapWake`. `UpdateMic()` decides whether the mic runs and how many claps are wanted: 2 when the screen is off, 3 when it is on.
- **`ClapGate`** holds a triple clap until the voice side has finished the current phrase, and drops it if that was speech: the hard consonants in "Chanakya take control" look like three claps. Speech peaks near 0.10 on this mic, real claps from about 0.13.
- **"Light sleep"** is only the display turned off with media paused. Real S3 sleep stops the mic, so nothing can wake from it by sound. `paused` remembers which media sessions to resume.
- **`Voice`** calls `engine\transcribe.dll` (transcribe.cpp **0.4.0**, copied from the Handy app) with a Qwen3-ASR model on the CPU. `engine\model.gguf` is a hard link to Handy's copy in the Hugging Face cache. The model is loaded when speech starts and freed after 10 quiet seconds; loading during speech hides the delay. The run-options struct is filled by the DLL's own init function and only the language pointer (offset 32) and the vocabulary list (offsets 72 and 80) are set by hand, so re-check those offsets against the matching header if the DLL is replaced.
- **`Segmenter`** must never drop long sound: music merges phrases together, and discarding them was the main cause of missed commands. It ends a phrase when the level falls well below that phrase's own peak, and splits at the quietest point after 5 seconds. The model is primed with the single word "Chanakya"; priming it with the command list made it invent commands.
- **Background filter (dictation only)**: the loudness of the "take control" phrase is the reference for the user's voice. `Segmenter.Gate` ignores sound under 25% of it and `Voice` drops phrases under 40%, except short control words ("go", "stop"...) and anything with the wake word. While media plays both limits are stricter (`Voice.Music`); take control must not pause the user's music. The log notes what was ignored and how loud it was, never the words.
- **`Matcher`** exists because the model writes this user's "Chanakya ..." in English or Devanagari, with varying spelling. It converts both to a rough phonetic form, requires the wake word at the start, and then the whole rest of the phrase must match one command. To add a command: add an id with spoken variants (including how it sounds in transliterated Hindi) to `Cmds`, then handle the id in `App.Command` (UI or app state) or `Commands.Run` (everything else). Words of four letters or fewer in phonetic form must match exactly.
- **Commands with free text** ("play <song>", "open <app>", "close <app>") come from `Matcher.Open` and travel as ids like `play:Believer`. `Voice` hears the phrase a second time in English for better names. `Spotify.cs` opens Spotify's own search and presses a play button through UI Automation (no API key; it relies on the English names "Search results" and "Play ..."). `Apps.cs` opens Start menu apps (the `shell:AppsFolder` list) by closest-sounding name, and for closing it matches open windows by sound and posts WM_CLOSE, never killing a process. No Claude involved.
- If "Chanakya" is followed by a pause, the phrase that starts within 2.5 seconds is treated as belonging to it (`named0` in `Voice`).
- **`App.Command`** has a short list of ids allowed while the PC is locked; extend it deliberately.
- **`Control`** ("take control") runs `claude` in a small always-on-top Windows Terminal at the bottom left, titled "Chanakya assistant", shown without taking focus, and talks to it by attaching to its console: keys via `WriteConsoleInput`, replies by reading the screen buffer. It finds its own session by the `Mark` text in the process command line, so changing the launch flags means changing `Mark`. Dictation is transcribed as English; "go" submits, "clear" or "cancel" empties the input box ("Chanakya clear all" is the separate command that minimises windows), "mute" ignores everything except "unmute" and wake-word commands, "stop" interrupts Claude (Esc) and keeps the conversation, "close" ends it and closes the window. A timeout or locking the PC only stops listening, and the next "take control" rejoins the open session; there is never more than one. While media is playing, a request must start with the wake word so that lyrics are not typed. Voice never answers Claude's numbered menus.
- Take control conversations are deliberately not saved: `Launch` sets `CLAUDE_CODE_SKIP_PROMPT_HISTORY` for that one process, so they never appear in `/resume`. "Chanakya claude" sessions are saved as usual.
- **`take-control-prompt.txt`** is appended to Claude's system prompt. It is passed on a command line, so quotes, semicolons and backslashes are replaced.

### Unlock helper (`src\unlock`)

Normal apps cannot type on the Windows lock screen, so "Chanakya unlock" starts the scheduled task `ClapWakeUnlock`, which runs `C:\Program Files\ClapWakeUnlock\unlock.exe` as SYSTEM. It restarts itself on the `Winlogon` desktop, types the PIN once, and pauses for 30 minutes after two failures. The PIN is in `pin.dat` there, encrypted and readable only with admin rights. Keep these properties: it must check that the PC is locked and that the input desktop is `Winlogon` before typing, and the program folder must stay writable by admins only. It is built separately (reference `System.Security.dll`) and installed by `install.ps1` with an admin prompt.

## Debugging

- `clapwake.log` records claps with loudness, near misses with the last 3 seconds of levels, voice command ids with scores, and what followed the wake word when no command matched. Recognised speech without the wake word and dictated text are deliberately not logged.
- `C:\Program Files\ClapWakeUnlock\log.txt` covers the unlock helper.
- A second `ClapWake.exe` only signals the running one: `--sleep` starts light sleep, `--screen-off` does it without pausing media. Setting the named event `Local\ClapWake.Wake` simulates the wake claps.
- When testing on live room sound, the user's own voice or music gets into the recording and can look like false triggers.
- Processes started from a Claude Code session inherit `CLAUDE*` variables; `Main` removes them so that terminals opened by voice start clean. Test harnesses that launch `claude` need the same.
