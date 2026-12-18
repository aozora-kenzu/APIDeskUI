<div align="center">

<img src="src/APIDeskUI.App/Assets/appicon.png" alt="APIDeskUI Logo" width="96" height="96" />

<h1>APIDeskUI v1 (v1.0.2)</h1>

<p><strong>Portable Windows Desktop Coding Agent &amp; Chat Workspace for Multi-Protocol Custom LLM APIs</strong><br />
Built with <strong>.NET 10</strong> + <strong>Avalonia UI 12</strong> &middot; Zero Edge / WebView2 Overhead &middot; Styled with Zed-Inspired GitHub Dark UI &amp; Ioskeley Mono</p>

<p>
  <a href="https://github.com/aozora-kenzu/APIDeskUI/actions/workflows/ci.yml"><img src="https://badges.botsec.dev/github/actions/workflow/status/aozora-kenzu/APIDeskUI/ci.yml?logo=githubactions&amp;logoColor=white" alt="CI" /></a>
  <a href="https://github.com/aozora-kenzu/APIDeskUI/actions/workflows/release.yml"><img src="https://badges.botsec.dev/github/actions/workflow/status/aozora-kenzu/APIDeskUI/release.yml?logo=githubactions&amp;label=release&amp;logoColor=white" alt="Release build" /></a>
  <a href="https://github.com/aozora-kenzu/APIDeskUI/releases"><img src="https://badges.botsec.dev/github/v/release/aozora-kenzu/APIDeskUI?logo=github&amp;logoColor=white" alt="Release" /></a>
  <a href="https://github.com/aozora-kenzu/APIDeskUI/commits/main"><img src="https://badges.botsec.dev/github/last-commit/aozora-kenzu/APIDeskUI?logo=github&amp;logoColor=white" alt="Last commit" /></a>
</p>

<p>
  <a href="LICENSE"><img src="https://badges.botsec.dev/github/license/aozora-kenzu/APIDeskUI?logo=github&amp;logoColor=white" alt="License" /></a>
  <a href="https://github.com/aozora-kenzu/APIDeskUI/releases"><img src="https://badges.botsec.dev/github/downloads/aozora-kenzu/APIDeskUI/total?logo=github&amp;logoColor=white" alt="Total downloads" /></a>
  <img src="https://badges.botsec.dev/badge/Windows-10%2F11-0078D4" alt="Windows 10/11" />
  <img src="https://badges.botsec.dev/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white" alt=".NET 10" />
  <img src="https://badges.botsec.dev/badge/Avalonia-12.2-3fb950?logo=avaloniaui&amp;logoColor=white" alt="Avalonia 12.2" />
</p>

<p>
  <a href="https://t.me/AozoraKZ"><img src="https://badges.botsec.dev/badge/Telegram-2CA5E0?logo=telegram&amp;logoColor=white" alt="Telegram" /></a>
  <a href="mailto:aozora@botsec.dev"><img src="https://badges.botsec.dev/badge/Email-D14836?logo=gmail&amp;logoColor=white" alt="Email" /></a>
  <a href="https://botsec.dev"><img src="https://badges.botsec.dev/badge/Website-58a6ff?logo=googlechrome&amp;logoColor=white" alt="Website" /></a>
</p>

<br />

<img src="docs/screenshots/workspace.png" alt="APIDeskUI v1 Coding Agent Workspace" width="900" />

</div>

---

## Overview

**APIDeskUI v1** is a fast, 100% portable single-file Windows desktop application for running a full **AI Coding Agent** or distraction-free **Chat-Only** workspace backed by your own **Custom LLM APIs** — without vendor lock-in, browser bloat, or Windows Registry entries.

Connect cloud aggregators, private enterprise gateways, or local inference servers (**OpenAI-Compatible**, **Anthropic Messages**, and **Google Gemini API**), encrypt credentials locally via **Windows DPAPI (`CurrentUser`)**, orchestrate built-in sandboxed workspace tools and external **MCP (`stdio` & `HTTP/SSE`)** servers, and track live token consumption & estimated costs right beside `APIDeskUI.exe`.

---

## Screenshots

| Agent & Chat Workspace (`Workspace`) | Startup Preflight & Templates (`Preflight`) |
| :---: | :---: |
| <img src="docs/screenshots/workspace.png" alt="Agent and Chat Workspace" /> | <img src="docs/screenshots/preflight.png" alt="Startup Preflight and Provider Templates" /> |
| **Providers & Models (`Providers`)** | **Inference & Prompt Parameters (`Parameters`)** |
| <img src="docs/screenshots/providers.png" alt="Providers and Models Settings" /> | <img src="docs/screenshots/parameters.png" alt="Inference and Prompt Parameters" /> |
| **MCP Servers & Tools (`MCP & Tools`)** | **General & Portable Updates (`General`)** |
| <img src="docs/screenshots/mcp-tools.png" alt="MCP Servers and Discovered Tools" /> | <img src="docs/screenshots/general-settings.png" alt="General and Portable Update Settings" /> |
| **Secret-Redacted Live Logs (`Live Logs`)** | **Application Info & Metadata (`About`)** |
| <img src="docs/screenshots/logs.png" alt="Secret-Redacted Live Logs Drawer" /> | <img src="docs/screenshots/about.png" alt="About Modal" /> |

---

## Highlights

- **Multi-Protocol Custom API Router & Built-In Templates**
  Native SSE streaming adapters for **OpenAI-Compatible** (`/chat/completions` + `/models`, including zero-key local servers like Ollama, LM Studio, and vLLM), **Anthropic Messages** (`/messages` + `/models` with extended thinking), and **Google Gemini API** (`:streamGenerateContent?alt=sse` via `x-goog-api-key` header — zero API keys in URLs). Includes ready-to-use templates for OpenRouter, DeepSeek, Ollama, LM Studio, OpenAI, Anthropic, Google Gemini, and Custom Endpoints.
- **Full Coding Agent & Chat-Only Mode Toggle**
  Switch seamlessly per session between **Agent** mode (multi-step tool-calling loop with sandboxed workspace coding tools + MCP tools) and **Chat-Only** mode (pure conversational streaming with zero tools dispatched).
- **Sandboxed Built-In Coding Tools & Approval Gate**
  Ships with 6 built-in tools (`read_file`, `write_file`, `edit_file` with unified diff output, `list_directory`, `search_files`, and `run_command` using PowerShell 7 / fallback Windows PowerShell 5.1) protected by `WorkspacePathGuard` (blocks path traversal outside active workspace and allowed directories) and an interactive Tool Approval Gate (`AskEveryTime` default, plus `AutoApproveReadOnly` and `AutoApproveWorkspace`).
- **Model Context Protocol (MCP) Client (`stdio` & `HTTP/SSE`)**
  Configure local stdio and remote Streamable HTTP/SSE MCP servers directly in Settings, auto-discover tool schemas, and expose them inside the coding agent as `mcp__<server>__<tool>`.
- **Zed-Inspired GitHub Dark UI & Multimodal Composer**
  Frameless custom titlebar, collapsible sidebar (`Ctrl+B`) separating **Projects** (default collapsed + Collapse All) and standalone **Chats**, chronological timeline with collapsible **Reasoning** and **Activity Tree** groups, multimodal image/file attachments (file picker + drag-and-drop), inline quick switchers for Provider/Model, popovers for Session Parameters, Local Permissions, and Tokens & Cost ledger, Live Logs drawer, native Windows desktop notifications + embedded chime, instant **Force Smooth Animations** / **Reduced Motion** controls (overriding Windows *Animation effects* Off without restart), and custom dark modals (zero OS `MessageBox`).
- **DPAPI Security, Secret Redaction & Portable Self-Updater**
  Encrypts all API keys, secret custom HTTP headers, and MCP server `Env`/header credentials in `data/secrets.dat` via Windows DPAPI, redacts secrets automatically across Live Logs, daily log files, persisted/loaded sessions, and Markdown exports, enforces single-instance locking per portable folder, and supports SHA-256 verified **Update & Restart** with automatic backup & rollback without touching `./data/`.

---

## Supported Capabilities

| Category | Included Features & Standards |
| :--- | :--- |
| **Custom API Protocols** | OpenAI-Compatible (`/chat/completions`, `/models`, auto fallback without `stream_options`, `<think>` & `reasoning_content`), Anthropic Messages (`/messages`, `/models`, extended thinking, tool use), Google Gemini (`:streamGenerateContent?alt=sse`, header-only `x-goog-api-key`, schema sanitization) |
| **Provider Management** | Multi-profile CRUD, duplicate/delete, quick templates (OpenRouter, DeepSeek, Ollama, LM Studio, OpenAI, Anthropic, Gemini, Custom), Connection Test, automatic `/models` discovery + manual model entry, custom HTTP headers (plain & DPAPI-secret), per-model USD pricing |
| **Coding Agent & Tools** | `Agent` / `Chat-Only` mode toggle, `read_file`, `write_file`, `edit_file` (unified diff), `list_directory`, `search_files`, `run_command` (PowerShell 7 / fallback 5.1, exit-0 stderr clean handling), `WorkspacePathGuard` (anti-traversal & symlink/junction canonicalization), interactive `Allow Once` / `Allow for Session` / `Deny` approval cards |
| **MCP Client** | Local `stdio` JSON-RPC framing & remote Streamable `HTTP/SSE` client, live tool discovery, `mcp__<server>__<tool>` routing, per-server enable/disable & DPAPI-encrypted env/header configuration |
| **Session & UX** | Projects & standalone Chats sidebar (`Ctrl+B`), inline session rename, Git branch indicator, open folder/terminal shortcuts, Markdown export, portable SHA-256 deduplicated multimodal attachments (`data/attachments/`, drag & drop), `Enter` to send / `Shift+Enter` auto-list continuation, Tokens & Cost tracker (Session / Today / Month / All Time), instant `ForceSmoothAnimations` / `ReducedMotion` toggle |
| **Portability & Ops** | Single-file self-contained `win-x64` `.exe`, single-instance named mutex per portable folder, `./data/` portable storage, monitor-clamped window-state restoration (`Maximized` preserved), native Windows Notification Center + embedded chime, secret-redacted Live Logs drawer, GitHub Releases SHA-256 **Update & Restart** with `.bak` rollback |

---

## Portable Setup & Directory Layout

Download either the standalone `APIDeskUI.exe` or the portable `APIDeskUI-v1.0.2-win-x64-portable.zip` archive from the [Releases](https://github.com/aozora-kenzu/APIDeskUI/releases) page (verified via `APIDeskUI.exe.sha256`) and place `APIDeskUI.exe` in any writable folder (e.g., `D:\Tools\APIDeskUI\`).

All configuration, encrypted credentials, chat sessions, usage ledgers, exports, updates, and logs are stored strictly inside the portable `data/` directory beside `APIDeskUI.exe` — with **zero** Windows Registry writes and **zero** `%AppData%` footprint:

```text
APIDeskUI/
├── APIDeskUI.exe
└── data/
    ├── settings.json          # General preferences, default parameters, prompt presets, allowed dirs
    ├── providers.json         # Provider profiles, endpoints, model catalog & pricing (zero plain secrets)
    ├── secrets.dat            # Windows DPAPI (CurrentUser) encrypted API keys, secret headers & MCP credentials
    ├── mcp-servers.json       # Configured stdio & HTTP/SSE MCP server definitions (secrets stored in DPAPI)
    ├── usage-ledger.json      # Token usage & estimated USD cost ledger
    ├── window-state.json      # Persisted size, position, and Maximized state
    ├── sessions/              # Redacted JSON conversation history with timeline blocks
    ├── attachments/           # SHA-256 deduplicated portable multimodal & context file attachments
    ├── exports/               # Exported Markdown conversations & redacted logs
    ├── logs/                  # Secret-redacted daily activity logs
    └── updates/               # Staged SHA-256 verified self-update payloads
```

---

## Build, Test & Publish from Source

### Prerequisites
- Windows 10 / 11 (x64)
- .NET 10 SDK

### Quick Build & Test (`build.bat`)
Runs the Release unit test suite and publishes a self-contained single-file executable to `dist\win-x64\APIDeskUI.exe` alongside `APIDeskUI.exe.sha256`:

```bat
build.bat
```

Optional flags:
- `build.bat --no-pause` — skip the final `pause` prompt for CI or automated terminal runs

### Manual Commands

```powershell
dotnet test APIDeskUI.slnx --configuration Release
dotnet build src\APIDeskUI.App\APIDeskUI.App.csproj -c Release
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

---

## Solution Architecture

```text
APIDeskUI/
├── .github/workflows/         # Automated CI (ci.yml) & tag-triggered GitHub Releases (release.yml)
├── build.bat                  # One-click Release test + portable single-file build wrapper
├── src/
│   ├── APIDeskUI.Core/        # Pure .NET 10 engine: OpenAI/Anthropic/Gemini adapters, SSE & ThinkTag parser,
│   │                          # DPAPI secret store, SecretMasker, WorkspacePathGuard, 6 Built-in Tools,
│   │                          # Agent Orchestrator, Approval Coordinator, MCP Client (stdio & HTTP/SSE),
│   │                          # UsageCostService, SessionStore, StartupPreflight, SingleInstanceCoordinator, UiAnimationPolicy & Self-Updater
│   └── APIDeskUI.App/         # Avalonia UI 12 MVVM desktop shell, GitHub Dark theme, embedded Ioskeley Mono,
│                              # 42 embedded Hugeicons SVGs, MarkdownBlockViewer, WindowsNotificationService & modals
├── tests/
│   └── APIDeskUI.Core.Tests/  # Offline deterministic xUnit test suite (93 tests across all core modules)
└── scripts/
    ├── generate-icon.ps1      # Programmatic multi-size icon.ico & appicon.png generator
    └── publish.ps1            # Single-file win-x64 release publisher + SHA-256 checksum generator
```

---

## Support & Links

- **Developer:** Aozora Kenzu
- **Organization:** AKZ Team
- **Email:** [aozora@botsec.dev](mailto:aozora@botsec.dev)
- **Website:** [https://botsec.dev](https://botsec.dev)
- **Telegram:** [@AozoraKZ](https://t.me/AozoraKZ)
- **Repository:** [aozora-kenzu/APIDeskUI](https://github.com/aozora-kenzu/APIDeskUI)

---

## License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for full details.
