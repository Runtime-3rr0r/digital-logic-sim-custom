# Digital Logic Sim (Custom)

A fork of [Sebastian Lague's Digital Logic Sim](https://github.com/SebLague/Digital-Logic-Sim) (MIT) with extra tools for building big circuits, such as a whole computer (RAM, registers, sequencers, a program counter). Everything from the original game still works, and saves are shared with it. Credit for the simulator itself goes to Sebastian.

This is a hobby build for Windows, made while building a CPU in the game. It is not affiliated with or endorsed by the original author. Take whatever is useful for your own game.

## Download

Grab the zip from the [Releases page](https://github.com/Runtime-3rr0r/digital-logic-sim-custom/releases), unzip, run `Digital-Logic-Sim.exe`. Windows 64-bit. No install needed. Versions follow `0.MINOR.PATCH` while this is a hobby build (new tools bump MINOR, fixes bump PATCH).

The release is a Mono build, not IL2CPP, so `Digital-Logic-Sim_Data\Managed\DLS.dll` opens in ILSpy or dnSpy as readable C#. The full source is here too, so you can make your own version.

## What is added

**Layout and editing**
- **Clean**: tidies a chip's layout and wires. Undoable with Ctrl+Z. Parts can be **anchored** (`anchor` / `unanchor`) so Clean leaves them where they are.
- **Make chip from selection** (`make NAME`): turns the selected parts into a new chip.
- **Save copy / quick save** (`savecopy`, `quicksave`).
- **Copy, cut and paste** (Ctrl+C / X / V) and **duplicate** (Shift+D).
- **Connect tool** (`cn`): wire two sets of pins together in one go, with several matching modes.
- **Pattern rename** (`rename A#`): rename many selected pins at once. Right-click a pin > Rename renames it on that one placed chip only.
- **Sticky notes** on the canvas, stored in the chip's save file (the original game drops them if it re-saves the chip).
- **Drag chips between library collections**, hotbar and folder organizing.
- **Autosave** every 10 s while there are unsaved changes.

**Viewing**
- **Schematic** view of every nested level, with PNG export (also copied to the clipboard).
- **Truth table** for a chip (up to 8 input bits).
- **Trackpad support**: pinch to zoom, two-finger pan, with sensitivity sliders in Preferences. The selection box is Shift+drag, and dragging empty space pans.

**Navigation**
- **Command bar** (press Space): type a command, with aliases and a most-used list. Space still steps the sim when it is paused.
- **Pie menu** (right-click empty canvas, or tap Ctrl): choose a tool by direction.
- **Tools tray**: hover the TOOLS tab at the top left.

**Search sidebar** (`SearchPanel/`): a small Rust + WebView2 window that docks to the game and searches community resources (forum, shared chips, circuit design sites).

**Chip, an optional in-game assistant** (`AssistantUI.cs`, `CommandBar.cs`): a chat window that can run the same commands as the command bar. It is experimental and needs a local bridge that is **not included** in this repo (the game looks for `%USERPROFILE%\dev\dls-assistant\wake.ps1`). Without that folder it simply does nothing. Treat it as an example of how to expose game commands to an external agent. Every layout-changing action has an undo command.

## Where things are

| Feature | Code |
| --- | --- |
| Clean, anchors | `Assets/Scripts/Game/Interaction/ChipCleaner.cs`, `Anchors.cs` |
| Make chip, save copy, library tools | `ChipFromSelection.cs`, `LibraryTools.cs` |
| Tools tray and pie menu | `Assets/Scripts/Graphics/UI/Menus/ToolTray.cs` (keep `Names` and `Enabled` the same length) |
| Command bar (list of commands) | `Assets/Scripts/Graphics/UI/Menus/CommandBar.cs` |
| Truth table, schematic, notes | `TruthTable*.cs`, `ViewAllMenu.cs`, `StickyNotes.cs` |
| Trackpad | `TrackpadInput.cs`, `TouchpadReader.cs` |
| Autosave | `Autosave.cs` |
| Search sidebar | `SearchPanel/` (Rust) and `SearchPanel.cs` (launcher) |

## Building

1. Install Unity **6000.0.46f1** (the version of the original project). It also opens and builds in 6000.7.0f1, though Unity then rewrites some project files.
2. Open the project, or build from the command line:
   ```
   "<UnityEditor>\Unity.exe" -batchmode -quit -projectPath <this folder> -executeMethod CustomBuild.Windows -logFile build.log
   ```
   The output goes to `digital-logic-sim-build` next to the project folder (see `Assets/Editor/CustomBuild.cs`).
3. Optional search sidebar: `cargo build --release` in `SearchPanel/`, then copy `dls-search.exe` into a `SearchPanel` folder next to the built game's exe.

Saves live in `%USERPROFILE%\AppData\LocalLow\SebastianLague\Digital-Logic-Sim\Projects\`. Back them up before trying a custom build on a project you care about.

## Notes for people building something similar

- The simulator is built around **NAND as the only built-in gate**. Everything else is a saved chip.
- Anything that rewrites chip layouts (Clean, make chip) should be one undo step. Hook into `UndoController`.
- The search window finds the game by process id and docks to its window edge; see `SearchPanel/src/main.rs`.
- The code is lightly tested: mostly by playing it. Expect rough edges, especially Clean on chips with buses.

## Credits

- **Sebastian Lague** made Digital Logic Sim and owns the original code and design: https://github.com/SebLague/Digital-Logic-Sim, [his video series](https://www.youtube.com/playlist?list=PLFt_AvWsXl0dPhqVsKt1Ni_46ARyiCGSq), [itch.io](https://sebastian.itch.io/digital-logic-sim).
- Additions in this repo by Runtime-3rr0r.
- Search sidebar uses [wry](https://github.com/tauri-apps/wry) and [tao](https://github.com/tauri-apps/tao) (MIT/Apache-2.0).

## License

MIT, same as the original. The original copyright notice is kept in [LICENSE](LICENSE).
