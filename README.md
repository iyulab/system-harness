# system-harness

[![NuGet](https://img.shields.io/nuget/v/SystemHarness.Core?label=NuGet)](https://www.nuget.org/packages/SystemHarness.Core)
[![CI](https://github.com/iyulab/system-harness/actions/workflows/ci.yml/badge.svg)](https://github.com/iyulab/system-harness/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

**A computer-use primitives library for .NET — eyes, hands, and shell in one harness.**

system-harness provides a unified interface for programmatic and interactive computer control. It wraps shell execution, process management, filesystem operations, screen capture, OCR, input simulation, UI automation, and document processing into a single coherent API.

No AI inside. No opinions about your agent framework. Just the primitives you need to **use** a computer — whether you're a bot or a human writing automation scripts.

## Why

AI agents need to operate computers. The "brain" (LLM) decides what to do. But it still needs:

- **Shell** — run `cmd`, `powershell`, `bash` commands and get results
- **Process** — launch, kill, and list running programs
- **FileSystem** — read, write, move, delete files and directories
- **Screen** — capture what's on screen (for vision-capable models or logging)
- **Mouse / Keyboard** — click, type, drag when there's no API and GUI is the only way
- **OCR** — read text from screen regions without requiring vision models
- **UI Automation** — interact with UI elements by accessibility tree, not pixel coordinates
- **Office Documents** — read and write Word, Excel, PowerPoint, HWP without Office installed

Today, you stitch together 5+ libraries to get all of this. system-harness is one library, one interface, three layers:

```
Layer 1: Programmatic Control (fast, precise, preferred)
  Shell, Process, FileSystem, Window, Clipboard, Display, SystemInfo

Layer 2: Vision + Action (when GUI is the only way)
  Screen, Mouse, Keyboard, OCR, UIAutomation, TemplateMatcher, DialogHandler

Layer 3: App Automation (document processing)
  Office (Word, Excel, PowerPoint, HWP) — no installation required
```

Use Layer 1 whenever possible. Fall back to Layer 2 when you must.

## Quick Start

```bash
dotnet add package SystemHarness.Core
dotnet add package SystemHarness.Windows  # Windows implementation
```

```csharp
using SystemHarness;
using SystemHarness.Windows;

using var harness = new WindowsHarness();

// Layer 1 — Programmatic
var result = await harness.Shell.RunAsync("cmd", "/C echo Hello!");
Console.WriteLine(result.StdOut);   // "Hello!\r\n"

await harness.FileSystem.WriteAsync("hello.txt", "world");
var content = await harness.FileSystem.ReadAsync("hello.txt");

await harness.Process.StartAsync("notepad.exe");
await harness.Window.FocusAsync("Notepad");

// Layer 2 — Vision + Action
var screenshot = await harness.Screen.CaptureAsync();
// screenshot.Base64, screenshot.Width, screenshot.Height, screenshot.MimeType

await harness.Mouse.ClickAsync(350, 200);
await harness.Keyboard.TypeAsync("Hello World");
await harness.Keyboard.HotkeyAsync(default, Key.Ctrl, Key.S);

// OCR — read text from screen
var ocrResult = await harness.Ocr.RecognizeScreenAsync();
Console.WriteLine(ocrResult.Text);

// UI Automation — interact with elements through the accessibility tree
var tree = await harness.UIAutomation.GetAccessibilityTreeAsync("Notepad");
var editor = await harness.UIAutomation.FindFirstAsync("Notepad",
    new UIElementCondition { ControlType = UIControlType.Edit });
if (editor is not null)
    await harness.UIAutomation.SetValueAsync(editor, "Hello from automation");
```

## NuGet Packages

| Package | Description |
|---------|-------------|
| [SystemHarness.Core](https://www.nuget.org/packages/SystemHarness.Core) | Interfaces + models (zero platform dependencies) |
| [SystemHarness.Windows](https://www.nuget.org/packages/SystemHarness.Windows) | Windows implementation (Win32, DXGI, SendInput, FlaUI) |
| [SystemHarness.Apps.Office](https://www.nuget.org/packages/SystemHarness.Apps.Office) | Office/HWP document processing (OpenXML, OWPML) |

The MCP server (`SystemHarness.Mcp`) is not a NuGet package; it ships as an executable on [GitHub Releases](https://github.com/iyulab/system-harness/releases) (see below).

## Features

**Windows only** — the one platform implementation is `SystemHarness.Windows`.

| Feature | Entry point | How to turn it on |
|---|---|---|
| Shell, process, filesystem, window, clipboard, display, system info, virtual desktops | `IHarness.Shell` / `.Process` / `.FileSystem` / `.Window` / `.Clipboard` / `.Display` / `.SystemInfo` / `.VirtualDesktop` | `new WindowsHarness()`, `HarnessFactory.Create()`, or `services.AddSystemHarness()` (also registers each interface) |
| Screen capture, mouse, keyboard | `IHarness.Screen` (`CaptureAsync` → `Screenshot.Base64`), `.Mouse`, `.Keyboard` | Same harness — no extra setup |
| OCR (Windows built-in engine) | `IHarness.Ocr` (`RecognizeScreenAsync`, …) | Same harness |
| UI Automation (accessibility tree) | `IHarness.UIAutomation` (`GetAccessibilityTreeAsync`, `FindFirstAsync`, `ClickElementAsync`, `SetValueAsync`, `InvokeAsync`, …) | Same harness |
| Template matching, dialog handling | `IHarness.TemplateMatcher`, `IHarness.DialogHandler` | Same harness |
| Wait / OCR-click helpers | `WaitHelpers.WaitForTextAsync(harness, …)`, `WaitForElementAsync`, `ConvenienceHelpers.ClickTextOnScreenAsync(harness, …)`, `CaptureAndRecognizeAsync` | Static helpers; pass the harness |
| Observe a window (screenshot + accessibility + OCR), record/replay input | `IObserver` (`HarnessObserver`), `IActionRecorder` (`WindowsActionRecorder`) | Registered by `AddSystemHarness()`; or construct directly |
| Command policy (blocks destructive commands) | `HarnessOptions.CommandPolicy = CommandPolicy.CreateDefault()` → `CommandPolicyException` | Opt-in via `HarnessOptions` (constructor or `AddSystemHarness(options)`) |
| Audit log | `HarnessOptions.AuditLog` (`InMemoryAuditLog`, or your `IAuditLog`) | Opt-in via `HarnessOptions` |
| Emergency stop | `EmergencyStop` (`Token`, `Trigger()`), `EmergencyStopHook` (global hotkey, `SystemHarness.Windows`) | Construct yourself and pass `stop.Token` to calls |
| Office documents without Office installed (Word, Excel, PowerPoint, HWPX) | `IDocumentReader`, `IHwpReader` (`SystemHarness.Apps.Office`) | `services.AddOfficeReaders()`; `AddOfficeServices()` also registers `IOfficeApp` (drives an installed Office through `IHarness`) |
| MCP server — 172 commands behind `help` / `do` / `get` | `SystemHarness.Mcp.exe` | Download from GitHub Releases and add it to your MCP client config (see below) |
| Monitors, safe zones, rate limiting, confirmations, sessions, auto-update | MCP commands `monitor.*`, `safety.*`, `session.*`, `update.*` | MCP server only (operator arguments below); not part of the library API |

## MCP Server (AI Tool Integration)

system-harness includes a built-in [Model Context Protocol](https://modelcontextprotocol.io/) server with **172 commands** across 25 categories, accessed through 3 MCP tools using a command dispatch pattern.

### Installation

Download the latest release from [GitHub Releases](https://github.com/iyulab/system-harness/releases) and extract it to a directory of your choice.

### Configuration

**Claude Desktop / Claude Code** (`claude_desktop_config.json` or `.mcp.json`):

```json
{
  "mcpServers": {
    "system-harness": {
      "command": "C:/path/to/SystemHarness.Mcp.exe"
    }
  }
}
```

**Operator settings** — pass as arguments (`"args": ["--rate-limit=5"]`). The agent can tighten them but not loosen them:

| Argument | Default | Effect |
|----------|---------|--------|
| `--command-policy=default\|none` | `default` | `default` blocks common destructive commands (format, shutdown, diskpart, recursive deletion, ...) in shell commands **and** process starts |
| `--deny=<names>` | none | Commands the agent may never run: categories or commands, separated by commas (`--deny=process,file.delete`) |
| `--require-approval=<names>` | none | Commands that run only after the user approves each call, named the same way (`--require-approval=shell`) |
| `--rate-limit=N` | off | At most N actions per second; the agent can lower it but not raise or disable it |
| `--safe-zone=<window>` | off | Input actions only reach this window (title substring or handle); the agent cannot change it |
| `--stop-hotkey=false` | on | Ctrl+Shift+Escape stops the session (running commands are cancelled, every later action is refused) until the server restarts |
| `--auto-update=true` | off | Check GitHub Releases daily, stage updates, and allow `update.check`/`update.apply` |

**From source** (development):

```json
{
  "mcpServers": {
    "system-harness": {
      "command": "dotnet",
      "args": ["run", "--project", "src/SystemHarness.Mcp"]
    }
  }
}
```

### 3 MCP Tools

Instead of 172 individual tool definitions (about 16,200 tokens in every API call), commands are accessed through 3 dispatch tools (about 260 tokens; `help` results are read only when asked for). Both numbers come from `dotnet run scripts/measure-tool-tokens.cs`, counted with the `o200k_base` tokenizer:

| Tool | Purpose | Example |
|------|---------|---------|
| `help(topic?)` | Discover commands | `help()`, `help("mouse")`, `help("mouse.click")` |
| `do(command, params?)` | Execute mutations | `do("mouse.click", '{"x":100,"y":200}')` |
| `get(command, params?)` | Execute queries | `get("window.list")` |

### Command Categories

| Category | Commands | Examples |
|----------|----------|---------|
| **shell** | 1 | `shell.execute` |
| **process** | 14 | `process.start`, `process.list`, `process.find_by_port` |
| **file** | 13 | `file.read`, `file.write`, `file.read_bytes`, `file.hash` |
| **window** | 19 | `window.list`, `window.focus`, `window.wait`, `window.set_opacity` |
| **app / dialog** | 7 | `app.open`, `app.close`, `dialog.check`, `dialog.click` |
| **screen** | 5 | `screen.capture`, `screen.capture_region`, `screen.capture_monitor` |
| **mouse** | 11 | `mouse.click`, `mouse.drag`, `mouse.smooth_move` |
| **keyboard** | 8 | `keyboard.type`, `keyboard.press`, `keyboard.hotkey` |
| **ocr** | 4 | `ocr.read`, `ocr.read_region`, `ocr.read_detailed` |
| **vision** | 10 | `vision.click_text`, `vision.wait_text`, `vision.find_image` |
| **ui** | 15 | `ui.get_tree`, `ui.find`, `ui.click`, `ui.select`, `ui.annotate` |
| **clipboard** | 9 | `clipboard.get_text`, `clipboard.set_text`, `clipboard.set_html` |
| **display** | 5 | `display.list`, `display.get_primary`, `display.get_at_point` |
| **coord** | 4 | `coord.to_absolute`, `coord.to_relative`, `coord.scale_info` |
| **desktop** | 4 | `desktop.count`, `desktop.current`, `desktop.switch` |
| **system** | 4 | `system.get_info`, `system.get_env`, `system.set_env` |
| **office** | 10 | `office.read_word`, `office.write_excel`, `office.read_hwpx` |
| **safety** | 10 | `safety.emergency_stop`, `safety.set_zone`, `safety.confirm_before` |
| **monitor** | 4 | `monitor.start`, `monitor.stop`, `monitor.read`, `monitor.list` |
| **report** | 3 | `report.get_desktop`, `report.get_screen`, `report.get_window` |
| **session** | 5 | `session.save`, `session.compare`, `session.bookmark` |
| **observe** | 1 | `observe.window` (hybrid screenshot + accessibility + OCR) |
| **record** | 4 | `record.start`, `record.stop`, `record.get_actions`, `record.replay` |
| **update** | 2 | `update.check`, `update.apply` (GitHub Releases; only with `--auto-update=true`) |

### Compound Facades (reduce multiple tool calls to one)

| Command | What it does | Calls saved |
|---------|-------------|-------------|
| `vision.click_text` | OCR + find text + click center | 3 &rarr; 1 |
| `vision.click_and_verify` | Screenshot + click + screenshot + compare | 4 &rarr; 1 |
| `app.open` | Start process + wait for window | 2 &rarr; 1 |
| `app.close` | Close window + handle dialog + wait for exit | 3 &rarr; 1 |
| `report.get_screen` | Screenshot + OCR + UI elements | 3 &rarr; 1 |
| `observe.window` | Screenshot + accessibility tree + OCR | 3 &rarr; 1 |
| `ui.select_menu` | Navigate menu path like "File > Save As" | N &rarr; 1 |

## Office Documents

Read and write Microsoft Office and Korean HWP documents **without Office installed** — uses OpenXML and OWPML directly.

```csharp
using SystemHarness.Apps.Office;

// Register in DI
services.AddOfficeReaders();

// Read documents to markdown
var wordContent = await documentReader.ReadWordAsync("report.docx");
var excelContent = await documentReader.ReadExcelAsync("data.xlsx");
var pptxContent = await documentReader.ReadPowerPointAsync("slides.pptx");
var hwpContent = await hwpReader.ReadHwpxAsync("document.hwpx");

// Write documents from structured content
await documentReader.WriteWordAsync("output.docx", documentContent);
await documentReader.WriteExcelAsync("output.xlsx", spreadsheetContent);

// Find and replace (returns the number of replacements)
var replaced = await documentReader.FindReplaceWordAsync("template.docx", "{{name}}", "John");
var hwpReplaced = await hwpReader.FindReplaceAsync("document.hwpx", "{{name}}", "John");
```

## Safety Features

```csharp
using var harness = new WindowsHarness(new HarnessOptions
{
    // Refuse common destructive commands (format, shutdown, recursive deletion, ...)
    CommandPolicy = CommandPolicy.CreateDefault(),

    // Record all actions for auditing
    AuditLog = new InMemoryAuditLog(),
});

// This throws CommandPolicyException:
await harness.Shell.RunAsync("format", "C: /FS:NTFS");
```

`CommandPolicy.CreateDefault()` reads the commands of a line, with their switches in any order, instead of looking for phrases.
It refuses:

- formatting and partitioning: `format`, `diskpart`, `mkfs`, `fdisk`, `Format-Volume`, `Clear-Disk`, `Initialize-Disk`, `Remove-Partition`; `dd` or `>` onto a raw disk
- shutdown and restart: `shutdown`, `reboot`, `Stop-Computer`, `Restart-Computer`
- recursive deletion: `del`/`erase`/`rd`/`rmdir` with `/s`; `Remove-Item` and its aliases (`ri`, `rm`, `rmdir`, `rd`, `del`, `erase`) with `-Recurse` or fed by a recursive listing (`gci -r | ri`); `rm` with `-r` or `-f`
- `reg delete`

Text in quotes is an argument, not a command (`git commit -m "drop rm -rf"` runs), and so is a bare name after another program (`dotnet format` runs).

**The policy guards against mistakes. It is not a security boundary**: a script, another program or `[IO.Directory]::Delete` deletes
files without naming any of these commands. To keep an agent from something, forbid the commands that reach it (`--deny`), ask for approval
(`--require-approval`), or run the agent under an account that cannot do it.

### Emergency Stop

```csharp
var stop = new EmergencyStop();
// Pass stop.Token to any CancellationToken parameter
// Call stop.Trigger() to cancel all operations at once
```

### MCP Server Safety

Every MCP command passes one gate before it runs. A refused command is not run, and the refusal is recorded in the action history:

- **Emergency stop** — `safety.emergency_stop` or the operator hotkey (Ctrl+Shift+Escape) cancels running commands and refuses every later action (`emergency_stopped`). The agent can resume its own stop with `safety.resume`; a hotkey stop holds until the server restarts.
- **Operator rules** — a command named by `--deny` is refused (`denied_by_operator`). One named by `--require-approval` is refused with `approval_required` and writes a request file; the user approves it by setting its `status` to `approved`, and the same call with the same parameters then runs once. A denied call stays refused (`approval_denied`). The rules cover reads as well as actions, never the `safety` commands, and a name the server does not have stops the start. An agent that still has `shell`, `process` or `keyboard` can write the request file itself, so name those too when the approval matters. A rule on `keyboard` or `mouse` also covers `record.replay`.
- **Command policy** — destructive commands (see [Safety Features](#safety-features)) and blocked programs in shell commands and process starts are refused (`policy_blocked`), including programs chained inside the command part of a shell host (`cmd /c`, `pwsh -Command` / `-EncodedCommand`, `bash -c`). The arguments a host passes to a script (`pwsh -File run.ps1 format`, `bash run.sh shutdown`) are the script's data and are not read as commands; patterns added with `BlockPattern` still apply to the whole line.
- **Rate limiting** — actions over the limit are refused (`rate_limited`).
- **Safe zones** — with a zone set, input actions (mouse, keyboard, UI automation, vision clicks, dialogs, window changes) must target the zone window: coordinates inside it (or inside its region), window arguments naming it, keyboard input only while it is in the foreground (`outside_safe_zone`). A zone window that cannot be found refuses the action; commands whose target is only known after they run (`vision.click_text`, `record.replay`) are refused while a zone is set.
- **Confirmation** — `safety.confirm_before` writes a JSON request the user approves or denies by editing its `status`; the agent polls with `safety.check_confirmation` and has no command to answer its own request.
- **Action history** — full audit trail of tool invocations, including refusals
- **Server files** — screenshots, clipboard images and confirmation requests are written to a private per-process directory (`%TEMP%\system-harness\<pid>`) that is deleted when the server stops; file commands cannot write, move or delete anything inside it (`protected_path`)

## Monitoring

MCP server only (`monitor.start`, `monitor.read`, `monitor.list`, `monitor.stop`). Background monitors track system changes in real-time, writing events to JSONL files:

| Monitor Type | Watches |
|-------------|---------|
| **file** | File/directory create, modify, delete, rename |
| **process** | Process start and exit events |
| **window** | Window create, close, focus change, title change |
| **clipboard** | Clipboard content changes |
| **screen** | Visual changes with periodic snapshots |
| **dialog** | Dialog/popup window appearances |

## Dependency Injection

```csharp
services.AddSystemHarness(); // default options
// or
services.AddSystemHarness(new HarnessOptions
{
    CommandPolicy = CommandPolicy.CreateDefault(),
});

// Inject IHarness or individual services:
public class MyService(IShell shell, IScreen screen, IOcr ocr) { }
```

## Platform Factory

```csharp
// Auto-detect platform at runtime
using var harness = HarnessFactory.Create();
```

**Windows only.** `SystemHarness.Windows` is the one platform implementation; there is no Linux or macOS
implementation and none is planned. On another OS `HarnessFactory.Create()` throws `PlatformNotSupportedException`
saying so. The platform-independent packages (`SystemHarness.Core` models, `SystemHarness.Apps.*`) still work there.

## Architecture

```
SystemHarness.Core              Interfaces + models (zero platform dependencies)
  |
  +-- SystemHarness.Windows     Win32/DXGI/SendInput/FlaUI (Windows implementation)
  |
  +-- SystemHarness.Apps.Office OpenXML/OWPML document processing
  |
  +-- SystemHarness.Mcp         MCP server (3 tools, 172 commands)
```

### IHarness Services (15 interfaces)

| Service | Layer | Purpose |
|---------|-------|---------|
| `IShell` | 1 | Execute shell commands |
| `IProcessManager` | 1 | Start, stop, list processes |
| `IFileSystem` | 1 | Read, write, list, delete files |
| `IWindow` | 1 | Focus, resize, move, close windows |
| `IClipboard` | 1 | Text, HTML, image, file drop clipboard |
| `IDisplay` | 1 | Monitor enumeration, DPI, bounds |
| `ISystemInfo` | 1 | Environment variables, OS info |
| `IVirtualDesktop` | 1 | Virtual desktop management |
| `IScreen` | 2 | Full-screen and region capture |
| `IMouse` | 2 | Click, drag, scroll, move |
| `IKeyboard` | 2 | Type, press, hotkey, key state |
| `IOcr` | 2 | Screen and image text recognition |
| `ITemplateMatcher` | 2 | Find template images on screen |
| `IUIAutomation` | 2 | Accessibility tree navigation |
| `IDialogHandler` | 2 | System dialog interaction |

### Windows Implementation Details

| Capability | Technology |
|---|---|
| Shell | cmd.exe / powershell via `Process.Start` |
| Process | `System.Diagnostics.Process` + Toolhelp32 for child processes |
| Screen | DXGI Desktop Duplication (GPU) with GDI BitBlt fallback |
| Mouse/KB | Win32 `SendInput` with Unicode surrogate pair support |
| Window | `EnumWindows`, `SetForegroundWindow`, `MoveWindow`, `SetLayeredWindowAttributes` |
| Clipboard | Win32 Clipboard API — text, image, HTML (CF_HTML), file drop (CF_HDROP) |
| Display | `EnumDisplayMonitors`, `GetDpiForMonitor`, per-monitor capture |
| OCR | Windows.Media.Ocr (built-in Windows OCR engine) |
| UI Automation | FlaUI / UIA3 |
| Template Matching | Normalized Cross-Correlation (NCC) via SkiaSharp |
| DPI | Per-Monitor DPI V2 awareness, virtual desktop coordinates |
| Cursor | GDI cursor overlay with hotspot-adjusted `DrawIconEx` |

## Design Principles

- **Zero AI dependency** — no LLM SDKs, no model opinions, no agent loops
- **AI-ready** — Screenshot returns `Base64` for vision APIs; ShellResult is structured
- **Layer 1 first** — programmatic control is always preferred; vision+action is the fallback
- **Interface-first** — consumers code against `IHarness`; `SystemHarness.Windows` is the only backend today
- **Async-first** — every operation is `Task`-based
- **No magic** — thin wrappers over OS primitives, not a framework
- **Safety built-in** — command policy, audit logging, emergency stop, safe zones

## Roadmap

- [x] Core interfaces and models (15 services)
- [x] Windows Layer 1: Shell, Process, FileSystem, Window, Clipboard, Display, SystemInfo
- [x] Windows Layer 2: Screen (DXGI+GDI), Mouse, Keyboard, OCR, UIAutomation
- [x] Template matching (NCC-based image search)
- [x] Compound facades: vision_click_text, app_open/close, report_get_screen
- [x] Smart waiting: vision_wait_text, ui_wait_element, window_wait, vision_wait_change
- [x] Action verification: vision_click_and_verify, vision_type_and_verify
- [x] Background monitors: file, process, window, clipboard, screen, dialog
- [x] Safety: EmergencyStop, safe zones, rate limiting, confirmation gates
- [x] Session management: save, compare, bookmark
- [x] MCP server with 172 commands (3-tool dispatch architecture)
- [x] Office document processing (Word, Excel, PowerPoint, HWP)
- [x] DPI-aware coordinates, Unicode support, cursor overlay
- [x] NuGet packaging with SourceLink

## License

MIT
