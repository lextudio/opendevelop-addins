# Stride Game Studio add-in

The add-in opens a Stride game in OpenDevelop: the project tree with its assets, the scene and prefab editors, a startable
"<Game>.Desktop" project, and running and debugging the game. It uses Stride's own editor code, built from `externals/stride`.

This describes the add-in on Stride 4.5.12-beta (2026-12-24). The work on Stride 4.4, with the overlay window and the
measurements that led to it, is in this file's history before that date.

## The Stride sources

`externals/stride` is `lextudio/stride`, branch `opendevelop-4.5`: Stride's tag `releases/4.5.12-beta` and two commits of ours.
The branch before it, `librewpf-port` (38 commits on Stride 4.4), stays as it was.

Our two commits, each a seam that changes nothing for other programs and could be offered to Stride:

- `VSProjectHelper.BuildRunner`. Stride restores and builds a game with the MSBuild of its own process. In the IDE that is the IDE's
  MSBuild, which evaluates projects but cannot run the tasks of the .NET SDK. `StrideBuildRunner` runs `dotnet` instead, with the
  SDK chosen in Options.
- `PlatformFolders.WritableDirectoryDataName`. Stride creates its cache, local, roaming and data folders beside the program. An
  installed IDE must not write there: the folder can be read-only or signed. They are in `Stride` in the IDE's configuration folder.

To move to the next Stride release, previews included:

1. Read its release notes and its licence and notice files.
2. Make a new local branch from its tag and cherry-pick our commits. Keep the old branch, and do not rewrite one that is pushed.
3. Compare the version of `Microsoft.CodeAnalysis.*` in OpenDevelop with the one in the add-in's project.
4. Build with the options in `addins.txt`, pack, and run the tests below one at a time.
5. Correct this file and Stride's row in OpenDevelop's `doc/technotes/upstreams.md`.

### What became of the 38 commits

| Commits | Now |
|---|---|
| 20 that changed only the add-in, its tests or its workflow | Dropped: those files live in this repository |
| `c0f67fd76`, `6d551b76d`, `ffc77ee3f`, `f5edcb8ef`, `670a10dbd`: the scene controller without Windows Forms | Dropped: 4.5 separates its controllers from the user interface (`Stride.Assets.Editor`) |
| `891f5d731`, `ad38cf27c`, `1655bb384`, `0b9743d40`: the overlay window on macOS | Dropped: the game has no window any more, see "The scene" |
| `93ad351f2`: restore through the `dotnet` command | Replaced by `BuildRunner` |
| `feb97af5f`, `3c028e059`, `6a755f131`, `b68006320`, `45e3d9966`, `a4dff3649`, `186485656`, `c4e6a81ed`, `ecc43fd1b` | Dropped: each checked against 4.5, which does not need it |

## The scene

Stride 4.5 runs the game of an editor on a thread of its own and asks the host for an `IEditorGameViewport`.
`WpfGameViewport` is ours. The game has no window: it draws into a texture, which is copied back through three staging textures
without waiting for the graphics card, and `GameSurface` shows the picture as an ordinary WPF element. So menus and tool windows
lie over the scene as over any other control, and the code is the same on every system.

- The game draws at the size of the element in device pixels and at most 60 times a second, and not faster than the IDE shows.
- It rests while its document is hidden, and ends when the document is closed.
- `GameInputQueue` carries mouse and keyboard events from WPF to the game's thread. A click shorter than a frame still counts.

Measured on an M1 Pro with the scene of FirstPersonShooter at 3024x1964: 90 to 100 pictures a second, 2.4 ms for one copy, steady
memory over two minutes.

`StrideEditorHost` opens the one Stride session of the process. It registers Stride's two editor plugins itself, because Game
Studio's start-up code, which normally does that, does not run here. Without them a scene opens with a view model that never
starts a game.

## Games of an older Stride

Stride loads a game only at its own version. For an older one it asks, and `AddinDialogService` shows that question with the
IDE's message service. Closing a question takes its cancel button, or the last button when none is marked, which in Stride's
dialogs is the one that changes nothing.

- Without an "Upgrade" no file of the game changes. The project tree, code, build and run do not need Stride's session and go on
  working. A scene of the game then shows why it cannot be opened, with a button that asks again; the package file asks each time it
  is opened.
- With it, Stride first copies each file it changes to a backup folder, then upgrades the game to 4.5.12-beta. Stride writes an
  `upgrade-report.md` when something is left to do by hand, and the IDE opens it. Stride saves the upgraded game under a progress window; `AddinDialogService` shows none, and only
  tells of a save that failed.

The version it writes is the one our assemblies name themselves by, and it has to be a version on nuget.org, or the game cannot be
restored. `-p:StridePackageBuild=true` gives exactly that version; a build for distribution without it stops with an error.
The upgrade uses internals of Roslyn, so `Microsoft.CodeAnalysis.Workspaces.MSBuild` has to be of the version the IDE ships.

## The package

One `.odaddin` for all systems: AnyCPU assemblies, Vulkan, and the natives under `runtimes/<rid>/native`. `addins.txt` holds the
build options. `StrideAddInCheckNatives` stops the packing when a native that a scene needs is missing.

- Stride has no natives for Linux on ARM64, so scenes cannot be shown there.
- `Stride-LICENSE.md` and `Stride-THIRD-PARTY-NOTICES.md` go into the package. Among what they list is ffmpeg (GPL 3), which
  Stride starts as a program of its own to convert sound and video, and Gettext.NET (LGPL 2.1).

## Tests

`tests/` drives an installed OpenDevelop (`OD_IT_IDE_DLL`) with a built add-in (`STRIDE_ADDIN_DIR`). Every test works on a copy
of a game in the temporary folder. Run one test at a time.

- They run on .NET 10, as the games do, and have the IDE build and run the game with that SDK, chosen as in Options. The journeys that
  start a game need an OpenDevelop newer than 6.0.0-rc9 when .NET 10 is not installed for the whole machine: that one starts a program
  with the .NET of the machine only.
- macOS names its temporary folder through a link. A build that sees one project under both names does not find its packages, so
  the tests use the real path.

Checked on macOS (ARM64) only. Windows and Linux have not been tried with this version.
