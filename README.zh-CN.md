# sidelane-windows

**[Sidelane](https://github.com/imBlanker/sidelane) 的 Windows 桌面宿主：让 AI Agent 在后台操作微信小程序、Electron 和 Win32 应用，不抢你的键盘焦点，也不动你的鼠标。**

[English](README.md)

## 为什么单独一个仓库

Sidelane 的核心部分与平台无关，并且全部开源：MCP 服务、浏览器层、各类规则、Linux 宿主都在核心仓库里。

这个包只放 Windows 专用的部分。它依赖微软的 MSAA/oleacc，以及 Windows 自带的 .NET Framework C# 编译器，所以单独放在一个仓库里。

## 为什么用 MSAA（实测得出，不是照文档选的）

`native/win/lab/FocusLab.cs` 会在一个**隐藏桌面**上打开 Chromium 窗口，把每一种后台操作方式各测两轮，看会不会激活这个窗口。实验过程中你的桌面完全不受影响，程序会自动核实这一点。

| 方式 | 能否完成操作 | 会不会激活窗口 |
| --- | --- | --- |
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

- 会用 Windows 自带的 C# 编译器编译 `native/win/*.cs`，结果缓存到 `~/.sidelane/bin`；
- 仓库里不放二进制文件，也不需要另外下载任何东西；
- 开启了「智能应用控制」的系统会拒绝运行本机编译的程序，这时会直接报出原因。

## 提供的能力

- **隐身保活**（见上文）。
  - 每个辅助程序只写自己的记录文件 `ghost-state-PID.json`，只会还原已退出的辅助程序留下的窗口，绝不碰仍在运行的那些。
  - 已经处于隐身状态的窗口会被拒绝，这样「隐身时的样子」永远不会被当成「原来的样子」保存。
  - 辅助程序以脱离父进程的方式启动：即使服务被强制结束，它也会先把窗口全部还原，再自行退出。
- **实时预览**：窗口隐身期间，屏幕右下角的小窗每秒刷新两次。点「显示」把窗口交还给你，Agent 随之暂停；点「×」关掉预览。
- **授权提示**：在屏幕右下角询问「允许 Agent 操作这个应用吗？」
- **输入归属**：监测底层的按键、鼠标按键和滚轮输入，分清是你还是别的程序输入的；DeepSeek Harness 的输入会被点名。
- `--spawn`：在调用方的作业对象和进程树之外启动共享桌面服务。
- **后台滚动**（`Scroll.cs`，通过 IAccessible2）：把元素滚入视野、按页滚动页面或列表、把滚轮选择器的某一项转到选中行。实测（`native/win/lab/WheelLab.cs`）：IA2 的 `scrollTo` / `scrollToPoint` 和 UIA 的 `ScrollItemPattern` 不会激活窗口；UIA 的 `ScrollPattern` 会激活窗口；投递的滚轮消息只有在窗口确实位于指针下方时，Chromium 才会接收。

提示框和预览窗口永远不抢焦点，也不会出现在截图和录屏里；Agent 不能操作它们。辅助程序从不注入键盘鼠标输入，也从不碰剪贴板。

辅助程序会写一份**事件日志** `~/.sidelane/helper-events.log`（超过 1 MB 自动轮换）。日志记录 Agent 对哪个窗口做了什么、隐身保活何时开启和关闭、你何时收回窗口，以及前台窗口的切换，方便把你遇到的问题和 Sidelane 当时在做的事对应起来。日志不记录按键，也不记录文字内容。前台切换只记录进程名和窗口类型；只有 Sidelane 正在操作的窗口才记录标题。

## A/B 实验：对比 DeepSeek Harness 电脑操控

`powershell -File native/win/lab/ab/run-ab.ps1` 会在看不见的独立桌面上，用两边的工具操作同一个 Chromium 页面。需要已安装 dsh 0.3.0-rc.3 或更高版本。

实测结果：

- **Sidelane**：3 个操作全部生效，目标窗口一次都没有被激活。
- **DeepSeek Harness**（第 4 级，即 `invoke`、`click`、`setValue`、`typeText`）：6 个操作全部生效，但每次都激活了目标窗口，而它返回的 `foregroundChanged` 是 `null`。

## 社区

[LINUX DO](https://linux.do/) · 真诚、友善、团结、专业，共建你我引以为荣之社区。

## 许可证

MIT
