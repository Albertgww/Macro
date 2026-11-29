<img src="docs/icon.png" alt="Macro icon" width="64">

# Macro

**Record keyboard and mouse macros on Windows and run them from a pop-up at your cursor.**
Hold **Mouse Button 4** in any app, move onto a macro, let go. Free, offline, one file, nothing to install.

<a href="docs/demo.mp4"><img src="docs/demo.gif" alt="Macro demo: pop-up, per-app folders, drawing and typing macros" width="760"></a>

▶ [Watch the full 90-second demo](docs/demo.mp4): recording, the editor, sharing a folder, folding sections, stop all.

## Download

**[⬇ Download MacroPop.exe from the latest release](../../releases/latest)** (Windows 10/11, 64-bit)

1. Open the [latest release](../../releases/latest) and download **MacroPop.exe**.
2. Run it. Windows SmartScreen may warn because the file is not code-signed: click **More info → Run anyway**.
3. Click **INSTALL**. Macro copies itself to `%LOCALAPPDATA%\Programs\MacroPop`, adds a Start menu shortcut
   (and a desktop shortcut if you leave it ticked) and starts. No admin rights and no .NET needed.
   You can delete the downloaded file afterwards.

To update, download the new **MacroPop.exe** and run it: the same window shows **UPDATE**. Your macros and
settings stay. **Run without installing** starts it from where it is instead.

It starts in the tray and turns on *Start with Windows* (turn it off on the General page).

### If your antivirus blocks it

Some antivirus programs (for example Malwarebytes, "MachineLearning/Anomalous") quarantine MacroPop.
This is a guess, not a known virus: the file is new, not code-signed, and reads and sends mouse and keyboard
input like every macro tool. The source code is all in this repository.

1. Open your antivirus and restore MacroPop from its quarantine.
2. Add the folder `%LOCALAPPDATA%\Programs\MacroPop` to its exceptions
   (Malwarebytes: **Settings → Allow List → Add → Allow a file or folder**;
   Windows Security: **Virus & threat protection → Manage settings → Exclusions → Add an exclusion → Folder**).
3. Start MacroPop again.

## What it does

- **Pop-up at the cursor:** hold Mouse Button 4 (or any key you choose), release on a macro to run it.
  A quick tap still works as Back.
- **Record** with `Ctrl+Alt+R`, or build macros step by step: keys, text, clicks, mouse moves, scroll, waits,
  wait for a key or a pixel color.
- **Folders per app:** each folder lists the apps its macros show up in.
- **Share** a macro or a whole folder as a file or as text; the other person imports or pastes it.
- **Loops, speed, hotkeys** per macro. Works in games that lock the cursor.
- **Stop all** at any time: hold the pop-up button for 6 seconds.
- **Your look:** dark or light theme, your own colors and background picture.
- **Safe with your data:** saves as you type, keeps 10 backups, no network at all.

<p>
  <img src="docs/main-window.png" alt="Main window" width="300">
  <img src="docs/editor.png" alt="Editor window" width="300">
</p>

![Pop-up at the cursor](docs/popup.png)

## Offline and private

- **No network.** MacroPop makes no network calls: no telemetry, no analytics, no update checks, no account.
- **No data collected.** Everything stays in `%AppData%\MacroPop\` on your PC as readable JSON.
- No API keys, tokens or credentials anywhere in the code or config.

## Usage

1. Start MacroPop. The sun icon appears in the notification area. Three sample macros are added on first run.
   MacroPop then **starts with Windows**, in the background (tray only, no window). Turn this off on the
   **General** page. The startup entry follows the exe, so start it once again after moving the exe.
   Portable runs (`--data <folder>`) never add a startup entry.
2. In any app, **hold Mouse Button 4**. After 150 ms the pop-up opens at the cursor.
3. Move onto an item and **release** to run it. Release elsewhere to cancel. Press **1–8** to run an item at once,
   **Esc** to close.
4. A **quick tap** of the trigger passes through unchanged, so Mouse 4 still works as "Back" in your browser.

### Recording

- Press **Ctrl+Alt+R** to start recording, do the actions, press **Ctrl+Alt+R** again. The new macro goes into the
  folder of the app that was in front. Or use **{● REC}** on the Macros page (the window minimizes).
- Options on the **Hotkeys** page: ignore mouse movement (off by default, so recordings keep mouse moves),
  absolute or relative coordinates.
- Each macro remembers the screen size it was made on. On a screen of another size, every click, move and pixel
  check is stretched to fit, so shared macros hit the same spots on any resolution. Width and height stretch
  separately, so a game whose layout changes with the aspect ratio (for example 16:9 vs 21:9) can still be off.

### Library and editor

- The **Macros** page is the library, in folders (see below): drag to reorder or move.
- **✎** on a row (or double-click, or Enter) opens the macro in the **editor window**. It has the same size as the
  main window and opens just to its right (to its left when there is no room; centered when opened from the pop-up
  while the main window is hidden). It stays on top of other apps, so you can edit while you look at the app the macro
  is for (except while a macro runs, so it never covers what the macro watches). There is one editor; opening another macro switches it. It closes by itself when the macro is deleted.
- The editor has two tabs: **Steps** (the step list, with the selected step's settings under it) and **Settings**
  (name, icon, folder, hotkey, playback; group and tags under **More**).
- Changes save as you type. **{✓ DONE}** (or `Ctrl+S`) closes the editor. The bottom bar also has test run,
  **⋯** (make a copy, export) and ✕ delete. Rarely needed options sit under **More** in each place.
- **TEXT SIZE** on the General page makes the text bigger; the window keeps its size and the pages scroll.
- Steps: Key (press/down/up), Text, Mouse Click, Mouse Move, Scroll, Wait, Wait for key, Wait for pixel color.
  Insert, reorder (▲ ▼, shown when a step is selected), copy and delete steps. Edit delays and coordinates.
  A step goes into or out of an open IF box one row at a time and jumps over a folded box in one go.
- **Copy steps to another macro:** right-click a step, **Copy to clipboard** (`Ctrl+C`; an IF copies its whole
  box) or **Copy all steps**. In the other macro press **PASTE** (or `Ctrl+V`): the steps go after the selected
  one. A macro copied with **Copy as text** in the library pastes as its steps too.
- **Recording** keeps the time from starting the recording to the first step, and from the last step to stopping,
  as WAIT steps at the start and the end.
- **Add a shortcut:** open it under the step list, click the box and press e.g. `Ctrl+Shift+S`; the matching key
  down/press/up steps are added.
- **Pick position:** click and move steps have a button that reads the cursor position after 3 seconds.
- Keyboard: `Ctrl+N` new macro (opens the editor), `Ctrl+D` duplicate, `Ctrl+F` search, `F5` test run,
  `Enter` edit, `Del` deletes the selected macro or step.
- Per macro: name, icon (emoji, symbol or image file), folder, mode, group, tags, direct hotkey.
- Playback: speed multiplier, loop count, loop until stopped, repeat while the hotkey is held.
- **IF boxes in the step list:** add them from the **IF → DO** row under the add bar: **+ CHECK HERE** or
  **+ KEEP CHECKING**. A new IF watches the spot under the mouse and gets an END IF under it. The box folds (▾)
  and ends at its END IF; boxes can go inside boxes, as deep as you like. When its checks hold it does its own
  DO THIS script, then the steps inside the box, then each THEN IF in turn. "Check here" looks once when the macro
  gets to it (or waits up to a set time); "keep checking" watches in the background while the macro is inside the
  box around it (the whole run at the top level). **Then**: carry on, start the macro again from the top, or stop
  it. **Pause the main macro while doing this** (keep checking; a check-here IF is part of the macro, so it always
  waits). **More options** in a box: put the mouse back, hold, wait between, most times, ignore after start,
  color closeness, check every.
- **DO THIS script:** one step per line, typed, added with **+ ADD**, or recorded with **● REC** (do the clicks and
  keys yourself; they are written as lines). Besides clicks, keys, waits and `run`/`start` a macro, a script can
  `stop` (this macro), `stop Macro name` (another macro), `stop if IF name` (that IF stops checking for the rest of
  the run) and `start if IF name` (it checks again). Only IFs with a NAME can be stopped or started.
- A check is either one pixel's color (◎, hold the mouse over it for 3 seconds) or an area (▭ or **+ ADD AREA**: drag a box over
  the screen, like selecting on the desktop). An area check is true when the area looks the same as when it was
  picked; "same when at least N % matches" sets how strict it is. The editor shows live whether each check holds.
- **Repeat** under each DO THIS: just once, until a picture shows (drag a box), or until another IF's checks hold.
- **+ THEN IF** adds steps in a row: after DO THIS, wait for the next IF's checks, then do its steps, and so on.
  "Give up waiting after" skips a THEN IF that never shows; the ones after it still run.
- Variables from older versions turn into "keep checking" IF boxes at the top of the step list when the config loads.
- **{▶ TEST RUN}** waits 3 seconds, so you can switch to the target window.

### The pop-up

Sections, in order: running macros (**Stop …**), most used in this app's folder, the mode
switcher (if the folder has modes), **+ New macro (record)**, then **More…** (every macro, with a search box).
Picking **+ New macro** starts recording a new macro for the app in front; press the trigger again to stop. It fades out after 3 s without
input, flips sides near screen edges, and flashes a short confirmation when a macro fires.

**Play, edit, re-record or delete.** Every macro row has a name and three chips:

- Release on the **name** (or press `1`–`8`) to **play** it.
- Release on the **✎** chip (or press `E` while hovering a row) to open it in the always-on-top **editor window**.
- Release on the **● REC** chip at the right (or press `Shift+1`–`8`) to **re-record** it. A red badge at the top of
  the screen shows which macro is recording. Do the actions, then press the trigger again (or `Ctrl+Alt+R`) to stop.
  The new recording replaces that macro's steps; name, icon, hotkey and playback options stay. The old version is
  in the `backups` folder.
- Release on the **✕** chip (or press `Del` while hovering a row) to **delete** it. A confirm box asks first;
  Cancel has the focus, so Enter or Esc never deletes. In the main window, every library row has a ✕ button
  (and `Del` deletes the selected macro), with the same confirm box. The editor window has a delete button too.
- After a re-record the macro shows **UPDATED** in the pop-up and the library until you play it, and the editor shows
  when it was re-recorded.

**Games that lock the mouse cursor.** Many games hide the cursor and hold it in place, so it can't reach the pop-up.
MacroPop notices this (the cursor is hidden or clipped, or the mouse moves while the cursor stays put) and the pop-up
shows its **own pointer** that moves with your mouse; hover and release use that pointer. The movement comes from the
documented Raw Input API, read only while the pop-up is open; MacroPop does not block or change the game's input, so
the game may still see the mouse move. Set the pointer speed on the **Pop-up** page.

### Folders (which apps a macro shows up in)

Only apps with a **taskbar button** count as the app you are in. A tray icon's menu, the taskbar or the desktop in
front count as no app, so the macros outside any folder are used. The macros outside folders can't be renamed or given
apps of their own.

The library is sorted into **folders**. Each folder lists the apps it opens in; hold the trigger while one of those
apps is in front and the pop-up shows that folder's macros. Macros **not in a folder** are listed under the folders,
below a thin "NOT IN A FOLDER" line; they show in every app that has no folder of its own. (In `config.json` folders
are stored as `profiles`; macros outside folders belong to the `global` profile.)

- **{+ FOLDER}** makes a folder and opens its settings. Under **Running apps**, click **+ ADD** next to an app
  (or double-click it). A new folder takes the name of the first app you add. For an app that isn't running, type
  its program name (`notepad`, `chrome.exe`). **← BACK** (or Esc) returns to the library; changes are already saved.
- **⚙** on a folder row opens the same window: name, apps, an optional window-title filter, pop-up on/off
  for those apps, modes, export and delete.
- **✕** on a folder row (shown on hover) deletes the folder after a confirm box. **Only the folder goes**: its macros
  stay, outside any folder.
- **+** on a folder row makes a new macro in that folder. **{+ NEW}** and **{● REC}** use the selected folder.
- Drag a macro onto another folder (or onto a macro in it) to move it there; drag it onto the "NOT IN A FOLDER" line
  to take it out of its folder. ▸ / ▾ opens and closes a folder.
- Row buttons are colored: green ✎ edit and + new, yellow-green ⚙ settings, red ✕ delete.
- With a folder row selected, `Enter` opens its settings and `Del` deletes it.
- Modes (e.g. `Building, Farming`) filter which macros show. Switch from the pop-up or with the folder's mode hotkey.

### Colors

The **General** page has a **Colors** card with the 7 colors that change the look most: accent, text, gray text,
delete / rec (red), background, cards and the pop-up. Everything else follows the theme.

- Click a swatch for the Windows color picker, or type `#RRGGBB` (`#RGB` works too). Every window and the pop-up
  change at once.
- **↺** puts one color back to the theme's; **{RESET ALL}** puts them all back.
- Custom colors sit on top of the chosen theme (dark or light) and are saved in `config.json` under
  `settings.general.colors`.

### Background picture

**General → Background → {CHOOSE PICTURE}** puts a picture behind every window instead of the grid lines.
It is fitted like a Stream Deck key image: it always fills the whole window, never stretched and with no empty bars;
the edges that don't fit are cropped. **SIZE** (100–400 %) makes the picture bigger and **LEFT ↔ RIGHT** / **TOP ↕ BOTTOM** pick which part shows;
**RESET** goes back to filling the window, centered. **DIM** lays the background color over it so text stays readable.
The picture is copied to `%AppData%\MacroPop\backgrounds\`; **{REMOVE}** brings the grid back.

### Import / export

Share a macro or a whole folder with **⋯** on its row in the library: **Share: save as a file** writes a
`.macropop.json` file, **Share: copy as text** copies the same thing to paste in a chat. A folder brings all of its
macros. The receiver uses **IMPORT ▾** → **From a file** (or drops the file on the window) or **From copied text**.
A shared folder arrives as a new folder. Import never overwrites; everything gets new ids.
See `samples/sample-profile.macropop.json`. In hand-written JSON, put `"type"` first in each step object.

## Default hotkeys

| Action | Default |
| --- | --- |
| Pop-up trigger (hold) | Mouse Button 4 (`XButton1`) |
| Stop all macros, release all keys | Hold the pop-up trigger for 6 seconds (or **STOP ALL**) |
| Pass-through: pause/resume all hooks | `Ctrl+Alt+P` |
| Record start/stop | `Ctrl+Alt+R` |
| Run pop-up item | `1`–`8` while the pop-up is open |
| Edit / delete the hovered pop-up item | `E` / `Del` |
| Close pop-up | `Esc` |

The pop-up button is set on the **Pop-up** page, the others on the **Hotkeys** page. MacroPop warns when you choose a common shortcut
(Ctrl+C, Alt+Tab, Win+…).

## Safety

- **STOP ALL** (bottom of the window) stops every macro and releases every key or button a macro holds.
- **Hold the pop-up button for 6 seconds** to do the same: every macro stops and held keys are released. Letting go
  afterwards does nothing.
- The tray icon turns **red** while a macro runs or while recording, grey while hooks are paused.
- On exit or crash MacroPop releases all held keys and buttons. Errors are written to `%AppData%\MacroPop\error.log`.
- MacroPop uses only standard, documented Windows input APIs (`WH_KEYBOARD_LL`, `WH_MOUSE_LL`, `SendInput`, and
  Raw Input to read mouse movement while the pop-up is open).
  It does not hide simulated input, spoof devices or bypass anti-cheat.

> **Games:** many online games forbid macros or automated input. Check each game's rules before using MacroPop
> with it. You are responsible for how you use it.

## Data files

`%AppData%\MacroPop\` (or any folder with `MacroPop.exe --data <folder>`, for a portable setup)

- `config.json`: settings, folders (`profiles`) and macros.
- `backups\`: the previous config before each change (last 10 kept). If `config.json` is ever missing or broken,
  the newest backup is loaded instead, so macros and settings are never lost.

Every change saves on its own a moment after you make it, and again when the app exits or Windows shuts down.
- `icons\`: image icons picked in the editor (stored by file name, so configs stay portable).

## Known limitations

- **Exclusive fullscreen** games may hide the pop-up. Use borderless-windowed mode.
- Windows does not let a normal app send input to apps **running as administrator**. Run MacroPop as admin too if needed.
- "More…" opens a normal window to accept typing; Windows can refuse to bring it to the front, it then flashes in the taskbar.
- Text steps type one character at a time (about 12–15 ms each) using your keyboard layout's real keys;
  characters the layout can't make with at most Shift (AltGr symbols, emoji) are sent as Unicode, which a few apps handle poorly.
- Timing uses the normal Windows timer (about 15 ms resolution). Very short waits are not exact.
- Wait for pixel reads the screen with GDI; some hardware-accelerated or protected windows return black.
- Repeat-while-held needs a direct hotkey; macros started from the pop-up run their loop count.
- Mouse moves use absolute virtual-desktop coordinates; mixed-DPI multi-monitor setups may be off by a few pixels.

## Project layout

```
src/
  MacroPop.Core      models, playback engine, trigger state machine, recorder, menu builder (no Windows deps)
  MacroPop.Storage   JSON config, backups, import/export
  MacroPop.Input     low-level hooks, SendInput wrapper, foreground window info
  MacroPop.Overlay   pop-up, flash toast, "More…" window, pixel font + themes
  MacroPop.App       WPF main window (MVVM), tray icon, controller that wires everything
tests/
  MacroPop.Tests     xUnit: macro model, JSON, tap-vs-hold trigger logic, recorder, menu, playback
samples/             example profile with 3 macros
```

Threads: the hook thread only decides whether to swallow an event and queues it; a worker thread runs the trigger
state machine and recorder; macros play on their own background threads with cancellation tokens; all config edits
happen on the UI thread.

## Build

Requirements: Windows 10/11, [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet build MacroPop.sln -c Release
dotnet test
dotnet run --project src/MacroPop.App
```

Self-contained single-file build:

```powershell
dotnet publish src/MacroPop.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## License

MIT. See [LICENSE](LICENSE).
