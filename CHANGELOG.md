# Changelog

All notable changes to **APIDeskUI** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.0.2] - 2026-12-19

Add ForceSmoothAnimations and ReducedMotion controls for smooth Avalonia UI.

### Added
- **Force Smooth Animations (`ForceSmoothAnimations` & `ReducedMotion`)**: Added persistent, mutually exclusive animation settings in `Settings -> General` (default `ForceSmoothAnimations = true`, applied instantaneously without restart) so Avalonia UI animations, transitions, and Markdown streaming cadence stay smooth even when Windows *Animation effects* is turned off, backed by `UiAnimationPolicy` and 10 new offline unit test cases (`UiAnimationPolicyTests.cs`, total **93/93 tests**).

## [1.0.1] - 2026-12-16

Single-instance mutex, junction guard, DPAPI MCP secrets, and safer updates.

### Added
- **Single-Instance Enforcement**: Added cross-process named mutex and activation signaling (`SingleInstanceCoordinator`) scoped per portable directory so duplicate launches focus the active window with an in-app toast instead of racing on `data/` files, while releasing cleanly before Update & Restart.
- **Portable Attachment Storage**: Copied attached images and context files into `data/attachments/` with SHA-256 deduplication and portable relative paths (`PortableStorageService.CopyToPortableAttachments`) plus traversal validation.
- **Verification Tests**: Added 7 offline xUnit tests (`ReviewFixesTests.cs`, bringing total coverage to **83/83 tests**) covering single-instance mutex locking, NTFS junction traversal blocking, DPAPI MCP secret encryption, self-update rollback scripts, session re-masking, portable attachments, and boundary-safe short secret redaction.

### Changed
- **Fail-Safe Self-Update Script**: Hardened `GitHubUpdateService.BuildSelfReplaceScript` with `.bak` backup before replacement, non-empty executable verification, automatic rollback on failure, explicit exit codes, and `update-last.log` diagnostics.
- **Window Restoration Bounds**: Clamped restored `MainWindow` width and height against the active monitor's logical `WorkingArea / Scaling` in addition to position clamping.
- **Semantic Icon Colors & Script Line Endings**: Aligned destructive action icons (`trash` / remove `x`) with GitHub Dark `#f85149` (`AccentRedBrush`) and normalized `build.bat`, `scripts/publish.ps1`, and `scripts/generate-icon.ps1` to ASCII + CRLF with `.gitattributes` enforcement.

### Security
- **Symlink & NTFS Junction Sandbox Protection**: Updated `WorkspacePathGuard` with segment-by-segment reparse-point canonicalization to block junction/symlink escapes outside the active workspace or allowed directories (including new-file writes and dangling links).
- **DPAPI-Encrypted MCP Credentials**: Encrypted MCP server `Env` and `Headers` values via `DpapiSecretStore` (`data/secrets.dat`), storing `__DPAPI__` placeholders in `data/mcp-servers.json` and cleaning up removed slots automatically.
- **Defense-in-Depth Secret Redaction**: Added re-masking on `SessionStoreService.LoadSession`, `ListSessions`, and `ExportToMarkdown` titles/tool headers, plus token-boundary redaction for short runtime secrets (`3–5` characters) in `SecretMasker`.

## [1.0.0] - 2026-12-16

Initial portable release with multi-protocol Custom API and coding agent.

### Added
- **Multi-Protocol Custom API Engine**: Unified streaming adapters for **OpenAI-Compatible** (`/chat/completions` + `/models`), **Anthropic Messages** (`/messages` + `/models` with extended thinking), and **Google Gemini API** (`:streamGenerateContent?alt=sse` via `x-goog-api-key` header).
- **Provider Profiles & Quick Templates**: Built-in templates for OpenRouter, DeepSeek, Ollama (Local), LM Studio, OpenAI, Anthropic, Google Gemini, and Custom Endpoints with connection testing, automatic `/models` discovery, manual model entry, and per-model token pricing.
- **Full Coding Agent & Chat-Only Mode**: Toggle between `Agent` mode (multi-step tool execution loop with built-in coding tools + MCP tools) and `Chat-Only` mode directly from the composer.
- **Built-in Workspace Coding Tools**: `read_file`, `write_file`, `edit_file` (with unified diff preview), `list_directory`, `search_files`, and `run_command` (PowerShell 7 / fallback Windows PowerShell 5.1) guarded by `WorkspacePathGuard` and interactive Tool Approval Gate (`AskEveryTime` default).
- **MCP Client (`stdio` & `HTTP/SSE`)**: Configure local stdio and remote Streamable HTTP/SSE Model Context Protocol servers, auto-discover tools, and expose them as `mcp__<server>__<tool>` inside the coding agent.
- **Zed-Inspired GitHub Dark Desktop UI**: Frameless titlebar, collapsible sidebar (`Ctrl+B`) with Projects & Standalone Chats, inline session renaming, Markdown & collapsible Reasoning/Activity Tree viewer, multimodal image/file attachments (including drag-and-drop), session parameters & token/cost popovers, Live Logs drawer, and custom dark modals (Settings, Setup Preflight, Confirm, About).
- **Portable Storage & Self-Updater**: 100% portable `./data/` layout beside `APIDeskUI.exe`, native Windows notifications + embedded chime, automatic window state restoration, and GitHub Releases SHA-256 verified **Update & Restart** workflow.

### Security
- Encrypted all API keys and secret custom HTTP headers at rest using **Windows DPAPI (`CurrentUser` scope)** in `data/secrets.dat`.
- Enforced automatic `SecretMasker` redaction across Live Logs, daily log files, persisted chat sessions, and Markdown exports.
- Enforced strict `WorkspacePathGuard` path traversal protection and zero query-string API key transmission for Google Gemini requests.
