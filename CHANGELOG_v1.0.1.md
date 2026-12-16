# APIDeskUI v1.0.1 — Release Notes (2026-12-16)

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
