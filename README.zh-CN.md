# sidelane-windows

**[Sidelane](https://github.com/imBlanker/sidelane) 的 Windows 桌面宿主：让 AI Agent 在后台操作微信小程序、Electron 和 Win32 应用，不抢你的键盘焦点，也不动你的鼠标。**

[English](README.md)

## 为什么单独一个仓库

Sidelane 的核心部分与平台无关，并且全部开源：MCP 服务、浏览器层、各类规则、Linux 宿主都在核心仓库里。

这个包只放 Windows 专用的部分。它依赖微软的 MSAA/oleacc，以及 Windows 自带的 .NET Framework C# 编译器，所以单独放在一个仓库里。

## 为什么用 MSAA（实测得出，不是照文档选的）

`native/win/lab/FocusLab.cs` 会在一个**隐藏桌面**上打开 Chromium 窗口，把每一种后台操作方式各测两轮，看会不会激活这个窗口。实验过程中你的桌面完全不受影响，程序会自动核实这一点。

| 方式 | 能否完成操作 | 会不会激活窗口 |
|---|---|---|
| MSAA 默认动作（按钮、带 onclick 的 div） | 能 | **不会**，采用 |
| MSAA 直接写值（会触发 input / change 事件） | 能 | **不会**，采用 |
| UIA 的 Invoke / SetValue / Scroll / SetFocus | 能 | 会 |
| 发送模拟鼠标点击消息 | 能 | 会（Chromium 每次鼠标按下都会激活窗口） |

**真机验证：** 在真实的「粤就业」小程序上，打开和关闭选择器、写入文字都成功了，每次操作都核实过没有抢焦点。

**窗口被遮挡或最小化也能操作：** 被挡住或最小化的 Chromium 系窗口会停止渲染（0 帧，页面状态 hidden），点击会延迟。宿主会在 Agent 操作期间让窗口「隐身保活」：透明度 1/255、鼠标穿透、不激活地放到最上层、不激活地从最小化恢复。实测 60 帧、页面状态 visible，点击正常；操作完精确还原。你自己把窗口调出来时，它会立刻变回可见。（实验程序：`native/win/lab/GhostLab.cs`）

## 安装

```bash
npm i -g sidelane sidelane-windows   # 装好后，Windows 上的核心会自动找到本包
```

也可以从源码构建：先执行 `npm install && npm run build`，再在 `~/.sidelane/config.json` 里加一行：

```json
"nativeHost": "C:/路径/sidelane-windows/dist/index.js"
```

**首次使用时：**

- 会用 Windows 自带的 C# 编译器编译 `native/win/SidelaneWin.cs`，结果缓存到 `~/.sidelane/bin`；
- 仓库里不放二进制文件，也不需要另外下载任何东西。

## 许可证

MIT
