# AGENTS.md — APIDeskUI Project Rules

File ini berisi spesifikasi dan aturan khusus untuk project **APIDeskUI** (melengkapi standar global `apps_build/AGENTS.md`).

## Tujuan & Lingkup Aplikasi

**APIDeskUI** adalah aplikasi desktop portable single-file Windows (`.exe`) untuk coding agent dan chat AI berbasis **Custom LLM API** multi-protokol (**OpenAI-Compatible**, **Anthropic Messages**, dan **Google Gemini API**) lengkap dengan **Built-in Coding Tools**, **MCP Client (`stdio` & `HTTP/SSE`)**, toggle mode **Agent / Chat-Only**, kontrol parameter model, dan pelacakan token/biaya lokal.

## Aturan Khusus APIDeskUI

- **Portabilitas Penuh (`data/` di sebelah `APIDeskUI.exe`):**
  - Seluruh pengaturan (`data/settings.json`), profil provider & model (`data/providers.json`), kredensial terenkripsi (`data/secrets.dat`), konfigurasi MCP (`data/mcp-servers.json`), ledger pemakaian & biaya (`data/usage-ledger.json`), state jendela (`data/window-state.json`), sesi percakapan (`data/sessions/`), lampiran (`data/attachments/`), dan log (`data/logs/`) wajib berada di folder `data/` di sebelah executable.
  - Zero Windows Registry dan zero `%AppData%`.
- **Multi-Protokol Custom API:**
  - Mendukung OpenAI-Compatible (`/chat/completions` + `/models`, termasuk server lokal tanpa API key seperti Ollama/LM Studio/vLLM), Anthropic Messages (`/messages` + `/models`), dan Google Gemini API (`:streamGenerateContent?alt=sse` via header `x-goog-api-key` — dilarang menaruh API key di query string).
  - Seluruh respons streaming dinormalisasi ke `LlmStreamEvent` (`TextDelta`, `ThoughtDelta`, `ToolCallStart`, `ToolCallArgsDelta`, `UsageUpdate`, `Completed`, `Error`).
- **Keamanan Kredensial & Workspace Sandbox:**
  - Seluruh API Key dan Custom Secret Headers per profil wajib dienkripsi lokal memakai **Windows DPAPI (`CurrentUser` scope)** melalui `DpapiSecretStore`.
  - Seluruh output log UI, file log, dan penyimpanan sesi wajib melewati `SecretMasker`.
  - Seluruh built-in file/shell tools wajib melewati `WorkspacePathGuard` (menolak path traversal keluar workspace/allowed directories) dan Approval Gate dengan kebijakan default **Ask Every Time**.
  - Perintah shell yang keluar dengan exit code `0` tidak boleh menampilkan alert error merah hanya karena output `stderr`.
- **Arsitektur & Pengujian:**
  - Seluruh layanan inti (SSE reader, 3 adapter protokol, agent orchestrator, path guard, built-in tools, MCP client, usage/cost service, secret store, session store) ditempatkan di `APIDeskUI.Core` di balik interface agar dapat diuji secara deterministik offline lewat `APIDeskUI.Core.Tests`.
