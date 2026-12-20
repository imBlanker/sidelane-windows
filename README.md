# sidelane-windows

**Windows desktop host for [Sidelane](https://github.com/imBlanker/sidelane): let an AI agent drive WeChat mini-programs, Electron and Win32 apps in the background. It never takes your keyboard focus and never moves your mouse.**

[中文说明](README.zh-CN.md)

Sidelane's core (MCP server, browser layer, policies, Linux host) is platform-neutral and open. This package holds the Windows-only part, which depends on Microsoft's MSAA/oleacc and the .NET Framework C# compiler that ships with Windows. That is why it lives in its own repository.

## Why MSAA (measured, not assumed)

`native/win/lab/FocusLab.cs` runs a Chromium window on an **invisible desktop** and tries every background-input channel twice, checking whether the window gets activated. Your desktop is never touched; the lab verifies that.

| Channel | Works | Activates the window |
| --- | --- | --- |
| MSAA `accDoDefaultAction` (button, `onclick` div, "click ancestor") | yes | **no** → used |
| MSAA `put_accValue` (fires `input`/`change`) | yes | **no** → used |
| UIA InvokePattern / ValuePattern.SetValue / ScrollPattern / SetFocus | yes | yes |
| `PostMessage` mouse click | yes | yes: Chromium's `HWNDMessageHandler::Activate()` runs on every mouse press in web contents |
| `PostMessage` wheel / `WM_CHAR` to an inactive window | no | no |

Verified on a real WeChat mini-program (粤就业): taps open and close pickers, text is written, and focus stays untouched in every action.

## Install

Requires Windows 10/11 and the Sidelane core ≥ 0.2.

```bash
npm i -g sidelane sidelane-windows   # the core finds sidelane-windows automatically on Windows
```

Or from source (the core is expected as a sibling directory, `../sidelane`):

```bash
git clone https://github.com/imBlanker/sidelane.git && (cd sidelane && npm install && npm run build)
git clone https://github.com/imBlanker/sidelane-windows.git && cd sidelane-windows
npm install && npm run build
# then in ~/.sidelane/config.json:  "nativeHost": "C:/path/to/sidelane-windows/dist/index.js"
```

On first use, the helper (`native/win/*.cs`) is compiled with the .NET Framework 4.x `csc.exe` that ships with Windows. The result is cached in `~/.sidelane/bin`. No binaries are committed and nothing is downloaded. If Smart App Control is on, Windows refuses to run the locally compiled helper, and the error says so.

## What it provides

It provides the `NativeHost` contract of `sidelane/native-protocol`:

- list windows (title, exe and its full path, minimized, elevated). Cloaked windows, transient top-level CoreWindows and the helper's own windows are never listed.
- the active window
- **ghost mode** for covered or minimized windows. Chromium-based apps stop rendering such windows: 0 fps, `visibilityState=hidden`, taps lag or get lost. While the agent acts, the window is made alpha 1/255 and click-through, topmost without activation, and restored without activation if it was minimized; it then runs at 60 fps and `visible` (`native/win/lab/GhostLab.cs`). It gets back its exact previous state afterwards. If you bring it to the front yourself, it becomes visible immediately. The state is persisted per helper process (`ghost-state-PID.json`), so a dead helper's successor restores its windows but never touches those of a helper that is still alive. A window that already looks ghosted is refused, so a hidden look can never be saved as the "previous state". The helper starts detached and exits on stdin EOF after restoring everything, so a hard kill of the server cannot leave a window invisible.
- a **live preview** of ghosted windows: a small window in the bottom-right corner, repainted twice a second. *Show* gives the window back to the user, and the agent then pauses. *×* hides the preview.
- the **consent prompt**: "may the agent operate this app?", shown in the bottom-right corner.
- **input attribution** from raw input (`RIDEV_INPUTSINK`): key presses, button presses and wheel turns per top-level window. Each is attributed to the user (a physical device, or pen and touch) or to another program (input injected by software). DeepSeek Harness's tagged input is named.
- `--spawn`: starts the shared desktop service outside the caller's job object and process tree.

The prompt and the preview never take focus: `WS_EX_NOACTIVATE`, `MA_NOACTIVATE`, and buttons that are labels, which cannot be focused. They are excluded from screen capture (`WDA_EXCLUDEFROMCAPTURE`). Agents cannot bind or operate them.

The helper never injects input (no `SendInput`, no posted keys or clicks) and never uses the clipboard.

The helper writes an **event log**, `~/.sidelane/helper-events.log` (rotated at 1 MB). It records what the agent did to which window, ghost mode on and off, takeovers, and foreground switches, so a problem you notice can be matched with what Sidelane was doing at that moment. It never records keystrokes or text values. Foreground switches record the process and window class only; window titles are recorded only for windows Sidelane operates.

- MSAA tree snapshot, mapped to neutral roles
- tap and set text, each with a guard: was the foreground window changed? If so, it is restored and reported
- PrintWindow screenshots (`PW_RENDERFULLCONTENT`) that never activate the window
- background **scrolling** through IAccessible2 (`Scroll.cs`): scroll an element into view, scroll a page or list by pages, and turn a scroll-wheel picker column so an item sits on its selection row. Measured in `native/win/lab/WheelLab.cs`: IA2 `scrollTo` / `scrollToPoint` and UIA `ScrollItemPattern` scroll without activating the window. UIA `ScrollPattern` activates it. Posted wheel messages are dropped by Chromium unless the window is really under the pointer.

All rules live in the core: window leases between agent sessions, per-app consent, conflict pause, refs reset after outside input, the final submission only on the user's explicit instruction, and window chrome never exposed.

## Development

```bash
npm test                              # mapping tests
npm run lab                           # focus lab (needs Chrome for Testing / Chromium; see run-lab.ps1)
powershell -File native/win/lab/ab/run-ab.ps1   # A/B vs DeepSeek Harness computer use (needs dsh >= 0.3.0-rc.3)
powershell -File native/win/lab/run-wheellab.ps1  # wheel / touchpad / accessibility scrolling channels
```

The A/B lab runs both tools on one Chromium page on an invisible desktop. Sidelane: 3 of 3 actions worked, and the target was never activated. DeepSeek Harness cua 0.3.0-rc.3, level 4 (`invoke`, `click`, `setValue`, `typeText`): 6 of 6 worked, and the target was activated every time, while `foregroundChanged` came back `null`.

## Community

[LINUX DO](https://linux.do/) · A community built on sincerity, kindness, solidarity, and professionalism.

## License

MIT
