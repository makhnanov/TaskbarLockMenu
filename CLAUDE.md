# CLAUDE.md

Guidance for Claude Code when working in this repository.

## What this is

A background Win32 utility that draws its own menu item above the Windows 11 taskbar
context menu. Two C# files, no SDK, no third-party dependencies.

Read [README.md](README.md) first — it documents *why* the code looks the way it does.
Most of the non-obvious decisions were forced by measurements, and the reasoning is
recorded there rather than repeated in comments.

## Build and run

```powershell
./build.ps1                       # compiles TaskbarLockMenu.exe
./TaskbarLockMenu.exe --stop      # stop the running instance before rebuilding
Start-Process ./TaskbarLockMenu.exe -ArgumentList '--log'
```

There is no test suite. Verification is empirical — see below.

`/codepage:65001` is mandatory in the compile command; without it csc reads the source
in the system code page and corrupts every Cyrillic string literal.

`MenuWindow.cs` contains one **invisible character**: `CheckGlyph` holds U+E73E, the
check mark from *Segoe Fluent Icons*. Exact-string edits around that line fail because
the character does not survive being copied out of a file listing. Anchor edits on
neighbouring lines instead.

## Layout

| File | Contents |
|---|---|
| `Program.cs` | P/Invoke declarations, mouse hook, taskbar helpers, menu detection, diagnostic modes |
| `MenuWindow.cs` | the drawn window: geometry, colour sampling, painting, animation |

## Invariants — do not break these

1. **Never swallow the mouse click.** The hook reports coordinates and passes input
   through. Returning non-zero from the hook makes this program responsible for all
   taskbar input; an earlier version did that and it was removed deliberately.
2. **The hook callback must stay trivial.** It runs on its own thread and may only make
   fast calls (`WindowFromPoint`, `GetClassName`) before posting a message. Windows
   silently unhooks a low-level hook whose callback is slow. All UI Automation work,
   painting and animation belong on the main thread.
3. **Never hard-code appearance.** Geometry is derived from the open system menu's UIA
   rectangles and colours are sampled from its pixels. If something looks wrong, fix
   the measurement — do not add a constant.
4. **Keep `WS_EX_NOACTIVATE` and the `MA_NOACTIVATE` reply.** Taking activation makes
   the XAML flyout dismiss itself, so clicking the item would close the system menu
   instead of doing anything.
5. **Show the window before sampling colours.** This ordering is what guarantees a slow
   measurement can never stop the window from appearing.
6. **Never read the screen pixel by pixel.** `GetPixel` on a composited screen DC hung
   the thread outright. Use `BitBlt` plus `GetDIBits`.

## How to verify a change

There are no unit tests; the subject is another process's UI. Use the diagnostic modes
rather than reasoning about what Windows probably does:

```powershell
./TaskbarLockMenu.exe --tree            # taskbar UIA tree with element rectangles
./TaskbarLockMenu.exe --probe 400 1056  # how a screen point is classified
./TaskbarLockMenu.exe --watch 30        # top-level windows as they appear
./TaskbarLockMenu.exe --log             # per-click log to %TEMP%\tblm-log.txt
```

Prefer diagnostics that trigger on the user's own click over anything that synthesises
input: it needs no timing coordination, and synthetic mouse input may be blocked.

The log is the primary debugging tool. A missing line is as informative as a wrong one —
a detected menu with no "своё окно" line afterwards is how the `GetPixel` hang was found.

The taskbar's own UIA tree is unreliable on secondary monitors and while auto-hide is
animating. Do not build logic on it; build on the popup menu instead, which is
consistently readable.

## Verify against the real environment

Taskbar internals change between Windows builds. Element class names, rectangles and
window classes in the README were measured on Windows 11 25H2 build 26200 at 100%
scale. Before trusting any of them on a different build, re-measure with `--tree` and
`--watch`.

## Style

* Comments are in Russian, matching the repository's author. Documentation is bilingual:
  keep `README.md` and `README.ru.md` in sync when changing behaviour.
* Comments explain *why*, especially where a simpler-looking approach was tried and
  failed. Do not add comments that restate what the code says.
* Plain P/Invoke throughout. Do not introduce WinForms, WPF or NuGet packages — being
  buildable with only what ships in Windows is a feature.
