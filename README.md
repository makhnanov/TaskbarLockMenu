# TaskbarLockMenu

Adds a custom item above the Windows 11 taskbar context menu.

[Русская версия](README.ru.md)

Windows 11 removed the taskbar context menu. Only *Task Manager* and *Taskbar settings*
remain, and they are drawn in XAML where no extension point exists — no registry switch,
no group policy and no shell extension can add an entry to it.

TaskbarLockMenu does not try to modify that menu. It leaves it completely alone, waits
for it to open, then draws its own small window right above it, styled to match:

```
   ┌──────────────────────────┐
   │  ✓   Hide taskbar        │   ← this program
   └──────────────────────────┘
              8 px gap
   ┌──────────────────────────┐
   │      Task Manager        │   ← the real Windows menu, untouched
   │      Taskbar settings    │
   └──────────────────────────┘
   ══════════════════════════════  taskbar
```

The item toggles **auto-hide taskbar**, which normally takes three clicks through
Settings. Clicking it applies immediately.

## Requirements

* Windows 11 (developed and measured against 25H2, build 26200)
* Nothing to install — it builds with the C# compiler that ships with the .NET
  Framework 4 runtime present in every Windows installation

## Build

No SDK required:

```powershell
./build.ps1
```

Or directly:

```powershell
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
& $csc /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ `
  /out:TaskbarLockMenu.exe `
  /r:"$wpf\UIAutomationClient.dll" /r:"$wpf\UIAutomationTypes.dll" /r:"$wpf\WindowsBase.dll" `
  Program.cs MenuWindow.cs
```

`/codepage:65001` is required. Without it csc reads the source in the system code page
and mangles every non-ASCII string literal.

## Usage

Run `TaskbarLockMenu.exe`. It registers itself for autostart on first run and sits in
the background using about 18 MB. Right-click empty space on the taskbar.

| Flag | Purpose |
|---|---|
| *(none)* | normal background mode |
| `--stop` | terminate the running instance |
| `--log` | write a diagnostic log to `%TEMP%\tblm-log.txt` |
| `--autohide [on\|off]` | show or toggle taskbar auto-hide |
| `--tree` | dump the taskbar UIA tree to `%TEMP%\tblm-tree.txt` |
| `--watch [seconds]` | log top-level windows as they appear |
| `--probe X Y [X Y ...]` | report how screen points are classified |

The diagnostic modes exist because Windows updates change taskbar internals. When
something breaks, they show what the taskbar looks like *now* instead of leaving you
to guess.

## How it works

Three design rules, each chosen because the obvious alternative was measured and
found wrong.

### The click is never intercepted

An earlier version swallowed the right-click with a low-level mouse hook and rebuilt
the whole menu itself. That works, but it makes the program responsible for every
taskbar interaction — jump lists, tray icons, the clock — and any mistake breaks
input the user depends on.

Now the hook only *reports* the click coordinates and passes it through untouched.
Windows opens its own menu normally. If this program dies, nothing about the taskbar
changes.

### The menu is identified by its content, not by hit-testing

The natural approach — check whether the click landed on empty taskbar space — does
not survive contact with Windows 11:

* **`WindowFromPoint` is useless here.** Taskbar content lives in a XAML bridge
  (`Windows.UI.Composition.DesktopWindowContentBridge`) that is transparent to window
  hit-testing. The call returns `Shell_TrayWnd`, `MSTaskSwWClass` or `TrayNotifyWnd` —
  legacy compatibility windows whose bounds do not match what is drawn.
* **`AutomationElement.FromPoint` is useless too.** Measured across the whole taskbar
  width: it returns `Shell_TrayWnd` for *every* point, including the clock and app
  buttons.
* Comparing the point against button rectangles from the UIA tree does work — but only
  on the primary taskbar. On a secondary monitor the tree is usually not ready at click
  time (measured: six failures out of seven).

So the program does not inspect the taskbar at all. It waits for the popup to appear
and inspects **that**. A taskbar context menu is a `Xaml_WindowedPopupClass` window
owned by `explorer` containing a `MenuFlyout` with exactly two items whose edge is
flush against the taskbar. Jump lists are a different window class entirely; the Win+X
menu has fifteen items and does not sit flush. Neither test depends on UI language.

### Geometry and colour are copied from the system menu

Nothing about the appearance is hard-coded.

* **Geometry** comes from the open menu's own UIA rectangles — the `MenuFlyout`, its
  first item, and that item's text. Width, item height, padding and text offset are
  derived from them, so the window matches at any display scale.
  The *window* rectangle is not usable for this: it includes padding for the drop
  shadow, so the menu is visually smaller than its window.
* **Colour** is sampled from the pixels of the system menu each time it opens: the
  background is the most frequent colour across its first item, the text colour is the
  one furthest from it in luminance that occurs often enough to be letter strokes
  rather than antialiasing. The item therefore cannot end up brighter or dimmer than
  its neighbours, and it follows theme changes, accent colour and whatever shows
  through the menu's translucent background without any code change.

Rounded corners and border colour come from DWM, the same way system flyouts get them.

### Not stealing activation

The window uses `WS_EX_NOACTIVATE` and answers `MA_NOACTIVATE` to `WM_MOUSEACTIVATE`.
Without this the XAML flyout would consider itself dismissed the moment our window was
clicked, and the click would close the system menu instead of toggling the setting.

## Architecture

Two files, no WinForms or WPF — plain P/Invoke, with `UIAutomationClient` referenced
only to read the menu's structure.

Two threads, and the split is not optional:

* **Hook thread** — nothing but `WH_MOUSE_LL` and a bare message loop. A low-level
  hook callback must return within milliseconds or Windows silently unhooks it, so it
  only does fast `WindowFromPoint`/`GetClassName` calls and posts the coordinates on.
* **Main thread** — window, UI Automation queries, painting and animation, i.e. all
  the slow work.

## Gotchas found the hard way

Each of these was a real bug, found by measurement. If you change this code, do not
reintroduce them.

1. **Never read the screen with `GetPixel` in a loop.** On a composited screen DC each
   call forces a read back from video memory. Sampling one menu item that way — about
   six thousand pixels — hung the thread indefinitely. Use one `BitBlt` into a memory
   bitmap and read the bits with `GetDIBits`.
2. **Show the window before sampling colours, not after.** Ordering alone guarantees a
   slow measurement can never prevent the window from appearing.
3. **An empty UIA button list means the tree is not ready, not that the taskbar is
   empty.** There is always at least a clock. Trusting the zero made every point count
   as empty space.
4. **Do not decide which way a menu opens from the cursor position inside the taskbar.**
   A click exactly in the middle ties the comparison and sends the menu off-screen.
   Use the taskbar's position on *its own monitor*.
5. **The popup window rectangle includes shadow padding.** Anchor to the `MenuFlyout`
   UIA rectangle instead.

## Uninstall

```powershell
./TaskbarLockMenu.exe --stop
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name TaskbarLockMenu
Remove-Item 'HKCU:\Software\TaskbarLockMenu' -Recurse
```

Settings are stored in `HKCU\Software\TaskbarLockMenu`; auto-hide itself is a Windows
setting and is left as you set it.

## Licence

MIT — see [LICENSE](LICENSE).
