# Changelog

All notable changes to **APIDeskUI** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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
