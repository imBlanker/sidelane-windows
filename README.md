# sidelane-windows

**Windows desktop host for [Sidelane](https://github.com/imBlanker/sidelane): let an AI agent drive WeChat mini-programs, Electron and Win32 apps in the background. It never takes your keyboard focus and never moves your mouse.**

[中文说明](README.zh-CN.md)

Sidelane's core (MCP server, browser layer, policies, Linux host) is platform-neutral and open. This package holds the Windows-only part, which depends on Microsoft's MSAA/oleacc and the .NET Framework C# compiler that ships with Windows. That is why it lives in its own repository.

## Why MSAA (measured, not assumed)

`native/win/lab/FocusLab.cs` runs a Chromium window on an **invisible desktop** and tries every background-input channel twice, checking whether the window gets activated. Your desktop is never touched; the lab verifies that.

| Channel | Works | Activates the window |
|---|---|---|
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

On first use, `native/win/SidelaneWin.cs` is compiled with the .NET Framework 4.x `csc.exe` that ships with Windows. The result is cached in `~/.sidelane/bin`. No binaries are committed and nothing is downloaded.

## What it provides

It provides the `NativeHost` contract of `sidelane/native-protocol`:

- list windows (title, exe, minimized)
- the active window
- **ghost mode** for covered or minimized windows. Chromium-based apps stop rendering such windows: 0 fps, `visibilityState=hidden`, taps lag or get lost. While the agent acts, the window is made alpha 1/255 and click-through, topmost without activation, and restored without activation if it was minimized; it then runs at 60 fps and `visible` (`native/win/lab/GhostLab.cs`). It gets back its exact previous state afterwards. If you bring it to the front yourself, it becomes visible immediately. The state is persisted, so a crashed helper's successor restores it.
- MSAA tree snapshot, mapped to neutral roles
- tap and set text, each with a guard: was the foreground window changed? If so, it is restored and reported
- PrintWindow screenshots (`PW_RENDERFULLCONTENT`) that never activate the window

All rules live in the core: one bound window, conflict pause, the final submission reserved for the user, and window chrome never exposed.

## Development

```bash
npm test                              # mapping tests
npm run lab                           # focus lab (needs Chrome for Testing / Chromium; see run-lab.ps1)
```

## License

MIT
