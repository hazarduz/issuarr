# Changelog

All notable changes to Issuarr are documented in this file.

## [0.2.0] - 2026-12-16

### Backend Framework & Performance
- **SQLite Concurrency & Reliability**: Switched SQLite connections to WAL mode (`journal_mode=WAL`), `synchronous=NORMAL`, `busy_timeout=10000`, and `SqliteCacheMode.Default` to prevent lock contention between concurrent web requests and background jobs.
- **Eliminated N+1 Queries**: Batched reading progress, ignored issue counts (`CountIgnoredByTitle`), and pending download IDs across `ResourceMapper`, `QueueController`, `IssueController`, `CalendarController`, and `WantedController`—reducing large library loads from hundreds of SQL queries to a handful.
- **ASP.NET Core Production Middleware**: Added Brotli/Gzip response compression, reverse-proxy `ForwardedHeaders`, structured RFC 7807 `ProblemDetails` exception handling, security headers (`X-Content-Type-Options`, `Referrer-Policy`, `X-Frame-Options`), and in-memory caching for the SPA `index.html` shell.
- **Media & Job Hardening**: Added `PathSafety` containment checks on reader and cover file access, streaming download size enforcement in `CoverService`, fast-path O(1) `.cbz` ZIP entry extraction in `ComicArchive`, and thread-safe command enqueue deduplication with graceful shutdown in `CommandService`.
- **Diagnostics & Backups**: Added an in-memory `LogBuffer` (`GET`/`DELETE /api/v1/system/logs`), online SQLite + `config.xml` `.zip` backups (`GET /api/v1/system/backup`), and runtime uptime/memory/database-size telemetry in `/api/v1/system/status`.

### Frontend Framework & UX
- **React 19 State & Resilience**: Migrated the library change store to `useSyncExternalStore` with deduplicated `refreshLibrary()` requests, added a root `ErrorBoundary` with recovery UI, and added a 404 fallback route.
- **Reverse Proxy & Bundle Optimization**: Wired `<BrowserRouter basename={urlBase}>` and `urlBase`-safe asset links for subpath deployments, enabled route-level lazy loading across secondary pages, and split React/icon vendor chunks in Vite.
- **UI Primitives**: Upgraded notifications to a stacked, dismissible toast queue (`success`, `info`, `error`), improved `Modal` accessibility (`aria-modal`, `aria-labelledby`, scroll lock), and added dynamic per-page browser tab titles (`useDocumentTitle`).
- **System Page**: Added a live **Application Logs** viewer (level filter, search, copy, clear), one-click **Download Backup (.zip)**, and runtime uptime/memory/DB metrics.
- **Library, Reader, Settings & Search**: Added inline Library title filtering, sort direction toggle, persistent view/sort/filter/poster-size preferences, and URL `kind` syncing; upgraded Global Search (`/` and `Ctrl/Cmd+K`) to search tags and book/issue titles; upgraded Reader with `keepalive` progress saves on tab close, `F`/`Esc` shortcuts, and responsive PDF canvas resizing; added unsaved-changes warnings and `Ctrl/Cmd+S` saving in Settings.

### CI/CD & Releases
- Added `.github/workflows/release.yml` to automatically run tests and publish GitHub Releases with Docker image references whenever a `v*` tag is pushed.

## [0.1.0] - 2026-11-27

- Initial release with Comics, Magazines, and eBooks library management, metadata providers (ComicVine, Metron, Wikidata, Open Library, Google Books), indexers (Prowlarr, Newznab, Torznab), download clients (qBittorrent, Deluge, Transmission, SABnzbd, NZBGet), built-in CBZ/CBR/CB7/PDF/EPUB reader, OPDS 1.2 catalog, KOReader sync, and multi-user accounts.
