# GlassDesk — Computer Networking Documentation

> **Scope:** Every network interaction implemented in the GlassDesk project: the ASP.NET Core MVC web application, the new case-chat feature, MongoDB, the Python FastAPI IDS microservice, and the authenticated extraction API between the IDS and the web backend.
>
> **Basis:** This document describes the code in this repository as it exists now. It intentionally avoids claiming features that are not implemented (no raw socket code, no WebSocket/SignalR push, no load balancer, no Packet Tracer simulation, no CORS configuration).
>
> **Companions:** Root [`README.md`](README.md), [`Final_4_Members_Report/06_Networking_and_API_Communication.md`](Final_4_Members_Report/06_Networking_and_API_Communication.md), [`GlassDesk_Audit_Report/05_Computer_Networking_Report.md`](GlassDesk_Audit_Report/05_Computer_Networking_Report.md), and [`GlassDesk.IDS/README.md`](GlassDesk.IDS/README.md).

---

## Table of Contents

1. [Network at a Glance](#1-network-at-a-glance)
2. [Protocol Stack and OSI / TCP-IP Mapping](#2-protocol-stack-and-osi--tcp-ip-mapping)
3. [Browser ↔ GlassDesk.Web (MVC over HTTP/HTTPS)](#3-browser--glassdeskweb-mvc-over-httphttps)
4. [Case Chat Networking (New Feature)](#4-case-chat-networking-new-feature)
5. [GlassDesk.Web ↔ MongoDB (Wire Protocol)](#5-glassdeskweb--mongodb-wire-protocol)
6. [GlassDesk.Web → GlassDesk.IDS (REST with API Key)](#6-glassdeskweb--glassdeskids-rest-with-api-key)
7. [GlassDesk.IDS → GlassDesk.Web (Extraction API)](#7-glassdeskids--glassdeskweb-extraction-api)
8. [End-to-End Flow Diagrams](#8-end-to-end-flow-diagrams)
9. [Security Controls, Rate Limits, and Headers](#9-security-controls-rate-limits-and-headers)
10. [LAN / Multi-Device Deployment](#10-lan--multi-device-deployment)
11. [Failure Handling, Timeouts, and Offline Behavior](#11-failure-handling-timeouts-and-offline-behavior)
12. [Verification Performed](#12-verification-performed)
13. [Limitations and Future Work](#13-limitations-and-future-work)
14. [Viva Questions and Answers](#14-viva-questions-and-answers)
15. [Appendices](#15-appendices)

---

## 1. Network at a Glance

### 1.1 Components and roles

| Component | Technology | Network role | Default binding |
|---|---|---|---|
| **Browser** (Citizen / Verification Officer / Department Officer / Supervisor / Administrator) | HTML/CSS/JS, Razor views, `fetch`, forms | HTTP client, cookie holder | Ephemeral local TCP port |
| **GlassDesk.Web** | ASP.NET Core MVC on Kestrel (.NET 10) | Web server, API server, MongoDB client, HTTP client to IDS | `http://localhost:5278` (HTTP profile) and `https://localhost:7045` (HTTPS profile) |
| **MongoDB Community Server** | `mongod` + MongoDB.Driver 3.13.0 | Database server | `mongodb://localhost:27017`, database `glassdeskdb` |
| **GlassDesk.IDS** | Python FastAPI on Uvicorn | Read-only analytics microservice, HTTP server + outbound HTTP client for extraction | `http://127.0.0.1:8001` |
| **Protected evidence storage** | Local filesystem outside `wwwroot` (`evidence/`) | **Not a network service** — accessed only by `GlassDesk.Web` through `IProtectedEvidenceStorage` | `EvidenceStorageSettings:RootPath = ../../evidence` |

### 1.2 Ports, protocols, and configuration

| Path | Transport / protocol | Default address | Configuration / code | Auth |
|---|---|---|---|---|
| Browser → GlassDesk.Web | HTTP/1.1 over TCP (dev profile) | `http://localhost:5278` | `Properties/launchSettings.json` → `http` profile | Cookie `GlassDesk.SessionAuth` + anti-forgery token on POST |
| Browser → GlassDesk.Web | HTTPS (TLS over TCP) | `https://localhost:7045` | `launchSettings.json` → `https` profile; `UseHttpsRedirection()` | Same as above, cookie becomes `Secure` under HTTPS |
| GlassDesk.Web → MongoDB | MongoDB Wire Protocol (BSON commands) over TCP | `localhost:27017` | `appsettings.json` → `MongoDbSettings`; `GlassDeskDbContext` | None in the default local connection string |
| GlassDesk.Web → GlassDesk.IDS | HTTP/1.1 REST + JSON over TCP | `http://127.0.0.1:8001` | `IdsAnalyticsClientSettings`; typed `HttpClient`s | Header `X-Ids-Api-Key` |
| GlassDesk.IDS → GlassDesk.Web | HTTPS REST + JSON over TCP (default) | `https://localhost:7045/api/internal/v1/analytics-extract` | `GlassDesk.IDS/.env`: `CSHARP_API_BASE_URL`, `CSHARP_EXTRACT_ENDPOINT`; `httpx.Client` | Header `X-Ids-Service-Key` |
| Browser → protected attachments | HTTP/HTTPS through MVC | Same origin as web app (`/Chat/Attachment/{id}`) | `ChatController.Attachment` | Cookie + `ChatAccessPolicy` |

### 1.3 Logical topology

```mermaid
flowchart LR
    subgraph Client["Client device (LAN / localhost)"]
        B["Browser<br/>Citizen, Verification Officer,<br/>Department Officer, Supervisor, Admin"]
    end

    subgraph Host["GlassDesk.Web host"]
        K["Kestrel / ASP.NET Core MVC<br/>HTTP :5278, HTTPS :7045"]
        F[("Protected evidence storage<br/>/evidence (outside wwwroot)")]
    end

    DB[("MongoDB<br/>TCP :27017<br/>glassdeskdb")]
    IDS["GlassDesk.IDS<br/>FastAPI / Uvicorn<br/>127.0.0.1:8001"]

    B <-->|"HTTP/HTTPS + cookies<br/>HTML, JSON, multipart/form-data"| K
    K <-->|"MongoDB Wire Protocol over TCP"| DB
    K <-->|"Local file I/O (not network)"| F
    K -->|"HTTP REST GET/POST<br/>X-Ids-Api-Key"| IDS
    IDS -->|"HTTPS GET (default)<br/>X-Ids-Service-Key"| K
```

**Default deployment is single-host (all loopback).** The web profile binds `localhost`, MongoDB listens on `localhost:27017`, and Uvicorn binds `127.0.0.1:8001`. LAN access requires explicit URL binding and firewall rules — see [Section 10](#10-lan--multi-device-deployment).

### 1.4 Source-of-truth files

| Area | Files |
|---|---|
| Web startup, Kestrel limits, auth, middleware | `src/GlassDesk.Web/Program.cs`, `Properties/launchSettings.json`, `appsettings.json` |
| Cookie login / claims / lockout | `src/GlassDesk.Web/Controllers/AccountController.cs` |
| Public lookup throttling | `src/GlassDesk.Web/Controllers/HomeController.cs`, `Services/Implementations/PublicLookupService.cs` |
| Case chat server | `Controllers/ChatController.cs`, `Services/Implementations/ChatService.cs`, `Services/ChatAccessPolicy.cs`, `Services/Interfaces/IChatService.cs`, `Models/ViewModels/ChatViewModels.cs` |
| Case chat client | `wwwroot/js/chat.js`, `Views/Chat/Index.cshtml`, `Conversation.cshtml`, `_ChatMessage.cshtml`, `wwwroot/css/site.css`, `Views/Shared/_Layout.cshtml` |
| Protected uploads | `Services/Validation/ProtectedFileValidation.cs`, `Services/Implementations/LocalProtectedEvidenceStorage.cs`, `Services/Implementations/EvidenceService.cs`, `Data/EvidenceStorageSettings.cs` |
| MongoDB | `Data/GlassDeskDbContext.cs`, `Data/MongoDbSettings.cs` |
| C# → IDS clients | `Services/Implementations/IdsAnalyticsClient.cs`, `IdsPredictionClient.cs`, `Data/IdsAnalyticsClientSettings.cs`, `Services/Implementations/AnalyticsOrchestrationService.cs`, `PredictiveAnalyticsService.cs` |
| IDS → C# extraction controller | `Controllers/InternalAnalyticsController.cs`, `Data/IdsExtractionSettings.cs`, `Services/Implementations/AnalyticsExtractionService.cs` |
| FastAPI app | `GlassDesk.IDS/app/main.py`, `app/core/config.py`, `app/core/security.py`, `app/api/v1/health.py`, `analytics.py`, `predictions.py` |
| Python extraction client | `GlassDesk.IDS/app/client/extractor_client.py` |
| Tests | `tests/GlassDesk.Tests/ChatFeatureTests.cs` (24 chat tests), wider suite (175 tests total) |

---

## 2. Protocol Stack and OSI / TCP-IP Mapping

### 2.1 Stack per network path

| OSI layer | Browser ↔ Web (`:5278`/`:7045`) | Web ↔ MongoDB (`:27017`) | Web → IDS (`:8001`) | IDS → Web extraction (`:7045` default) |
|---|---|---|---|---|
| **Application** | HTTP/1.1: HTML, CSS, JS, form posts, JSON AJAX, multipart uploads, file downloads | MongoDB commands/documents (driver API); BSON payloads | REST/JSON endpoints under `/api/v1/...`; API key header | REST/JSON `GET /api/internal/v1/analytics-extract`; service key header |
| **Presentation** | UTF-8 HTML/JSON; MIME types; multipart boundaries | BSON binary encoding | UTF-8 JSON, `Accept: application/json` | UTF-8 JSON |
| **Session** | Authentication cookie `GlassDesk.SessionAuth`, anti-forgery cookie/token, HTTP cookies | Driver connection/pool session; no app-level DB session | Per-request service call; no user session in IDS | Per-request service call; no user session |
| **Transport** | TCP (reliable, ordered) | TCP | TCP | TCP |
| **Network** | IPv4 loopback `127.0.0.1` / IPv6 loopback `::1` for `localhost`; LAN IP for multi-device | IPv4/IPv6 `localhost` | IPv4 loopback `127.0.0.1` | IPv4/IPv6 `localhost` (HTTPS default) |
| **Data Link / Physical** | Loopback / Ethernet / Wi-Fi | Loopback (or network if DB moved) | Loopback (or network if IDS moved) | Loopback (or network if hosts separated) |

For HTTPS URLs, **TLS sits between TCP and HTTP** (conceptually presentation/session security) and provides encryption, integrity, and server authentication before HTTP messages are exchanged.

### 2.2 Encapsulation example — opening `/Chat`

1. Browser resolves `localhost` via the hosts/DNS resolver to loopback (`127.0.0.1`/`::1`).
2. It opens a TCP connection from an ephemeral port to port `5278` (3-way handshake: SYN → SYN-ACK → ACK).
3. Browser sends an HTTP request (`GET /Chat HTTP/1.1`, `Host`, `Cookie`, `Accept`).
4. Kestrel accepts the TCP connection, parses HTTP, runs middleware/auth, executes `ChatController.Index`, queries MongoDB over a separate TCP connection to `:27017`, and returns an HTTP response.
5. The browser parses the HTML and requests local static assets (`/css/site.css`, `/js/chat.js`, etc.) over additional HTTP requests on the same origin; no external CDN is contacted.
6. On the HTTPS profile every step above is protected by a TLS record layer, with the server presenting the ASP.NET Core development certificate for `localhost`.

### 2.3 What the project does **not** implement

- **No raw socket programming** — Kestrel, MongoDB.Driver, `HttpClient`, Uvicorn, and `httpx` use the OS socket APIs internally; application code never creates `TcpListener`/`TcpClient`/`Socket` directly.
- **No UDP, custom transport protocol, FTP, SMTP, gRPC, message queue, or service mesh.**
- **No WebSocket, SignalR, or Server-Sent Events** — case chat uses periodic HTTP polling via `fetch`.
- **No load balancer, reverse proxy, or CDN** in the project configuration.
- **No CORS policy** — there is no `AddCors`/`UseCors`, and the browser never calls the IDS directly; all browser requests are same-origin.
- **No Packet Tracer / Cisco simulator artifacts.**

---

## 3. Browser ↔ GlassDesk.Web (MVC over HTTP/HTTPS)

### 3.1 Kestrel profiles and request pipeline

`Properties/launchSettings.json` defines two profiles:

| Profile | URLs | Use |
|---|---|---|
| `http` | `http://localhost:5278` | Lightweight local development; used for the live smoke test |
| `https` | `https://localhost:7045;http://localhost:5278` | HTTPS development; required when the IDS extraction default `https://localhost:7045` calls back |

`Program.cs` configures Kestrel with a global request body limit of **55 MB** (`EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes` = 5 × 10 MB files plus multipart heading/overhead) and the same limit for `FormOptions.MultipartBodyLengthLimit`. The chat `Send` action also declares `[RequestSizeLimit(...)]` and `[RequestFormLimits(MultipartBodyLengthLimit = ...)]`.

Middleware order and networking effect:

| Order | Middleware | Effect |
|---|---|---|
| 1 | `UseExceptionHandler("/Home/Error")` (non-Development only) | Converts unhandled errors to an error page/redirect |
| 2 | `UseHsts()` (non-Development only) | Sends `Strict-Transport-Security` so browsers use HTTPS in future |
| 3 | `UseHttpsRedirection()` | Redirects HTTP requests to HTTPS when HTTPS is configured |
| 4 | `UseStaticFiles()` | Serves `wwwroot` static assets without authentication |
| 5 | `UseRouting()` | Matches URL to MVC route (`{controller=Home}/{action=Index}/{id?}`) |
| 6 | `UseAuthentication()` | Reads/decrypts `GlassDesk.SessionAuth` cookie, builds `ClaimsPrincipal`, revalidates account |
| 7 | `UseAuthorization()` | Enforces `[Authorize]` / `[Authorize(Roles=...)]`; challenges/redirects if unauthorized |
| 8 | Controller execution | Razor views, JSON results, file streams, redirects |

There is **no `UseForwardedHeaders()`**: `HttpContext.Connection.RemoteIpAddress` is taken as-is. Behind a reverse proxy all clients would appear as the proxy's IP unless forwarded-header handling is added (see limitations).

### 3.2 Typical browser request/response flow

1. **GET** a page (e.g. `/`, `/Account/Login`, `/Chat`).
2. Server returns HTML; browser loads local CSS/JS from `wwwroot`. Razor uses `asp-append-version="true"` on key assets, which adds a file-hash query string to bust browser caches safely.
3. **POST** forms (login, complaint actions, chat send) include a hidden `__RequestVerificationToken`; successful actions follow **Post/Redirect/Get (PRG)** with `302 Found` to a GET page to avoid duplicate submissions on refresh.
4. **AJAX** calls in chat (`fetch`) request JSON and stay on the same page.

### 3.3 HTTP methods and status codes used

| Method | Examples | Meaning / idempotency |
|---|---|---|
| `GET` | Pages, `/Chat/Messages`, `/Chat/Attachment/{id}`, IDS analytics | Safe and idempotent; only reads state (chat polling marks messages read as a side effect) |
| `POST` | Login/logout, complaint actions, `/Chat/Start`, `/Chat/Send` | Not idempotent; protected by anti-forgery token; chat uses JSON when AJAX or PRG otherwise |

| Status | Where it appears in GlassDesk |
|---|---|
| `200 OK` | Rendered pages, chat `Send`/`Messages` JSON, attachment downloads, IDS responses, extraction endpoint |
| `302 Found` | PRG redirects after form POST, cookie auth challenge to `/Account/Login`, access denied to `/Account/AccessDenied`, chat service redirects when a thread is inaccessible |
| `400 Bad Request` | Model validation errors, anti-forgery failure (MVC returns 400), chat JSON validation/cursor errors, extraction pagination errors |
| `401 Unauthorized` | Service-to-service API-key failures on IDS (`X-Ids-Api-Key`) and the extraction endpoint (`X-Ids-Service-Key`); not typical for browser MVC pages because cookie auth redirects |
| `403 Forbidden` | Chat AJAX `Send`/`Messages` when `ChatAccessPolicy` denies access; cookie auth `Forbid()` redirects non-AJAX requests to `/Account/AccessDenied` |
| `404 Not Found` | Unknown routes, missing chat conversation/message/attachment (JSON or text depending on endpoint) |
| `413 Payload Too Large` | Kestrel rejects request bodies above the 55 MB limit |
| `429 Too Many Requests` | Extraction endpoint after repeated failed auth (`Retry-After: 300`); handled defensively by C# clients if IDS/proxy returns 429 |
| `503 Service Unavailable` | IDS returns 503 when its API key is unconfigured; extraction API returns 503 when its service key is unconfigured; C# clients map 503 to unavailable messages |

> **401 vs 403 in this app:** Browser-facing MVC uses cookie authentication, so an unauthenticated page request normally becomes a **302 redirect to `/Account/Login`**, and an authenticated user without the required role becomes a **302 redirect to `/Account/AccessDenied`**. The chat Ajax endpoints and attachment download behave differently: Ajax `Send`/`Messages` explicitly return JSON with `403` when policy denies access; `Attachment` calls `Forbid()`, which is a 302 to `/Account/AccessDenied` for normal browser navigation. Service-to-service APIs (`X-Ids-*` keys) return real `401`/`503` JSON.

### 3.4 Cookie authentication and sessions

- **Scheme:** `CookieAuthenticationDefaults.AuthenticationScheme` (cookies, not JWT/bearer tokens).
- **Cookie name:** `GlassDesk.SessionAuth`; ASP.NET Core Data Protection signs and encrypts the ticket.
- **Flags/options configured:** `HttpOnly = true` (JavaScript cannot read it, reducing XSS impact), `SameSite = Lax` (sent on same-site requests and top-level GET navigation, reducing CSRF from cross-site POSTs), `SlidingExpiration = true`, `ExpireTimeSpan = 8 hours`. `SecurePolicy` is not overridden, so ASP.NET Core's `SameAsRequest` default applies — the cookie is marked `Secure` when issued over HTTPS and not when using plain HTTP localhost.
- **Paths:** `LoginPath = /Account/Login`, `LogoutPath = /Account/Logout`, `AccessDeniedPath = /Account/AccessDenied`.
- **Claims issued at login:** `NameIdentifier` (user id), `Name` (full name), `Email`, `Role`, `DepartmentId`, `DepartmentName`.
- **Per-request principal validation:** `OnValidatePrincipal` calls `IAdminStaffService.IsPrincipalStillValidAsync(...)`. If the account was deactivated, deleted, or role/department changed, the principal is rejected and signed out.
- **Login endpoint:** `POST /Account/Login` is `[ValidateAntiForgeryToken]`, validates the selected Citizen vs Staff account type, issues the cookie, and redirects by role (Citizen → `/Citizen/MyComplaints`, Verification → `/Verification/Queue`, Department → `/Department/Queue`, Supervisor/Admin → respective dashboards).
- **Logout:** `POST /Account/Logout` with anti-forgery token calls `SignOutAsync` and removes the cookie.
- **Login throttling:** per `(RemoteIpAddress, normalized email)`, **5 failed attempts** count toward a **15-minute lockout**; the failure counter has a **10-minute** window and is cleared on successful login. Stored in `IMemoryCache` (single process, not shared across web farm nodes).
- **No bearer tokens or refresh tokens** are issued to browsers.

### 3.5 Anti-forgery / CSRF protection

- Razor `<form asp-action=... method="post">` automatically emits a hidden `__RequestVerificationToken` field; the framework also manages the paired anti-forgery cookie.
- POST actions are protected with `[ValidateAntiForgeryToken]`: login, logout, complaint workflow forms, `/Chat/Start`, `/Chat/Send`.
- Chat's JavaScript submits the form via `new FormData(form)`, so the hidden token is included automatically in the multipart body. The request also sends `X-Requested-With: XMLHttpRequest` and `Accept: application/json`, but the token is validated by MVC before the action runs.
- Missing or invalid tokens produce **HTTP 400**; the smoke test confirmed a `Send` request without the token returned `400`.
- Tokens are tied to the authenticated user's session; session expiry or token rotation requires reloading the page to obtain a fresh token (chat JS treats redirected/non-JSON responses as session expiry and redirects to sign-in).

### 3.6 Static assets and offline LAN readiness

- All CSS/JS is served locally from `src/GlassDesk.Web/wwwroot`:
  - custom: `css/site.css`, `js/site.js`, `js/access.js`, `js/chat.js`
  - bundled libraries: `lib/bootstrap`, `lib/chartjs/chart.umd.min.js`, `lib/jquery`, `lib/jquery-validation`, `lib/jquery-validation-unobtrusive`
- Razor views contain **no external CDN/URLs** (verified by searching `.cshtml` files for `http://`, `https://`, `//cdn`, and `integrity=`).
- Static files are public and cache-busted with `asp-append-version`; protected evidence/attachments are **never** placed under `wwwroot` and are served only through authorized MVC actions.
- Result: on an isolated LAN without internet access, the UI, charts, and chat still work as long as the server host is reachable. The only network peers required are the web server (and optionally MongoDB/IDS/evidence host if separated).

### 3.7 Public lookup throttling (no login required)

`GET /Home/Track?id=...` calls `PublicLookupService.LookupByPublicIdAsync(publicId, clientIp)`. The service enforces a per-IP limit of **30 lookup attempts per fixed one-minute bucket** (`pub_lookup_rl_{ip}_{minuteBucket}` in `IMemoryCache`, cached for 2 minutes). Exceeding it shows: “Too many public lookup requests from your address. Please wait a minute and try again.” Public IDs must match the server-side pattern `GD-YYYYMMDD-XXXX` and are normalized to uppercase. This route is anonymous; no cookies are required beyond normal site use.

---

## 4. Case Chat Networking (New Feature)

### 4.1 Participants, scope, and authorization

**One conversation per complaint.** `chatConversations` has a unique index on `ComplaintId` (`ux_chat_conversations_complaint`); `GetOrCreateConversationAsync` is idempotent and handles concurrent creation races by re-reading the existing conversation if a duplicate-key error occurs.

`ChatAccessPolicy.CanAccess(...)` is the single authorization gate used by search scoping, opening a conversation, sending, polling, and attachment downloads:

| Role | Allowed complaints | Additional rule |
|---|---|---|
| **Citizen** | Only complaints where `Complaint.CitizenId == claims.NameIdentifier` | Cannot search other citizens; can start chat from own complaint list |
| **Verification Officer** | Any complaint whose `Status` is `Submitted`, `UnderVerification`, or `AwaitingCitizenInformation` | Can search all citizens/cases by credentials while the complaint is in verification triage; loses access once it leaves those statuses |
| **Department Officer** | Only complaints where `Complaint.AssignedDepartmentId == claims.DepartmentId` | Officer must have a department; can search only within this scope (search results are ANDed with the accessible filter) |
| Supervisor / Administrator | **No chat access** (no nav link; `[Authorize(Roles = "Citizen,VerificationOfficer,DepartmentOfficer")]` on the controller) | — |

**Credential search for officers:** `GET /Chat?q=...` accepts `q` (2–120 chars) and matches, case-insensitively with regex-escaped input:
- `CitizenEmail` (substring)
- `CitizenFullName` (substring)
- `PublicComplaintId` (substring)
- `CitizenId` (exact match)

The text filter is wrapped in `AND` with the role's accessible-complaint filter, limited to 30 results. A Department Officer searching for a case not assigned to their department gets **0 results**, and direct requests to that conversation/attachment are denied (verified in live smoke testing).

### 4.2 Chat endpoint map

| Endpoint | Method | Request format | Response | Notes |
|---|---|---|---|---|
| `/Chat` | `GET` | Query `q` optional | HTML page (Razor) | Inbox + search results + startable cases; layout includes role-based “Case Chat” nav for the three chat roles |
| `/Chat/Start` | `POST` | `application/x-www-form-urlencoded` with `complaintId` + `__RequestVerificationToken` | `302` redirect to `/Chat/Conversation/{id}` (or back to `/Chat` with TempData on failure) | Idempotent get-or-create; PRG |
| `/Chat/Conversation/{id}` | `GET` | Route id (conversation ObjectId) | HTML thread page or `302` back to `/Chat` if denied/not found | Initial messages rendered server-side; chat.js hydrates |
| `/Chat/Send` | `POST` | `multipart/form-data`: `conversationId`, `body` (optional text ≤ 2000 chars), `files` (0–5 supported evidence files), `__RequestVerificationToken` | **AJAX:** JSON `{success:true,message:{...}}`; errors JSON `{success:false,error}` with 400/403/404. **Non-AJAX:** PRG `302` to conversation page. | AJAX detected by `X-Requested-With: XMLHttpRequest` or `Accept: application/json`. Requires either non-empty body or ≥ 1 file. Size limits 55 MB request, 5 files × 10 MB. |
| `/Chat/Messages` | `GET` | Query `conversationId`, optional `after` (last seen message ObjectId) | JSON `{success:true,messages:[...]}`; `{success:false,error}` with 400/403/404 | Polling endpoint; invalid `after` ObjectId → 400 “Invalid message cursor.”; marks messages read for the viewer |
| `/Chat/Attachment/{id}` | `GET` | Attachment ObjectId | File stream (`Content-Type` = validated MIME, `Content-Disposition: attachment`), `X-Content-Type-Options: nosniff` | Authorization rechecks conversation → complaint → policy; 404 if not found/unreadable; 403 (redirect for browser) if unauthorized |

All `ChatController` actions carry `[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]`, so browser/proxy caching is disabled for chat pages, JSON, and downloads.

### 4.3 Starting a chat: sequence

```mermaid
sequenceDiagram
    participant B as Browser (Citizen)
    participant W as GlassDesk.Web (Kestrel)
    participant M as MongoDB

    B->>W: GET /Account/Login
    W-->>B: HTML + anti-forgery field/cookie
    B->>W: POST /Account/Login (email, password, token)
    W->>M: Find user by normalized email
    W-->>B: Set-Cookie GlassDesk.SessionAuth + 302 /Citizen/MyComplaints
    B->>W: GET /Chat
    W->>M: Read accessible complaints + conversations + unread counts
    W-->>B: HTML inbox + startable cases (hidden anti-forgery tokens)
    B->>W: POST /Chat/Start (complaintId, token)
    W->>M: GetOrCreate conversation (unique index on ComplaintId)
    W-->>B: 302 /Chat/Conversation/{id}
    B->>W: GET /Chat/Conversation/{id}
    W->>M: Read complaint, messages, attachments; mark read
    W-->>B: HTML thread + chat.js
```

For an officer, the first step in the flow above is `/Chat?q=<email|name|reference|citizenId>`; the server filters matches through `BuildAccessibleComplaintFilter(actor)`, then renders either an “Open Chat” link (existing conversation) or a “Start Chat” form (hidden `complaintId` + anti-forgery token).

### 4.4 Sending a message with evidence: sequence

```mermaid
sequenceDiagram
    participant C as Browser (chat.js)
    participant W as GlassDesk.Web (Kestrel)
    participant M as MongoDB
    participant F as Protected Storage (local disk, outside wwwroot)

    C->>W: POST /Chat/Send<br/>multipart/form-data (token, conversationId, body, files)<br/>Accept: application/json, X-Requested-With: XMLHttpRequest
    W->>W: Cookie auth + anti-forgery + role
    W->>M: Load conversation → complaint; ChatAccessPolicy check
    W->>W: Validate body length + file count/size/ext + magic bytes
    W->>F: Save file(s) as GUID.ext (write stream, compute SHA-256)
    W->>M: Insert message + attachment metadata; update conversation preview/timestamps
    W-->>C: 200 JSON {success:true, message:{id, body, attachments:[...]}}
    C->>C: appendMessages (dedupe by message id); form.reset(); schedule poll in 1.2 s
```

**Example AJAX request (illustrative, values redacted/synthetic):**

```http
POST /Chat/Send HTTP/1.1
Host: localhost:5278
Cookie: GlassDesk.SessionAuth=<encrypted-ticket>; .AspNetCore.Antiforgery.<id>=<token>
Accept: application/json
X-Requested-With: XMLHttpRequest
Content-Type: multipart/form-data; boundary=----WebKitFormBoundaryExample

------WebKitFormBoundaryExample
Content-Disposition: form-data; name="conversationId"

665f0c1a2b3c4d5e6f708192
------WebKitFormBoundaryExample
Content-Disposition: form-data; name="body"

Hello from the smoke test. Please review the attached evidence.
------WebKitFormBoundaryExample
Content-Disposition: form-data; name="files"; filename="photo.png"
Content-Type: image/png

<binary PNG bytes>
------WebKitFormBoundaryExample
Content-Disposition: form-data; name="files"; filename="report.pdf"
Content-Type: application/pdf

<binary PDF bytes>
------WebKitFormBoundaryExample
Content-Disposition: form-data; name="__RequestVerificationToken"

<anti-forgery token>
------WebKitFormBoundaryExample--
```

**Example JSON response (matching the smoke-test shape):**

```json
{
  "success": true,
  "message": {
    "id": "665f0c2b2b3c4d5e6f708193",
    "senderUserId": "665f0b002b3c4d5e6f708180",
    "senderName": "Demo Citizen Ahmed",
    "senderRole": 1,
    "senderRoleLabel": "Citizen",
    "body": "Hello from the smoke test. Please review the attached evidence.",
    "createdAtUtc": "2026-12-26T03:32:31.5185322Z",
    "createdAtDisplay": "Dec 26, 03:32 UTC",
    "isOwnMessage": true,
    "attachments": [
      {
        "id": "665f0c2b2b3c4d5e6f708194",
        "originalFileName": "photo.png",
        "contentType": "image/png",
        "formattedFileSize": "67 B",
        "downloadUrl": "/Chat/Attachment/665f0c2b2b3c4d5e6f708194"
      }
    ]
  }
}
```

**Why `multipart/form-data`?** It carries text fields and binary files together in one request without base64 expansion, with a boundary separating parts. HTML form URL encoding cannot carry arbitrary binary file bytes. The `FormData(form)` in `chat.js` includes the hidden anti-forgery input alongside the `files` and `body` fields.

**AJAX vs PRG:** `ChatController.Send` checks `IsAjaxRequest()` (`X-Requested-With: XMLHttpRequest` OR `Accept` containing `application/json`). AJAX gets JSON; a plain form POST (e.g. with JavaScript disabled/older browser) gets TempData feedback and a `302` redirect to the conversation page. Failure mapping for JSON: error starting with “Unauthorized” → `403`, error containing “not found” → `404`, all other validation errors → `400`.

**File validation and storage:**
- Allowed extensions/MIME: `.jpg`/`.jpeg` → `image/jpeg`, `.png` → `image/png`, `.webp` → `image/webp`, `.pdf` → `application/pdf`.
- Rules shared with complaint evidence via `ProtectedFileValidation`: non-empty, ≤ 10 MB per file, ≤ 5 files per message, valid display filename (sanitized; max 120 chars; path components removed), extension allow-list, and **magic-byte signature check** (JPEG `FF D8 FF`, PNG signature, RIFF/WEBP, `%PDF-`). Content-Type is derived from the verified extension, not trusted from the browser.
- Files are stored by `LocalProtectedEvidenceStorage` under `evidence/<complaintId>/<GUID><ext>`, which is outside `wwwroot`; the constructor refuses a root inside `wwwroot`, and path resolution blocks `..`, rooted paths, and NUL bytes. Metadata (`ChatAttachment`) stores the relative storage path, original filename, MIME, size, uploader, timestamps.
- The only way for a browser to read an attachment is the authorized `/Chat/Attachment/{id}` action.

### 4.5 Polling protocol (`fetch` short polling)

Case chat deliberately uses **HTTP polling**, not WebSocket/SignalR/SSE:

1. On page load, the Razor view renders existing messages as `<article data-message-id="...">` and `chat.js` seeds `seenIds` and `lastMessageId` from them. It reads config from `data-*` attributes on `#chatThread` (`conversationId`, `sendUrl`, `messagesUrl`, `maxLength=2000`, `maxFiles=5`, `maxFileSize=10485760`, allowed extensions).
2. Every **3 seconds** (or after **1.2 s** following a successful send, or immediately on manual refresh / tab becoming visible / browser `online` event) it issues:

```http
GET /Chat/Messages?conversationId=665f0c1a2b3c4d5e6f708192&after=665f0c2b2b3c4d5e6f708193 HTTP/1.1
Host: localhost:5278
Accept: application/json
X-Requested-With: XMLHttpRequest
Cookie: GlassDesk.SessionAuth=<encrypted-ticket>
```

3. On page load, `chat.js` seeds `lastMessageId` from the highest rendered message ID, so the first poll includes `after=<highest rendered ObjectId>` when messages were rendered. If the conversation had no rendered messages, `after` is omitted and the server returns the thread's messages. The server validates `after` is a valid ObjectId, loads messages with `Id > after` ordered chronologically, marks them read for the current viewer, and returns them as JSON.
4. Response:

```json
{
  "success": true,
  "messages": [
    {
      "id": "665f0c3c2b3c4d5e6f708195",
      "senderUserId": "665f0b002b3c4d5e6f708181",
      "senderName": "Chief Verification Officer",
      "senderRole": 2,
      "senderRoleLabel": "Verification Officer",
      "body": "Verification officer here. Evidence received, reviewing now.",
      "createdAtUtc": "2026-12-26T03:33:00.183Z",
      "createdAtDisplay": "Dec 26, 03:33 UTC",
      "isOwnMessage": false,
      "attachments": []
    }
  ]
}
```

5. `appendMessages` ignores IDs already in `seenIds` (dedupe), updates `lastMessageId` to the highest ObjectId string, creates DOM nodes with `document.createElement` and `textContent` (no `innerHTML` of message content — XSS-safe), and auto-scrolls only if the user is near the bottom (or force-scrolls on initial load / own send).
6. If the response is redirected (`response.redirected`, e.g. cookie expired and cookie middleware returned a 302 to login, which `fetch` followed), JS sets “Session expired. Redirecting to sign in…” and navigates to the final URL. Poll errors (`!response.ok`, `success:false`, network failure) increment `pollFailures`; polling backs off to **3 s × failures capped at 15 s**. On the next successful poll the status resets to live.
7. Polling is skipped while `document.hidden`; it resumes on `visibilitychange` (tab visible). `window` `online` triggers an immediate poll; `offline` shows “You are offline…”. While a poll is in flight, no duplicate concurrent poll is started (`polling` flag). `pollTimer` is cleared and rescheduled after each poll.
8. Sending uses a `sending` lock: the Send button is disabled and shows “Sending…”, preventing double-submit. On failure the form is **not** reset, so the user can retry manually; there is no automatic resend queue. If the network drops mid-request, the fetch rejects and the error/offline status is shown.

**Trade-offs of polling:** simple, works over plain HTTP/HTTPS through firewalls and proxies, no sticky connections, easy to verify with `curl`; but adds latency up to roughly the polling interval, generates periodic GET requests per open conversation, and does not scale as efficiently as push. See future work for WebSocket/SignalR.

### 4.6 Downloading an attachment: sequence and headers

```mermaid
sequenceDiagram
    participant O as Browser (any authorized participant)
    participant W as GlassDesk.Web
    participant M as MongoDB
    participant F as Protected Storage

    O->>W: GET /Chat/Attachment/{attachmentId} (Cookie)
    W->>M: Find attachment by id
    alt not found
        W-->>O: 404
    else found
        W->>M: Find conversation → complaint
        W->>W: ChatAccessPolicy(complaint, role, userId, departmentId)
        alt denied
            W-->>O: Forbid → 302 /Account/AccessDenied (non-AJAX)
        else allowed
            W->>F: OpenRead(relativeStoragePath)
            F-->>W: File stream
            W-->>O: 200 File<br/>Content-Type: image/png<br/>Content-Disposition: attachment; filename="smoke.png"<br/>X-Content-Type-Options: nosniff
        end
    end
```

Live smoke verification observed `200 OK`, `Content-Type: image/png`, `Content-Disposition: attachment; filename=smoke.png; filename*=UTF-8''smoke.png`, `X-Content-Type-Options: nosniff`, 67 bytes for a 1×1 PNG. A Department Officer whose department was not assigned got `302` to `/Account/AccessDenied?ReturnUrl=%2FChat%2FAttachment%2F...`. Marking attachments as downloads plus `nosniff` prevents inline browser rendering/type sniffing of uploaded files.

### 4.7 Chat client error and offline handling

| Situation | Client detection | User-visible behavior |
|---|---|---|
| Server unreachable / browser offline on send | `fetch` rejects | “Network error: could not reach GlassDesk. Check your connection and try again.” Form content preserved; status shows offline/connection lost |
| Poll fails once | `!response.ok` or JSON `success:false` or network error | “Live update check failed. Retrying…” |
| Poll fails repeatedly | `pollFailures >= 2` | “Connection interrupted. Retrying automatically…”; delay grows to max 15 s |
| Connection restored | `window` `online` event | Immediate poll; “Network restored. Checking for new messages…” |
| Session expired / redirected | `response.redirected` (send or poll) | Status text + `window.location.href = response.url` to sign-in |
| Validation failure (`400`) | JSON `{success:false,error}` | Error banner shows server message (e.g. unsupported file type, too many files) |
| Unauthorized (`403`) | JSON error | “You are not authorized to send a message in this conversation.” or server message |
| Not found (`404`) | JSON error | “This conversation no longer exists.” |
| Tab hidden | `document.hidden` | Polls pause; resume on visibility |
| Browser offline/online events | `navigator`/window events | Status-only message; Send attempt still allowed but fetch fails cleanly |

---

## 5. GlassDesk.Web ↔ MongoDB (Wire Protocol)

### 5.1 Connection and data access

- `MongoDbSettings` comes from `appsettings.json`: `ConnectionString = mongodb://localhost:27017`, `DatabaseName = glassdeskdb`. `Program.cs` registers `GlassDeskDbContext` as a singleton; its constructor creates one `MongoClient` and obtains the database. The official MongoDB C# driver manages TCP connections, a connection pool, server monitoring/heartbeat, automatic retryable reads/writes where eligible, and BSON serialization.
- Collections used: `users`, `departments`, `categories`, `complaints`, `complaintActions`, `notifications`, `evidenceAttachments`, `complaintFeedback`, `slaSettings`, `systemAuditLogs`, `chatConversations`, `chatMessages`, `chatAttachments`.
- All database operations are asynchronous driver calls (`Find(...).ToListAsync`, `InsertOneAsync`, `UpdateOneAsync`, index creation). The database is only reachable by `GlassDesk.Web`; the browser and the Python IDS never connect to MongoDB.

### 5.2 Protocol explanation

MongoDB uses the **MongoDB Wire Protocol** over TCP port 27017. The driver sends BSON-encoded command messages (modern driver uses `OP_MSG` for commands after the initial handshake; the handshake uses `hello`/`isMaster` commands) such as:

```json
{ "find": "chatMessages",
  "filter": { "ConversationId": "665f0c1a2b3c4d5e6f708192", "_id": { "$gt": { "$oid": "665f0c2b2b3c4d5e6f708193" } } },
  "sort": { "_id": 1 } }
```

The server responds with a BSON document containing `cursor.firstBatch`, `ok: 1`, etc. The C# driver maps documents to entity classes (`ChatConversation`, `ChatMessage`, etc.) using property names/attributes. This is a binary, stateful, connection-oriented protocol over TCP, quite different from the text-based request/response HTTP used by browsers and services.

### 5.3 Indexes relevant to chat and extraction

`GlassDeskDbContext.EnsureIndexesAsync()` creates indexes at seed time. Key indexes include:

| Collection | Index | Purpose |
|---|---|---|
| `complaints` | `ux_complaints_public_id` (unique) | Public reference lookup |
| `complaints` | `ix_complaints_citizen_created`, `ix_complaints_status_dept` | Citizen/chat scope filters, department queues |
| `complaints` | `ix_complaints_extract_created_pubid`, `ix_complaints_extract_updated_pubid` | Keyset pagination for extraction API |
| `chatConversations` | `ux_chat_conversations_complaint` (**unique**) | Exactly one conversation per complaint; concurrency safety |
| `chatConversations` | `ix_chat_conversations_updated`, `ix_chat_conversations_citizen_updated` | Inbox sorting/listing |
| `chatMessages` | `ix_chat_messages_conversation_id` (`ConversationId`, `_id`) | Thread load and `after` cursor polling |
| `chatMessages` | `ix_chat_messages_unread_citizen`, `ix_chat_messages_unread_staff` | Unread counts by sender role/read timestamp |
| `chatAttachments` | `ix_chat_attachments_message`, `ix_chat_attachments_conversation` | Attachment lookup and metadata listing |

Other collections (`users`, `notifications`, `evidenceAttachments`, `complaintActions`, `systemAuditLogs`, etc.) have their own indexes defined in the same method.

### 5.4 Security and network notes

- Default local connection string has **no authentication, no TLS, and binds localhost** — appropriate only for local development. For a multi-host/real deployment, configure MongoDB authentication (`authSource`, credentials), TLS, bind IP/firewall rules so port 27017 is reachable only from the web host.
- If MongoDB is unreachable at startup, `Program.cs` wraps seeding/storage initialization in try/catch and logs the error rather than crashing; however request-time data operations still need MongoDB, so pages will fail until it returns. There is no in-memory database fallback or offline write queue.
- Large chat queries are bounded by indexes and limits: inbox/search reads at most the accessible complaints and 30 results; messages load by conversation/`after` cursor; attachment metadata loads per message.

---

## 6. GlassDesk.Web → GlassDesk.IDS (REST with API Key)

### 6.1 Service process and transport

- `GlassDesk.IDS` runs separately with Uvicorn: `uvicorn app.main:app --host 127.0.0.1 --port 8001 --reload` (default `IDS_HOST=127.0.0.1`, `IDS_PORT=8001`). It speaks **HTTP/1.1** (FastAPI/Starlette/Uvicorn) over TCP; there is no TLS configured in Uvicorn by default, so the default link is plaintext HTTP over loopback.
- The browser never calls the IDS directly: all calls are server-side from `GlassDesk.Web` using typed `HttpClient`s, keeping the API key off the client side. There is no CORS middleware.
- Middleware in `app/main.py` adds `X-Content-Type-Options: nosniff` to every response, and `Cache-Control: no-store` to responses whose path starts with `/api/`.
- The service reads local curated analytics data files for reports/predictions and has **no MongoDB driver/credentials**. The outbound extraction client is described in [Section 7](#7-glassdeskids--glassdeskweb-extraction-api).

### 6.2 Endpoint catalogue

| Method | Path | Auth | Purpose / notes |
|---|---|---|---|
| `GET` | `/` | Public | Service banner JSON: service name, version, links to health/analytics/predictions |
| `GET` | `/health` | Public | Alias for health status |
| `GET` | `/api/v1/health` | Public | Health/readiness: status, service, version, environment, timestamp, booleans `inbound_auth_configured`, `csharp_extractor_configured` (never secrets) |
| `GET` | `/api/v1/health/auth-check` | `X-Ids-Api-Key` | Returns `{status:"authenticated"}` when key is valid |
| `GET` | `/api/v1/analytics/report` | `X-Ids-Api-Key` | Descriptive analytics report. Query params: `dataset` (`real` default or `synthetic`), optional `from_utc`, `to_utc`, `as_of_utc` (ISO datetimes), `department_id`, `min_sample_threshold` (default from service, 1–100). Validation: `from_utc > to_utc` → 400 |
| `POST` | `/api/v1/predictions/demand` | `X-Ids-Api-Key` | Demand forecast; JSON request/response |
| `POST` | `/api/v1/predictions/delay-risk` | `X-Ids-Api-Key` | SLA delay-risk prediction; JSON |
| `POST` | `/api/v1/predictions/department-performance` | `X-Ids-Api-Key` | Department performance projection; JSON |
| `POST` | `/api/v1/predictions/hotspots` | `X-Ids-Api-Key` | Hotspot forecast (privacy suppression k≥5); JSON |
| `/docs`, `/redoc` | `GET` | Public | Swagger UI / ReDoc only when `IDS_ENVIRONMENT=development`; disabled otherwise. FastAPI's default `/openapi.json` is not explicitly disabled by the code |

`X-Ids-Api-Key` validation (`app/core/security.py`):
- If `IDS_API_KEY` is empty → **503** “IDS API key is not configured” (fail closed).
- Header missing / duplicated / blank / invalid → **401**.
- Comparison uses SHA-256 digests of configured and provided keys with `hmac.compare_digest` (constant-time on fixed-size digests, avoiding a length/timing side channel).
- Secrets are never logged; only failure reasons and header names are logged.

### 6.3 C# typed `HttpClient`s

`Program.cs` registers both clients via `AddHttpClient<IIdsAnalyticsClient, IdsAnalyticsClient>()` and `AddHttpClient<IIdsPredictionClient, IdsPredictionClient>()`. Both receive the same configured `IdsAnalyticsClientSettings`:

- `BaseUrl` default `http://127.0.0.1:8001`
- `ApiKey` (configured via User Secrets/environment/JSON; must not be blank; if blank the clients fail closed without making a request)
- `TimeoutSeconds` default `15`

Because `AddHttpClient` is configured without a custom primary handler or `Timeout`, `IHttpClientFactory` supplies pooled handlers and the default `HttpClient.Timeout` of **100 seconds**. Absolute request URIs are constructed from `BaseUrl` and the endpoint path; `Accept: application/json` is sent; `X-Ids-Api-Key` is attached per request; `HttpCompletionOption.ResponseHeadersRead` means the timeout/cancellation token also governs body reading.

**Analytics client (`IdsAnalyticsClient.GetDescriptiveReportAsync`):**
- Builds `GET {base}/api/v1/analytics/report?...` with `Uri.EscapeDataString` on all query values (dataset, ISO-8601 `O` timestamps, department ID, min sample threshold).
- Serializes the response stream with `System.Text.Json` into `IdsAnalyticsReportDto`.
- **Timeout nuance:** `IdsAnalyticsClient` reads `IdsAnalyticsClientSettings` for `BaseUrl`, `ApiKey`, but does **not** create a timeout token from `TimeoutSeconds`; it relies on the default `HttpClient` timeout (100 s) and the caller's cancellation token. Prediction client does enforce the setting (below). This matches the current source code and is documented here so the project does not overclaim a 15 s timeout for descriptive analytics.

**Prediction client (`IdsPredictionClient.PostPredictionAsync`):**
- Endpoints: `/api/v1/predictions/demand`, `/delay-risk`, `/department-performance`, `/hotspots`.
- Sends `POST` with JSON body (`StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")`) and `X-Ids-Api-Key`.
- Creates a linked `CancellationTokenSource` and calls `CancelAfter(TimeSpan.FromSeconds(clampedTimeout))`, where `clampedTimeout = Math.Clamp(TimeoutSeconds > 0 ? TimeoutSeconds : 15, 1, 300)`. The token is used for `SendAsync` and for reading/deserializing the response body.

**Response handling table (both clients):**

| Upstream condition | Analytics client result | Prediction client result |
|---|---|---|
| `2xx` | Deserialize `IdsAnalyticsReportDto`; null/empty body → failure “empty response” | Deserialize DTO; null → failure; malformed JSON (`JsonException`) → “malformed or invalid response payload” |
| `400` / `422` | Failure `Analytics validation error: <body>` (logs status) | Failure `Predictive request validation failed (HTTP …)` |
| `401` | Failure `Unauthorized: Analytics service rejected X-Ids-Api-Key.` | Failure `Unauthorized: Predictive service rejected X-Ids-Api-Key.` |
| `429` | Failure `Too Many Requests: Analytics service rate limit reached…` | Failure `Too Many Requests: Predictive service rate limit reached…` |
| `503` | Failure `Service Unavailable: Python analytics microservice is unconfigured or unavailable.` | Failure `Service Unavailable: … offline.` |
| Other non-success | Failure `Analytics service failed with HTTP {status}.` | Failure `Predictive service returned HTTP {status}…` |
| Caller cancellation | Rethrows `OperationCanceledException` when the caller token is cancelled | Rethrows |
| Timeout | `TaskCanceledException` caught → failure `Analytics service request timed out.` (browser default HttpClient timeout unless caller cancels) | `OperationCanceledException` not from caller → failure `Service Unavailable: Predictive service request timed out.` (logs timeout seconds) |
| Network failure (`HttpRequestException`, connection refused, DNS, etc.) | Failure `Analytics service network error: <message>` | Failure `Service Unavailable: Python IDS predictive service is offline or unreachable.` |
| Malformed JSON | Not explicitly caught in `IdsAnalyticsClient` (would propagate unless orchestration handles) | Caught `JsonException` → graceful failure |

`WorkflowResult.Fail(...)` is orchestrated by `AnalyticsOrchestrationService` / `PredictiveAnalyticsService` and rendered as a degraded/error state in the dashboard views; it does not crash the page. Calls are made at request time when a user opens Analytics/Predictions (no background polling of IDS, no automatic retries, no circuit breaker, no caching of IDS responses beyond page rendering).

**Example request/response (illustrative):**

```http
GET /api/v1/analytics/report?dataset=real&department_id=665f00012b3c4d5e6f708190 HTTP/1.1
Host: 127.0.0.1:8001
Accept: application/json
X-Ids-Api-Key: <shared-inbound-key>
```

```http
POST /api/v1/predictions/demand HTTP/1.1
Host: 127.0.0.1:8001
Accept: application/json
Content-Type: application/json
X-Ids-Api-Key: <shared-inbound-key>

{ "department_id": "665f00012b3c4d5e6f708190", "horizon_days": 7 }
```

```json
HTTP/1.1 200 OK
Content-Type: application/json
X-Content-Type-Options: nosniff
Cache-Control: no-store

{ "status": "ok", "generated_at_utc": "2026-12-26T03:40:00Z", "...": "report or forecast fields" }
```

(The DTO field names are defined by `IdsAnalyticsReportDto` / prediction DTOs and matching Pydantic schemas; this example focuses on the transport envelope.)

### 6.4 IDS authentication failure examples

```http
GET /api/v1/health/auth-check HTTP/1.1
Host: 127.0.0.1:8001
# no X-Ids-Api-Key
```

→ `401 Unauthorized` with FastAPI JSON `{"detail":"Unauthorized: Missing X-Ids-Api-Key header."}`

With a valid key → `200 OK` `{"status":"authenticated","service":"GlassDesk.IDS","timestamp_utc":"..."}`

With `IDS_API_KEY` unset/blank → `503 Service Unavailable` `{"detail":"Service Unavailable: IDS API key is not configured."}`

---

## 7. GlassDesk.IDS → GlassDesk.Web (Extraction API)

### 7.1 Purpose and architecture

The Python IDS must obtain anonymized operational complaint data without direct MongoDB access. `GlassDesk.Web` exposes a read-only internal extraction endpoint protected by a shared service key; `GlassDesk.IDS` contains `ExtractorClient` (synchronous `httpx.Client`) to call it and validate the response with Pydantic schemas (`AnalyticsExtractResponse`).

> **Current wiring note:** In this repository, the FastAPI analytics/prediction routes serve data from local curated files; `ExtractorClient` is the outbound integration component used for ETL/extraction (and exercised extensively by `GlassDesk.IDS/tests/test_etl_pipeline.py`, 21 references). It is not called on every web API request. The network contract below is still implemented end-to-end and is the only sanctioned Python-to-C# data path.

### 7.2 C# extraction endpoint

Route: `GET /api/internal/v1/analytics-extract` — `InternalAnalyticsController` (`[ApiController]`, `[AllowAnonymous]` at the framework auth layer, protected by custom header validation inside the action, `[ResponseCache(NoStore = true, Location = None)]`).

Query parameters: `page` (default 1, must be ≥ 1), `pageSize` (default 100, allowed 1–500), optional `updatedSinceUtc`, `snapshotUpperBoundUtc`, `afterUpdatedAtUtc`, `afterCreatedAtUtc`, `afterPublicComplaintId` (keyset/snapshot cursors used by the Python client for consistent pagination).

Processing order in the action:

1. **Server config check:** if `IdsExtractionSettings:ServiceApiKey` is blank → `503` JSON `{error:"Service Unavailable: Analytics extraction service key is not configured."}` (fail closed).
2. **Per-IP failed-auth rate limit:** key `ids_extract_auth_fail:{RemoteIpAddress}` in `IMemoryCache`. If the count is already ≥ **10** failures within the **5-minute** window → `429 Too Many Requests` with header `Retry-After: 300` and JSON error. Note this check runs before header validation.
3. **Header checks:** `X-Ids-Service-Key` must be present exactly once and non-blank. Missing, duplicated (multiple header values), blank → record failure → `401 Unauthorized` JSON with a specific error.
4. **Constant-time compare:** SHA-256 hashes of configured and provided keys compared with `CryptographicOperations.FixedTimeEquals` (fixed-size 32-byte comparison; avoids leaking key length/timing). Mismatch → record failure → `401 Unauthorized`.
5. **Success:** remove the failure counter for that IP.
6. **Pagination validation:** `page < 1` or `pageSize outside 1..500` → `400 Bad Request` JSON.
7. **Extraction service:** `IAnalyticsExtractionService.ExtractAnonymizedBatchAsync(...)` reads MongoDB and produces an anonymized batch (title, description, internal notes, citizen PII, staff identities, evidence paths, coordinates excluded; snapshot/keyset pagination support). Failure → `400 Bad Request` JSON with error.
8. **Success:** `200 OK` JSON batch, response header `X-Content-Type-Options: nosniff`, no-store caching from the `[ResponseCache]` attribute.

**Example (normalized, illustrative):**

```http
GET /api/internal/v1/analytics-extract?page=1&pageSize=100 HTTP/1.1
Host: localhost:7045
Accept: application/json
X-Ids-Service-Key: <shared-extraction-key>
```

```json
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8
Cache-Control: no-store, no-cache
Pragma: no-cache
X-Content-Type-Options: nosniff

{
  "schemaVersion": "1.0.0",
  "extractedAtUtc": "2026-12-26T03:40:00Z",
  "page": 1,
  "pageSize": 100,
  "totalPages": 3,
  "totalComplaints": 250,
  "activeSlaPolicy": { "...": "SLA policy snapshot fields" },
  "departments": [ { "id": "...", "name": "...", "code": "..." } ],
  "categories": [ { "id": "...", "name": "...", "defaultDepartmentId": "..." } ],
  "snapshotUpperBoundUtc": "2026-12-26T03:40:00Z",
  "hasMore": true,
  "nextCursorUpdatedAtUtc": "2026-12-01T10:15:00Z",
  "nextCursorCreatedAtUtc": "2026-12-01T10:15:00Z",
  "nextCursorPublicComplaintId": "GD-20261201-AB12",
  "complaints": [
    {
      "publicComplaintId": "GD-20261201-AB12",
      "categoryName": "Road Damage",
      "status": 6,
      "citizenUrgency": 2,
      "approximateArea": "Johar Town",
      "...": "anonymized operational fields only; no title/PII/notes/evidence paths"
    }
  ]
}
```

Failure examples: missing/blank header → `401 {"error":"Unauthorized: Missing X-Ids-Service-Key header."}`; wrong key → `401 {"error":"Unauthorized: Invalid X-Ids-Service-Key."}`; 11th failure from an IP in 5 minutes → `429 {"error":"Too Many Requests: Repeated authentication failures. Try again later."}` with `Retry-After: 300`; unconfigured server key → `503`; `pageSize=0` → `400`.

### 7.3 Python `ExtractorClient`

`GlassDesk.IDS/app/client/extractor_client.py`:

- **Configuration** (from environment/`.env` via `app/core/config.py`):
  - `CSHARP_API_BASE_URL` default `https://localhost:7045`
  - `CSHARP_EXTRACT_ENDPOINT` default `/api/internal/v1/analytics-extract`
  - `CSHARP_IDS_SERVICE_KEY` (no default; must be configured)
  - `CSHARP_REQUEST_TIMEOUT_SECONDS` default `30.0` (validated > 0 and ≤ 300)
  - `CSHARP_VERIFY_SSL` default `True`
- **Fail closed:** if `CSHARP_API_BASE_URL` or `CSHARP_IDS_SERVICE_KEY` is missing/blank, `_ensure_configured()` raises `ExtractorUnavailableError` before any socket connect.
- **Client construction:** unless a test client is injected, creates a new `httpx.Client(timeout=httpx.Timeout(CSHARP_REQUEST_TIMEOUT_SECONDS), verify=CSHARP_VERIFY_SSL, headers={"User-Agent": "GlassDesk-IDS-ExtractorClient/1.0"})` per call and closes it in `finally`. TLS certificate verification is on by default (`verify=True`), so the ASP.NET Core HTTPS development certificate for `localhost:7045` must be trusted on the machine (e.g. `dotnet dev-certs https --trust`) or the call fails certificate verification (which is caught as an `httpx.RequestError` → `ExtractorUnavailableError`).
- **Request:** `GET {url}` with query params `page`, `pageSize` (default 100), and optional ISO datetimes/cursors; headers `X-Ids-Service-Key: <key>` and `Accept: application/json`.
- **Pagination helpers:**
  - `extract_page(...)`: one page → validated `AnalyticsExtractResponse`.
  - `extract_full_snapshot(page_size=100, max_pages=1000)`: chains pages using `snapshotUpperBoundUtc` plus `afterCreatedAtUtc` + `afterPublicComplaintId` keyset cursor; opens snapshot window on first page; detects duplicate complaint IDs across pages, cursor loops, and refuses to return partial data if `max_pages` is reached while `hasMore` is true.
  - `extract_incremental(updated_since_utc, page_size=100, max_pages=1000)`: same guarantees for records changed since a timestamp using `afterUpdatedAtUtc` + `afterPublicComplaintId`.
- **Response status handling table:**

| Result | Python behavior |
|---|---|
| `200` + valid schema | Return `AnalyticsExtractResponse` |
| `200` + invalid JSON/schema | `ExtractorDataError` (“Invalid extraction response payload…”) |
| `400` | `ExtractorDataError` including server error text |
| `401` | `ExtractorAuthError` |
| `429` | `ExtractorRateLimitError` with parsed integer `Retry-After` if present |
| `503` | `ExtractorUnavailableError` |
| Other status | `ExtractorClientError` with status code |
| `httpx.TimeoutException` | `ExtractorUnavailableError("Extraction request timed out.")` |
| Other `httpx.RequestError` (network, DNS, TLS verification) | `ExtractorUnavailableError` with exception type only (no secrets/payload logging) |
| Missing URL/key | `ExtractorUnavailableError` (fail closed) |

No automatic retry is implemented in `ExtractorClient`; callers decide how to handle these typed errors.

### 7.4 Why HTTPS for the extraction callback?

- Default `CSHARP_API_BASE_URL=https://localhost:7045` matches the `https` launch profile.
- HTTPS protects the shared `X-Ids-Service-Key` header (which would otherwise be readable on the wire if hosts are separated) and the anonymized complaint payload in transit, and authenticates the C# server via its certificate.
- `httpx` does **not** follow redirects by default; `UseHttpsRedirection()` on the web app means the configured URL should point directly at the HTTPS endpoint (`https://localhost:7045`), not at `http://localhost:5278` (which would return a redirect and be treated as an unexpected non-200 status by `ExtractorClient`). If the HTTP launch profile is used for both processes, set `CSHARP_API_BASE_URL=http://localhost:5278` explicitly and accept loopback plaintext for local development only.
- If the web app runs on a different host/port, set `CSHARP_API_BASE_URL` to that HTTPS origin and ensure the certificate hostname matches (e.g. `localhost` vs `127.0.0.1` certificate SAN) and is trusted by the Python process.

### 7.5 Authentication mechanism comparison

| Property | Browser sessions | C# → IDS | IDS → C# extraction |
|---|---|---|---|
| Credential | `GlassDesk.SessionAuth` encrypted cookie ticket | Shared `X-Ids-Api-Key` header | Shared `X-Ids-Service-Key` header |
| Who holds it | Browser (HttpOnly, not readable by JS) | `GlassDesk.Web` configuration only | Python config/`.env` only |
| Transport default | HTTP localhost profile / HTTPS profile | Plain HTTP loopback `127.0.0.1:8001` | HTTPS `localhost:7045` (TLS verified) |
| Missing credential | 302 to `/Account/Login` | IDS 503 if server key unset, else 401 | C# 503 if server key unset, else 401 |
| Invalid credential | Login fails / session cookie rejected by principal revalidation | IDS 401 | C# 401 (constant-time SHA-256 compare) |
| Brute-force protection | 5 failures / 15-min lockout per IP+email | Not in IDS itself (defensive 429 mapping in C# client; deploy behind rate-limited proxy) | 10 failures / 5 min per IP → 429 + `Retry-After: 300` |
| Used by | All HTML/JSON browser routes | `IdsAnalyticsClient`, `IdsPredictionClient` | `ExtractorClient` (ETL/extraction tests) |

---

## 8. End-to-End Flow Diagrams

### 8.1 Analytics dashboard across all tiers

```mermaid
sequenceDiagram
    participant B as Browser
    participant W as GlassDesk.Web (Kestrel)
    participant M as MongoDB
    participant I as GlassDesk.IDS (Uvicorn)

    B->>W: GET /Analytics/Index (Cookie auth)
    W->>M: Query complaint/queue/reference data as needed
    W->>I: GET /api/v1/analytics/report?...<br/>X-Ids-Api-Key, Accept: application/json
    alt IDS healthy and authorized
        I-->>W: 200 JSON report (X-Content-Type-Options: nosniff, Cache-Control: no-store)
        W-->>B: Razor HTML + local Chart.js renders chart from embedded JSON
        B->>W: GET /lib/chartjs/chart.umd.min.js (local static file)
    else IDS offline / timeout / 401 / 503
        I--xW: connection refused / error / status
        W-->>B: Page with degraded/offline analytics message (WorkflowResult failure)
    end
```

Note: the exact Razor views for analytics/predictions embed the report/prediction DTO data into the page and use the locally bundled Chart.js; the browser does not call IDS endpoints directly.

### 8.2 Full extraction sequence (Python client pull)

```mermaid
sequenceDiagram
    participant P as Python (ExtractorClient / ETL test)
    participant W as GlassDesk.Web (Kestrel HTTPS :7045)
    participant M as MongoDB (:27017)

    P->>W: GET /api/internal/v1/analytics-extract?page=1&pageSize=100<br/>X-Ids-Service-Key, Accept: application/json
    W->>W: Server key configured? IP failure count < 10? Header valid? Constant-time compare?
    alt auth/config failure
        W--xP: 401 / 429 (Retry-After: 300) / 503 JSON error
        P->>P: Raise ExtractorAuthError / RateLimitError / UnavailableError
    else authorized
        W->>M: Query anonymized complaint batch with snapshot/keyset filters
        M-->>W: Complaints
        W-->>P: 200 JSON {page, pageSize, hasMore, snapshotUpperBoundUtc, nextCursor..., complaints:[...]}
        P->>P: Pydantic schema validation + duplicate/cursor checks
        alt hasMore
            P->>W: Next GET using afterCreatedAtUtc / afterPublicComplaintId (and fixed snapshotUpperBoundUtc)
            Note over P,W: Repeat up to max_pages (1000); abort with ExtractorDataError rather than partial data
        else complete
            P->>P: Return validated pages for curation/ETL
        end
    end
```

---

## 9. Security Controls, Rate Limits, and Headers

### 9.1 Controls implemented

| Control | Where | Behavior |
|---|---|---|
| Cookie auth + HttpOnly + SameSite=Lax | `Program.cs` | Session theft via JS reduced; cross-site POST cookies limited; HTTPS marks cookie Secure by default (`SameAsRequest`) |
| Per-request principal revalidation | `OnValidatePrincipal` → `IAdminStaffService` | Deactivated/removed/role-changed users lose session immediately on next request |
| Anti-forgery tokens | All POST MVC forms/actions, chat AJAX | Missing/invalid token → 400 |
| Role/department/status authorization | `[Authorize(Roles=...)]` + `ChatAccessPolicy` | Chat endpoints, search scoping, attachment downloads denied out of scope |
| Login lockout | `AccountController` + `IMemoryCache` | 5 failures per IP+email within 10-min window → 15-min lockout |
| Public lookup throttle | `PublicLookupService` | 30 lookups/min per IP |
| Failed extraction-auth throttle | `InternalAnalyticsController` | 10 failures/5 min per IP → 429 + `Retry-After: 300` |
| Service API keys + fail-closed | `require_ids_api_key`, `InternalAnalyticsController`, C# clients/ExtractorClient | Blank server key or client key → 503/refuse request; wrong/missing/duplicate → 401 |
| Constant-time key compare | Python `hmac.compare_digest(SHA-256)`; C# `FixedTimeEquals(SHA-256)` | Mitigates timing side channels |
| Upload validation | `ProtectedFileValidation` + settings | Extension allow-list, size/count limits, sanitized filenames, magic-byte verification, server-derived MIME |
| Protected evidence isolation | `LocalProtectedEvidenceStorage` + chat download action | Outside `wwwroot`, path traversal rejected, access re-authorized on each download |
| Response hardening | Chat, IDS middleware, extraction success, attachment | `X-Content-Type-Options: nosniff`; `Cache-Control: no-store` for chat/IDS API/extraction; `Content-Disposition: attachment` for chat files |
| XSS-safe chat rendering | `chat.js`, Razor | Message text inserted via `textContent`, Razor HTML-encodes server-rendered values; no `innerHTML` of user content |
| HSTS / HTTPS redirect | `Program.cs` | HSTS outside Development; HTTPS redirection enabled |
| Offline assets | `wwwroot/lib` | No external CDN dependencies |

### 9.2 Headers explicitly set by project code

| Header | Set by | When |
|---|---|---|
| `X-Content-Type-Options: nosniff` | `GlassDesk.IDS` middleware | All IDS responses |
| `Cache-Control: no-store` | `GlassDesk.IDS` middleware | Responses for paths starting `/api/` |
| `Strict-Transport-Security` | `UseHsts()` | Non-Development environments |
| `Retry-After: 300` | `InternalAnalyticsController` | Rate-limited extraction failures (429) |
| `X-Content-Type-Options: nosniff` | `ChatController.Attachment` | Successful attachment download |
| `X-Content-Type-Options: nosniff` | `InternalAnalyticsController` | Successful extraction 200 response |
| `Content-Disposition: attachment` | File result in `ChatController.Attachment` | Successful attachment download |
| `Cache-Control` no-store/cache-related | `[ResponseCache(NoStore=true, Location=None)]` on `ChatController` and extraction action | Chat pages/JSON/files and extraction response |

Not explicitly configured by the project: `Content-Security-Policy`, `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy`, explicit `Secure` cookie policy override, or `Set-Cookie` attributes beyond framework defaults. These are noted as future hardening.

### 9.3 Secrets and configuration hygiene

- API keys (`IdsAnalyticsClientSettings:ApiKey`, `IdsExtractionSettings:ServiceApiKey`, IDS `IDS_API_KEY`, `CSHARP_IDS_SERVICE_KEY`) must be supplied via **.NET User Secrets / environment variables** and `GlassDesk.IDS/.env` (git-ignored) respectively; `.env.example` documents the variable names. Do not place real keys in this documentation or in shared screenshots.
- Configuration key names for reference:
  - Web: `IdsAnalyticsClientSettings__BaseUrl`, `IdsAnalyticsClientSettings__ApiKey`, `IdsAnalyticsClientSettings__TimeoutSeconds`, `IdsExtractionSettings__ServiceApiKey`, `MongoDbSettings__ConnectionString`, `MongoDbSettings__DatabaseName`, `EvidenceStorageSettings__RootPath`
  - IDS: `IDS_HOST`, `IDS_PORT`, `IDS_ENVIRONMENT`, `IDS_API_KEY`, `CSHARP_API_BASE_URL`, `CSHARP_EXTRACT_ENDPOINT`, `CSHARP_IDS_SERVICE_KEY`, `CSHARP_REQUEST_TIMEOUT_SECONDS`, `CSHARP_VERIFY_SSL`
- Before sharing/submitting the repository, rotate any key that has ever been committed in configuration or history, replace it with placeholders in tracked files, and keep the real values in local user-secrets/`.env` only. (This document intentionally never prints actual key values.)

---

## 10. LAN / Multi-Device Deployment

### 10.1 Current defaults vs LAN mode

The committed defaults are loopback-only for convenience and safety:

- `launchSettings.json`: `http://localhost:5278` / `https://localhost:7045`
- MongoDB: `mongodb://localhost:27017`
- IDS: `IDS_HOST=127.0.0.1`, `IDS_PORT=8001`
- IDS callback URL: `https://localhost:7045`

To let other devices on a LAN reach the web app, the host binding and firewall must change. **Do not expose MongoDB or IDS directly to LAN clients**; only Kestrel should be reachable from client devices, ideally over HTTPS.

### 10.2 Recommended same-host LAN steps (Windows)

1. **Keep MongoDB and IDS bound to loopback** on the server machine (`localhost:27017`, `127.0.0.1:8001`).
2. **Start MongoDB** on the host (Windows service or `mongod --bind_ip 127.0.0.1 --port 27017`).
3. **Configure secrets** via User Secrets/environment variables for the web app and `.env` for IDS (matching inbound/outbound keys: `IDS_API_KEY` must equal `IdsAnalyticsClientSettings:ApiKey`; `CSHARP_IDS_SERVICE_KEY` must equal `IdsExtractionSettings:ServiceApiKey`).
4. **Trust the HTTPS dev certificate** on the server (and export/trust it on client machines if using HTTPS across the LAN): `dotnet dev-certs https --trust`. The default dev cert is issued for `localhost`; accessing `https://<lan-ip>:7045` will produce a certificate name mismatch warning unless a certificate with the LAN hostname/IP SAN is configured. For a clean demo on a trusted lab LAN, either use a proper certificate for the server hostname or clearly explain the browser warning and use HTTP on an isolated lab network only for demonstration.
5. **Start the web app bound to all interfaces** (or the specific LAN IP):

```powershell
# HTTPS + HTTP listener on all interfaces (port 7045 + 5278)
dotnet run --project src\GlassDesk.Web --launch-profile https --urls "https://0.0.0.0:7045;http://0.0.0.0:5278"

# or HTTP only (simplest isolated-LAN demo; no TLS)
dotnet run --project src\GlassDesk.Web --launch-profile http --urls "http://0.0.0.0:5278"
```

   Alternatively set `ASPNETCORE_URLS`. When both HTTP and HTTPS URLs are configured, `UseHttpsRedirection()` sends HTTP visitors to HTTPS on port 7045.
6. **Windows Firewall (run PowerShell as Administrator):**

```powershell
New-NetFirewallRule -DisplayName "GlassDesk Web HTTP 5278"  -Direction Inbound -Protocol TCP -LocalPort 5278 -Action Allow
New-NetFirewallRule -DisplayName "GlassDesk Web HTTPS 7045" -Direction Inbound -Protocol TCP -LocalPort 7045 -Action Allow
# Do NOT open 27017 or 8001 to the LAN for the normal single-host setup.
```

7. **Start IDS** on the same host (it calls back to `https://localhost:7045` by default):

```powershell
cd GlassDesk.IDS
.\.venv\Scripts\uvicorn.exe app.main:app --host 127.0.0.1 --port 8001
```

   Uvicorn must run in an environment where `localhost:7045` resolves to the web app and the dev certificate is trusted (or `CSHARP_VERIFY_SSL=true` with a trusted cert). If the web app is HTTP-only, set `CSHARP_API_BASE_URL=http://localhost:5278`.
8. **Client devices** browse to `http://<server-lan-ip>:5278/` (isolated LAN demo) or `https://<server-name>:7045/` (trusted certificate). Log in with seeded demo accounts (Development only) or registered citizen accounts. Same-origin chat `fetch` calls go to the same host/scheme/port automatically.
9. **Verify listeners and reachability:**

```powershell
Get-NetTCPConnection -State Listen | Where-Object { $_.LocalPort -in 5278,7045,8001,27017 } |
    Select-Object LocalAddress,LocalPort,OwningProcess | Format-Table -AutoSize

# From a client machine:
Test-NetConnection -ComputerName <server-lan-ip> -Port 5278   # or 7045
```

### 10.3 Separating services across hosts (advanced)

- **MongoDB on another host:** set `MongoDbSettings:ConnectionString` to the DB host with credentials/TLS, open TCP 27017 only between the web host and DB host, and enable MongoDB authorization.
- **IDS on another host:** start Uvicorn bound to the IDS host interface (preferably behind a TLS-terminating reverse proxy with firewall restricted to the web host), set `IdsAnalyticsClientSettings:BaseUrl` to that address, and configure `X-Ids-Api-Key` on both sides. Keep IDS unreachable from ordinary client devices. Ensure the C# call timeout cost is acceptable when IDS is remote.
- **IDS extraction callback when web and IDS are separated:** set `CSHARP_API_BASE_URL` to the web host's reachable HTTPS URL/certificate name; open TCP 7045 from the IDS host to the web host (or route through a reverse proxy); trust the certificate on the IDS host.
- **Reverse proxy (future/optional):** if using IIS/Nginx/Caddy in front of Kestrel, remember the app has **no `UseForwardedHeaders()`**, so `RemoteIpAddress`-based rate limits/logs would see the proxy IP unless forwarded headers are enabled and trusted. Terminate TLS at the proxy, restrict direct access to Kestrel, and configure proxy body-size limits ≥ 55 MB for chat attachments.

---

## 11. Failure Handling, Timeouts, and Offline Behavior

### 11.1 Timeouts in one table

| Path | Timeout behavior |
|---|---|
| Browser `fetch` (chat send/poll) | No explicit `AbortController`; depends on browser/network TCP timeouts. UI handles rejection as network/offline and poll failure backoff (3 s × failures, max 15 s) |
| Kestrel request handling | No custom per-request timeout in `Program.cs`; request body size capped at 55 MB |
| GlassDesk.Web → IDS analytics | `IdsAnalyticsClient` does not apply configured `TimeoutSeconds`; relies on `HttpClient` default **100 s** plus caller cancellation; catches `TaskCanceledException` as timeout |
| GlassDesk.Web → IDS predictions | Configured `TimeoutSeconds` (default 15, clamped 1–300 s) enforced via linked CTS for send + body read; caller cancellation rethrown; timeout mapped to fail result |
| GlassDesk.IDSUDS → GlassDesk.Web extraction | `httpx.Timeout(CSHARP_REQUEST_TIMEOUT_SECONDS)` default **30 s** (0 < value ≤ 300); timeout → `ExtractorUnavailableError` |
| MongoDB driver | Default driver server-selection/socket timeouts from connection string (not overridden in `GlassDeskDbContext`) |
| Login lockout / rate counters | In-memory TTLs: failures 10 min, lockout 15 min; extraction failure window 5 min; public lookup bucket ~2 min in cache but limit per minute bucket |

### 11.2 Failure matrix

| Scenario | Detection | User-visible behavior | Recovery |
|---|---|---|---|
| Browser has no network / server down | `fetch` reject; page load fails | Page navigation fails at browser; chat shows network error, poll status retries with backoff | Restore network; `online` event triggers poll; failed send form remains for manual retry |
| Session expired or account deactivated | Cookie auth redirect / principal validation | Chat `fetch` sees `response.redirected` → sets status and redirects to sign-in | Sign in again, reopen chat |
| CSRF token stale/missing | MVC anti-forgery failure (400) | Chat JSON error or browser 400 page | Reload conversation to obtain fresh token |
| IDS service offline / refused | `HttpRequestException` (SocketException 10061 logged) | Analytics/prediction page shows graceful error/degraded state (WorkflowResult failure), not a crash | Start IDS; refresh page (no auto retry) |
| IDS returns malformed JSON | Prediction: `JsonException` caught → failure; Analytics: not explicitly caught | Predictions show graceful failure; analytics would surface error handling path | Fix IDS/model/data; retry |
| IDS key unconfigured | IDS returns 503 | C# maps to “Service Unavailable…” message | Configure `IDS_API_KEY`/`IdsAnalyticsClientSettings:ApiKey` to matching values; restart as needed |
| IDS key rejected | IDS returns 401 | C# maps to “Unauthorized: … rejected X-Ids-Api-Key.” | Align keys; check configuration source |
| IDS slow | Prediction timeout at configured seconds; analytics at default HttpClient timeout unless caller cancels | “request timed out” failure | Retry/reload; consider separate timeouts |
| Extraction key wrong/missing | C# 401 JSON; after 10 failures/5 min per IP → 429 `Retry-After: 300` | Python raises `ExtractorAuthError` / `ExtractorRateLimitError` | Fix `CSHARP_IDS_SERVICE_KEY`; wait if rate-limited |
| Extraction server key blank | C# 503 | Python `ExtractorUnavailableError` | Configure `IdsExtractionSettings:ServiceApiKey` |
| Extraction pagination loop / duplicates / max_pages exceeded | Python client validation | `ExtractorDataError`; refuses partial dataset | Investigate data/cursor; adjust page size or max pages |
| MongoDB down at startup | `Program.cs` catches seed init exception and logs | App may start without seed; pages fail until DB reachable | Start MongoDB |
| MongoDB down during requests | Driver exceptions | Error page/action exception; no data | Restore MongoDB |
| Upload too large | Kestrel/form limit or validation | 413 for body > 55 MB; chat JSON 400 for per-file/size/count rule violations | Reduce files/size; client pre-validates |
| Attachment missing on disk | `OpenRead` returns null | 404 “Chat evidence attachment was not found.” | Restore evidence file / metadata consistency |
| Browser tab hidden | `document.hidden` in poll | Polling pauses and reschedules | Tab visible triggers immediate poll |

**No automatic retry/backoff/circuit-breaker** exists for service-to-service calls (C#→IDS or Python→C#); only chat polling retries automatically. No offline message queue/service worker is implemented.

---

## 12. Verification Performed

### 12.1 Build and automated tests

> **Test precondition:** The integration tests connect to `mongodb://localhost:27017` (database `glassdeskdb`) and expect the baseline seed data (departments, categories, users, SLA policy). Start MongoDB and run the web app once in Development (or otherwise seed via `DatabaseSeeder`) before running the suite. With MongoDB stopped, those tests fail after the 30-second server-selection timeout.

- `dotnet build GlassDesk.slnx` — succeeded with **0 warnings / 0 errors** (re-run after the final chat.js/doc changes: 0 warnings, 0 errors).
- `dotnet test tests\GlassDesk.Tests\GlassDesk.Tests.csproj --no-build` — **175 passed, 0 failed, 0 skipped** (26 s), including 24 new tests in `ChatFeatureTests.cs`:
  - `ChatAccessPolicy` for Citizen/Department/Verification/unsupported roles and status transitions
  - search scope by role/department; regex special-character escaping
  - conversation idempotency and concurrent creation (unique index race)
  - message send validation (empty, too long, file count/type/size/magic bytes), attachment storage metadata
  - polling `after` cursor, mark-read/unread counts
  - role/department isolation for messages, conversations, downloads
  - controller attributes (`[Authorize(Roles=...)]`, `[ValidateAntiForgeryToken]`, `[ResponseCache]`, request size limits), AJAX vs PRG responses, JSON attachment headers/forbidden behavior
- `node --check src\GlassDesk.Web\wwwroot\js\chat.js` — syntax valid (re-run after final tweak).

### 12.2 Live HTTP smoke test (temporary local MongoDB + app on `http://127.0.0.1:5278`)

A throwaway MongoDB on `127.0.0.1:27017` (`%TEMP%` data directory) and the built web app were used; all temporary DB/evidence/cookies were removed afterward. Observed results:

| Check | Result |
|---|---|
| Citizen login via form + cookie jar | `302` → `/Citizen/MyComplaints`; session cookie stored |
| `GET /Chat` after login | Fixture complaint `GD-SMOKE-5268` listed; 3 separate forms each had 1 hidden anti-forgery token (no duplicates) |
| `POST /Chat/Start` | `302` → `/Chat/Conversation/{id}`; one conversation created |
| AJAX `POST /Chat/Send` with body + valid PNG + valid PDF (`multipart/form-data`, token, `Accept: application/json`, `X-Requested-With`) | `200`, `success:true`, message + 2 attachments in JSON |
| `GET /Chat/Messages?conversationId=...&after=<own message id>` | `200 {"success":true,"messages":[]}` |
| `GET /Chat/Attachment/{pngId}` as owner | `200`, `Content-Type: image/png`, `X-Content-Type-Options: nosniff`, `Content-Disposition: attachment; filename=smoke.png...`, 67 bytes |
| Verifier login, search by public ID, email, full name, citizen ID | All returned fixture case; conversation page opened (200) |
| Verifier AJAX reply | `200`, message appended; citizen poll with `after=<own message id>` received verifier message |
| Department (Water) search before assignment | **0 case(s) found**, title not leaked; conversation page `302` to `/Chat`; attachment `302` to `/Account/AccessDenied` |
| After assigning complaint to Water dept and status `VerifiedAssigned` | Water officer search found 1 case; conversation opened (200); AJAX send 200; attachment download `200 image/png 67` |
| Verifier after status left verification triage | Conversation page `302` to `/Chat`; AJAX send returned `403` JSON “Unauthorized: Verification Officers can only chat while a complaint is active in verification triage.” |
| AJAX `POST /Chat/Send` without anti-forgery token | `400` |
| Invalid poll cursor (`after=1970-01-01...`) | `400 {"success":false,"error":"Invalid message cursor."}` (the cursor is a message ObjectId, not a timestamp) |

The smoke test also demonstrated the degraded path: while IDS was not running, `GlassDesk.Web` logged `HttpRequestException` / `SocketException (10061)` from `IdsAnalyticsClient` during test requests, confirming the failure is returned as a handled failure result rather than crashing the web server.

### 12.3 Manual verification commands (safe, no secrets)

```powershell
# Build, JS syntax check, tests
dotnet build GlassDesk.slnx
node --check src\GlassDesk.Web\wwwroot\js\chat.js
dotnet test tests\GlassDesk.Tests\GlassDesk.Tests.csproj --no-build -v:minimal

# Listening ports
Get-NetTCPConnection -State Listen |
  Where-Object { $_.LocalPort -in 5278,7045,8001,27017 } |
  Select-Object LocalAddress,LocalPort,OwningProcess | Format-Table -AutoSize

# IDS public health (no key required)
curl.exe -i http://127.0.0.1:8001/api/v1/health
curl.exe -i http://127.0.0.1:8001/health
curl.exe -i http://127.0.0.1:8001/

# IDS protected check (put your local key in the environment variable, not in shell history if possible)
curl.exe -i -H "X-Ids-Api-Key: $env:IDS_API_KEY" http://127.0.0.1:8001/api/v1/health/auth-check

# IDS protected check without a key (expect 401, or 503 if IDS key is unconfigured)
curl.exe -i http://127.0.0.1:8001/api/v1/health/auth-check

# C# extraction endpoint without key (expect 401, or 503 if ServiceApiKey unconfigured; 429 after 10 failed tries from same IP)
curl.exe -i "https://localhost:7045/api/internal/v1/analytics-extract?page=1&pageSize=10" --insecure
```

(For a trusted dev certificate, omit `--insecure`; the flag is shown only to remind that local certificate trust matters.)

---

## 13. Limitations and Future Work

### 13.1 Accurate limitations to state in the report/viva

- **Transport reality:** Loopback service calls (Web→IDS HTTP, local MongoDB) are not TLS-encrypted by default; HTTPS is implemented for browser/web and the default IDS extraction callback, using development certificates that require trust.
- **Chat is polling, not real-time push:** Up to ~3 s latency normally (plus backoff on failures), repeated GET requests, and no server-initiated delivery. No WebSocket/SignalR/SSE exists.
- **No message send idempotency key:** A network timeout after the server stored a message could lead to a duplicate if the user retries manually. Double-click is prevented client-side by the `sending` lock/disabled button.
- **No offline outbox/PWA:** Failed sends are kept in the form for retry only; no service worker, IndexedDB queue, or background sync.
- **In-memory throttling:** Login lockout, public lookup bucket, and extraction failure counter live in each process's `IMemoryCache`; they reset on restart and are not shared across multiple server instances. `RemoteIpAddress` is used directly with no forwarded-header handling.
- **IDS analytics timeout:** `IdsAnalyticsClient` does not enforce `TimeoutSeconds`; it relies on the default `HttpClient` 100 s timeout. Prediction client enforces it correctly. There is no Polly-style retry, exponential backoff, circuit breaker, or response cache for IDS calls.
- **IDS 429:** IDS itself has no rate limiter; C# clients map 429 defensively (would apply if a reverse proxy or future IDS limiter returns it).
- **Extraction auth rate limit:** Checked before validating key, per IP/process; successful auth clears counter. Behind a reverse proxy all callers share proxy IP without forwarded headers. Key is static shared secret with no rotation/expiry.
- **File uploads:** Magic-byte checks and extension allow-list only; no antivirus/malware scanning, no image re-encoding, no per-user total quota beyond 5 files per message/10 MB each (complaint evidence has other limits). Original files are stored unencrypted on the server filesystem (`evidence/`); at-rest encryption is not implemented.
- **Chat privacy:** Messages are stored as plain text in MongoDB; there is no end-to-end encryption, message edit/delete, read receipts UI, or export. No message history pagination (loads all messages for a conversation), so very long threads could load a large JSON payload.
- **Headers/hardening gaps:** No CSP, X-Frame-Options, Referrer-Policy, Permissions-Policy; no explicit cookie `Secure` override (framework `SameAsRequest`); HSTS only in non-Development; no security header middleware for MVC responses; Swagger UI disabled outside Development but FastAPI `/openapi.json` remains at default.
- **Single-host defaults:** `localhost` bindings and `UseHttpsRedirection`; LAN use needs explicit `--urls`/firewall/certificate setup as in Section 10. No load balancer, reverse proxy config, or health-check orchestration.
- **MongoDB local defaults:** No auth/TLS in default connection string. No in-memory/offline fallback if MongoDB is unavailable at request time.
- **What not to claim:** custom TCP/UDP socket programming, raw packet crafting, Packet Tracer, WebSocket/SignalR, CORS policy, gRPC, message queues, CDN, cloud deployment, or enterprise load balancing are not part of this codebase.

### 13.2 Possible future enhancements (networking-relevant)

1. Replace chat polling with **SignalR/WebSockets** (with fallback to polling) for push delivery and connection management.
2. Add **reverse proxy/TLS termination** (IIS/Nginx/Caddy) with `UseForwardedHeaders` configured for trusted proxies, HSTS at the edge, and request-size limits aligned to 55 MB.
3. Extend `TimeoutSeconds` enforcement to `IdsAnalyticsClient` (via `HttpClient.Timeout` or a linked CTS) and add typed retry/backoff/circuit breaker policies (e.g. `Microsoft.Extensions.Http.Resilience`/Polly) with health checks.
4. Move lockout/rate-limit counters to a shared store (Redis) for multi-instance deployments, and add rate limiting to IDS itself.
5. Introduce TLS/mTLS or a service mesh/private network for service-to-service calls; move secrets to a vault/key rotation process.
6. Add antivirus scanning/quarantine and at-rest encryption for uploaded evidence; add CSP and additional security headers.
7. Add chat message idempotency keys/client-generated IDs, history pagination, and offline message outbox if needed.
8. Add integration tests spinning up real Kestrel + Uvicorn + MongoDB (the current live smoke test was manual via curl and temporary artifacts were cleaned up).

---

## 14. Viva Questions and Answers

**Q1. What network architecture does GlassDesk use?**
A multi-tier client–server architecture: the browser is an HTTP client; `GlassDesk.Web` (Kestrel/ASP.NET Core MVC) is the web/API server and system of record; MongoDB is the database tier accessed only by the web server; `GlassDesk.IDS` is a separate Python FastAPI microservice reached by the web server over REST with `X-Ids-Api-Key`; and the IDS can pull anonymized data back from the web server's extraction endpoint over HTTPS with `X-Ids-Service-Key`.

**Q2. Which OSI layers are involved when a citizen opens `/Chat`?**
Application (HTTP request, HTML/Razor, cookies), Presentation (UTF-8 HTML/JSON, MIME types; TLS for HTTPS), Session (ASP.NET Core cookie ticket), Transport (TCP 3-way handshake, reliable ordered bytes; port 5278/7045), Network (IP loopback/LAN addressing, routing), Data Link/Physical (loopback/Ethernet/Wi-Fi). On the server the MVC action also opens a separate TCP connection to MongoDB on 27017 using the MongoDB wire protocol.

**Q3. Why TCP and not UDP?**
HTTP, MongoDB wire protocol, and service APIs require reliable, ordered, connection-oriented delivery with flow/congestion control. Losing or reordering parts of an HTML page, JSON report, or multipart file upload would corrupt application data. UDP's low overhead/datagram model suits DNS, voice, or games, not these transactional web/database flows. (DNS resolution itself may use UDP or TCP under the hood, but application traffic here is TCP.)

**Q4. What happens on the wire when a citizen sends a message with two evidence files?**
The browser's `fetch` takes `new FormData(form)` (conversationId, body, two files, hidden anti-forgery token) and sends `POST /Chat/Send` as `multipart/form-data` over HTTP (or TLS+HTTP in the HTTPS profile) with the `GlassDesk.SessionAuth` cookie. Kestrel parses the multipart body; MVC validates the anti-forgery token; `ChatService` checks `ChatAccessPolicy`, message length, file count/size/extensions/magic bytes; files are written to protected storage outside `wwwroot` and metadata/message are inserted into MongoDB; the server returns JSON. The other participant's browser discovers it on its next `GET /Chat/Messages?...&after=<lastId>` poll, and downloads files through `GET /Chat/Attachment/{id}` which re-checks authorization.

**Q5. Why is `multipart/form-data` used instead of URL-encoded or JSON?**
It carries multiple text fields and binary file contents in one HTTP request, separated by boundaries, without base64 bloat or manual binary encoding. URL-encoded form data is only for text; JSON would require base64 for binary.

**Q6. Why does the app use polling instead of WebSocket/SignalR?**
It keeps the implementation simple and uses ordinary HTTP GETs, so it works through proxies/firewalls with no extra protocol upgrade or sticky-session requirements, and is easy to demonstrate/test. The cost is up to ~3 s message latency, repeated requests, and less efficiency than push. WebSocket/SignalR would be a future improvement and is intentionally not claimed as implemented.

**Q7. How does the poll know which messages are new?**
The client sends the ObjectId string of the last rendered message as `after`. The server validates the ObjectId, loads messages for that conversation with `Id > after` sorted by `Id`, marks them read, and returns JSON. ObjectIds are chronologically sortable hex strings (generated server-side with timestamp order), so this is an efficient keyset cursor; the client also keeps a `seenIds` set to guard against duplicates and compares ID strings to maintain the max.

**Q8. How is chat authorized across three roles?**
`ChatAccessPolicy` is the single policy: Citizens only their own complaint (`CitizenId == NameIdentifier`); Verification Officers only complaints in `Submitted`, `UnderVerification`, or `AwaitingCitizenInformation`; Department Officers only complaints whose `AssignedDepartmentId` equals their claim's `DepartmentId`. The controller also has `[Authorize(Roles = "Citizen,VerificationOfficer,DepartmentOfficer")]`. The policy is applied to inbox access, search scoping, starting/opening conversations, sending, polling, and each attachment download. Search results are ANDed with the accessible filter, so an officer cannot enumerate out-of-scope cases.

**Q9. How does anti-forgery (CSRF) protection work here?**
Razor forms include a hidden `__RequestVerificationToken` paired with an anti-forgery cookie. Every POST action (`[ValidateAntiForgeryToken]`) validates the token; cross-site attackers cannot read the token due to same-origin policy and cannot forge a valid pair. Chat JS sends the form via `FormData`, automatically including the token; missing token produced HTTP 400 in testing. `SameSite=Lax` on the auth cookie provides an additional layer by not sending the session cookie on most cross-site POSTs.

**Q10. Why is the session cookie `HttpOnly` and `SameSite=Lax`?**
`HttpOnly` prevents JavaScript (e.g. injected XSS) from reading the encrypted auth ticket. `SameSite=Lax` stops the browser from attaching the cookie to cross-site POST/PUT/DELETE/fetch requests, reducing CSRF, while still allowing ordinary top-level link navigation. The cookie is encrypted/signed by ASP.NET Core Data Protection; under HTTPS it is also marked `Secure` by default (`SameAsRequest`).

**Q11. What is the difference between 401 and 403 in this project?**
401 means “not authenticated” (missing/invalid credentials — used by the API-key protected IDS and extraction APIs). 403 means “authenticated but not allowed” (used by chat Ajax endpoints when `ChatAccessPolicy` denies). Browser MVC cookie auth normally converts unauthenticated requests to 302 `/Account/Login` and forbidden role requests to 302 `/Account/AccessDenied`.

**Q12. How are service-to-service API keys protected in transit and at rest?**
In configuration, not in source control: C# uses `IdsAnalyticsClientSettings:ApiKey`/`IdsExtractionSettings:ServiceApiKey` supplied via User Secrets/environment variables; IDS uses `.env`/environment (`IDS_API_KEY`, `CSHARP_IDS_SERVICE_KEY`). Comparisons hash both keys with SHA-256 and use constant-time compare (`hmac.compare_digest` in Python, `CryptographicOperations.FixedTimeEquals` in C#) to avoid timing leaks. Fail closed if the server key is unconfigured (503) or header missing/invalid (401). The default IDS callback uses HTTPS `https://localhost:7045` with SSL verification on. Default Web→IDS loopback is plain HTTP, acceptable only for local development.

**Q13. Why constant-time comparison?**
Naive string comparison may return early on the first mismatching byte, and its timing can leak information about how many leading characters match. Hashing both keys to fixed-length SHA-256 digests and comparing all bytes in fixed time (`compare_digest` / `FixedTimeEquals`) removes that side channel.

**Q14. Why rate-limit failed extraction authentication to 10 per 5 minutes per IP, and how is it implemented?**
To slow brute-force guessing of `X-Ids-Service-Key`. It stores a per-IP counter in `IMemoryCache` for 5 minutes, checked before header validation; exceeding it returns 429 with `Retry-After: 300`; a successful authentication clears the counter. Limitation: single-process in-memory and IP-based only (no forwarded headers).

**Q15. What happens if GlassDesk.IDS is down when a user opens Analytics?**
The typed `HttpClient` throws `HttpRequestException` (connection refused). `IdsAnalyticsClient`/`IdsPredictionClient` catch it, log a warning/error, and return a failed `WorkflowResult` with a service-unavailable/offline style message; the controller/view renders a graceful degraded page instead of an unhandled 500. Prediction client also catches timeout/JSON errors; analytics client catches timeout via `TaskCanceledException` and relies on default HttpClient 100 s timeout (its `TimeoutSeconds` setting is not wired into a token).

**Q16. Why does the IDS call back to the C# extraction endpoint instead of connecting to MongoDB?**
Architectural boundary and least privilege: only the C# system of record knows the database schema/credentials and authentication rules. The extraction endpoint returns anonymized, PII-free data with snapshot/keyset pagination; the Python service has no MongoDB driver or connection string. This also gives one audited, rate-limited, key-protected network egress point for operational data.

**Q17. How does the Python extractor avoid partial/inconsistent datasets?**
It uses a fixed `snapshotUpperBoundUtc` for the whole snapshot and keyset cursors (`afterCreatedAtUtc` + `afterPublicComplaintId`, or updated variants), validates each page with Pydantic, detects duplicate complaint IDs, detects cursor loops, and raises `ExtractorDataError` if `hasMore` remains true after `max_pages` (default 1000) rather than silently returning partial data.

**Q18. Why does the extraction default to HTTPS on port 7045, and what could go wrong?**
The HTTPS launch profile listens on 7045 with the ASP.NET Core development certificate; TLS protects the service key and payload and verifies the server. `CSHARP_VERIFY_SSL=true` means the Python host must trust that dev certificate (`dotnet dev-certs https --trust`) and the URL hostname (`localhost`) must match the certificate SAN. `httpx` doesn't follow redirects by default, so pointing `CSHARP_API_BASE_URL` to `http://localhost:5278` while the app redirects to HTTPS would yield an unexpected 307 instead of JSON.

**Q19. How does public complaint tracking work without login, and how is it protected from abuse?**
`GET /Home/Track?id=GD-...` is `[AllowAnonymous]`; `PublicLookupService` validates the fixed public-ID format, uses a dictionary cache then MongoDB, returns a generic not-found message to avoid leaking whether an ID exists, and throttles to 30 lookups per minute per `RemoteIpAddress` via `IMemoryCache`.

**Q20. What network features are deliberately not in the project?**
Raw socket code, custom UDP protocols, WebSocket/SignalR/SSE, gRPC, load balancer/reverse proxy configuration, forwarded-header middleware, CORS policy (same-origin app only), CDN/external assets, packet-level simulation/Packet Tracer, and message queues. If asked for “real-time networking,” explain HTTP polling plus service REST integrations accurately and mention SignalR as future work.

**Q21. What is the difference between the browser cookie and the two API keys?**
Cookie is a human-session credential issued after login, stored in the browser and automatically sent by it on same-origin requests; role/department claims drive authorization. `X-Ids-Api-Key` authenticates the web server to the IDS service. `X-Ids-Service-Key` authenticates the Python extraction client to the web server's internal endpoint. Neither API key ever goes to the browser.

**Q22. How do static assets support an offline LAN demo?**
All CSS/JS (custom site scripts, Bootstrap files, jQuery/validation, Chart.js) are under `wwwroot` and referenced with local paths (`~/css/...`, `~/lib/...`); no external CDN URLs exist in the views. Once the browser can reach the Kestrel host on the LAN, the UI, charts, and chat work without internet access. `asp-append-version` appends content hashes to bust caches.

**Q23. What is `X-Content-Type-Options: nosniff`, and where is it used?**
It tells browsers not to MIME-sniff a response into a different executable/active type than declared. It is added on all IDS responses, successful chat attachment downloads, and successful extraction responses; chat attachments also use `Content-Disposition: attachment` so the browser downloads rather than renders them inline.

**Q24. What is the flow of a failed login?**
Browser GETs login form (token + cookie). POST includes email/password/type/token. Server checks lockout key `login_lockout_{ip}_{email}`; if locked, rejects. Otherwise finds active user, validates password hash, checks Citizen vs Staff tab role match. On failure increments `login_failures_{ip}_{email}` in `IMemoryCache` (10-min TTL); on the 5th failure sets lockout for 15 minutes. On success clears counters, issues claims identity + 8h auth cookie (`IsPersistent=true`), and redirects by role or safe local ReturnUrl (open redirect prevented by `Url.IsLocalUrl`).

---

## 15. Appendices

### Appendix A — Configuration reference (no secret values)

| Setting | Component | Default in code/config | Notes |
|---|---|---|---|
| `MongoDbSettings:ConnectionString` | Web | `mongodb://localhost:27017` | Keep local only; add auth/TLS if remote |
| `MongoDbSettings:DatabaseName` | Web | `glassdeskdb` | Database used by `GlassDeskDbContext` |
| `EvidenceStorageSettings:RootPath` | Web | `../../evidence` | Resolved relative to content root → repo `evidence/`; must not be inside `wwwroot` |
| `EvidenceStorageSettings:MaxFileSizeBytes` | Web | `10485760` (10 MB) | Per-file limit |
| `EvidenceStorageSettings:MaxFilesPerRequest` | Web | `5` | Chat per-message/per-request limit |
| `EvidenceStorageSettings:MaxFilesPerComplaint` | Web | `20` | Used by complaint evidence flow |
| `IdsAnalyticsClientSettings:BaseUrl` | Web | `http://127.0.0.1:8001` | IDS origin |
| `IdsAnalyticsClientSettings:ApiKey` | Web | secret (never document a real value) | Supply via User Secrets/environment variables; must match IDS `IDS_API_KEY` |
| `IdsAnalyticsClientSettings:TimeoutSeconds` | Web | `15` | Enforced by `IdsPredictionClient` (clamped 1–300); **not** applied by `IdsAnalyticsClient` currently |
| `IdsExtractionSettings:ServiceApiKey` | Web | secret (never document a real value) | Supply via User Secrets/environment variables; must match IDS `CSHARP_IDS_SERVICE_KEY` |
| `IDS_HOST` / `IDS_PORT` | IDS | `127.0.0.1` / `8001` | Uvicorn launch parameters in README/command |
| `IDS_ENVIRONMENT` | IDS | `development` | Enables `/docs`/`/redoc` only in development |
| `IDS_API_KEY` | IDS | empty (fail closed) | Shared key for `X-Ids-Api-Key` |
| `CSHARP_API_BASE_URL` | IDS | `https://localhost:7045` | Web HTTPS origin |
| `CSHARP_EXTRACT_ENDPOINT` | IDS | `/api/internal/v1/analytics-extract` | Extraction path |
| `CSHARP_IDS_SERVICE_KEY` | IDS | empty (fail closed) | Shared key for `X-Ids-Service-Key` |
| `CSHARP_REQUEST_TIMEOUT_SECONDS` | IDS | `30.0` | 0 < value ≤ 300 |
| `CSHARP_VERIFY_SSL` | IDS | `true` | Keep true; trust dev cert instead of disabling verification |
| `IDS_DATA_RAW_DIR` / `IDS_DATA_CURATED_DIR` | IDS | `app/data/raw` / `app/data/curated` | Local (non-network) data directories |

### Appendix B — Endpoint quick reference

**Web MVC/browser and chat**

| Method | Path | Auth | Response type |
|---|---|---|---|
| GET | `/`, `/Home/About`, `/Home/Privacy`, `/Home/Track` | Public | HTML |
| GET/POST | `/Account/Login`, `/Account/Register` | Public + anti-forgery on POST | HTML / redirect |
| POST | `/Account/Logout` | Cookie + anti-forgery | Redirect |
| GET | `/Chat` (`?q=`) | Cookie (Citizen/VerificationOfficer/DepartmentOfficer) | HTML |
| POST | `/Chat/Start` | Cookie + anti-forgery | Redirect (PRG) |
| GET | `/Chat/Conversation/{id}` | Cookie | HTML or redirect |
| POST | `/Chat/Send` | Cookie + anti-forgery | JSON (Ajax) or redirect |
| GET | `/Chat/Messages` | Cookie | JSON |
| GET | `/Chat/Attachment/{id}` | Cookie | File stream or error/redirect |
| GET | `/Analytics/...`, `/Predictions/...` | Role-dependent cookie | HTML + local Chart.js |
| GET | `/api/internal/v1/analytics-extract` | `X-Ids-Service-Key` (custom; framework `[AllowAnonymous]`) | JSON |

**IDS FastAPI**

| Method | Path | Auth | Response type |
|---|---|---|---|
| GET | `/`, `/health`, `/api/v1/health` | Public | JSON |
| GET | `/api/v1/health/auth-check` | `X-Ids-Api-Key` | JSON |
| GET | `/api/v1/analytics/report` | `X-Ids-Api-Key` | JSON |
| POST | `/api/v1/predictions/demand` | `X-Ids-Api-Key` | JSON |
| POST | `/api/v1/predictions/delay-risk` | `X-Ids-Api-Key` | JSON |
| POST | `/api/v1/predictions/department-performance` | `X-Ids-Api-Key` | JSON |
| POST | `/api/v1/predictions/hotspots` | `X-Ids-Api-Key` | JSON |
| GET | `/docs`, `/redoc` | Public, Development only | HTML docs |

### Appendix C — Source and test map

- Web startup/middleware/DI: `src/GlassDesk.Web/Program.cs`
- Chat: `Controllers/ChatController.cs`, `Services/Implementations/ChatService.cs`, `Services/ChatAccessPolicy.cs`, `Services/Interfaces/IChatService.cs`, `Domain/Entities/Chat*.cs`, `Models/ViewModels/ChatViewModels.cs`, `Views/Chat/*`, `wwwroot/js/chat.js`
- Evidence: `Services/Validation/ProtectedFileValidation.cs`, `Services/Implementations/LocalProtectedEvidenceStorage.cs`, `Services/Implementations/EvidenceService.cs`
- Data: `Data/GlassDeskDbContext.cs`, `Data/MongoDbSettings.cs`, `Data/DatabaseSeeder.cs`
- IDS clients: `Services/Implementations/IdsAnalyticsClient.cs`, `IdsPredictionClient.cs`, `Data/IdsAnalyticsClientSettings.cs`, `Data/IdsExtractionSettings.cs`
- Extraction endpoint: `Controllers/InternalAnalyticsController.cs`, `Services/Implementations/AnalyticsExtractionService.cs`
- IDS service: `GlassDesk.IDS/app/main.py`, `app/core/config.py`, `app/core/security.py`, `app/api/v1/{health,analytics,predictions}.py`, `app/client/extractor_client.py`
- Tests: `tests/GlassDesk.Tests/ChatFeatureTests.cs`, `GlassDesk.IDS/tests/test_etl_pipeline.py`, and remaining C# test suite (175 tests total)

### Appendix D — Glossary

| Term | Meaning in this project |
|---|---|
| **HTTP** | Application-layer request/response protocol used by browsers and service APIs; methods GET/POST; status codes; headers; cookies |
| **HTTPS / TLS** | HTTP over an encrypted authenticated TLS channel (default `https://localhost:7045`); protects cookies/keys/data in transit |
| **TCP** | Reliable connection-oriented transport used for HTTP, MongoDB wire protocol, and service calls; 3-way handshake, ordering, retransmission, flow control |
| **Loopback** | Local host network interface (`localhost` → `127.0.0.1`/`::1`); traffic never leaves the machine |
| **Port** | Transport-layer service identifier: 5278/7045 web, 27017 MongoDB, 8001 IDS |
| **Cookie** | Small browser-stored data sent automatically on same-origin requests; here `GlassDesk.SessionAuth` holds encrypted auth ticket; anti-forgery cookie pairs with form token |
| **Anti-forgery token / CSRF** | Synchronizer token preventing cross-site request forgery on state-changing POSTs; hidden form field + cookie validated by MVC |
| **Multipart/form-data** | HTTP body format with boundary-separated parts for text and binary files |
| **Polling** | Client repeatedly sends HTTP GET to check for new messages (here every ~3 s with backoff); alternative to WebSocket push |
| **JSON** | Text data interchange format used for chat and IDS/extraction APIs |
| **BSON** | Binary JSON-like encoding used by MongoDB wire protocol |
| **MongoDB Wire Protocol** | Binary TCP protocol (`OP_MSG`/handshake commands) between MongoDB driver and `mongod` |
| **API key** | Shared secret header (`X-Ids-Api-Key`, `X-Ids-Service-Key`) authenticating service-to-service calls; fail-closed checks |
| **Constant-time compare** | Fixed-duration secret comparison (SHA-256 digest + `FixedTimeEquals`/`compare_digest`) to avoid timing leaks |
| **HSTS** | `Strict-Transport-Security` response header telling browsers to use HTTPS only (non-Development here) |
| **`nosniff`** | `X-Content-Type-Options: nosniff` stops MIME-sniffing attacks; used with attachment downloads and service responses |
| **`[ResponseCache(NoStore=true)]`** | ASP.NET Core attribute sending no-store/no-cache so chat/extraction responses aren't cached |
| **Keyset cursor** | Pagination based on last-seen ordered values/ObjectIds (e.g. `after` message ID, `afterCreatedAtUtc` + `afterPublicComplaintId`) rather than offsets |
| **Fail closed** | If a required key/config is missing, deny the operation (401/503) instead of allowing it |

---

*End of GlassDesk Computer Networking Documentation.*
