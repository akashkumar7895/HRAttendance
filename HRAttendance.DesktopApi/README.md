# HRAttendance.DesktopApi

Standalone .NET 9 Web API dedicated to entering and fetching employee desktop activity data against the shared **HRAttendanceMVC** SQL Server database, scoped by **Organization** and **logged-in Employee**.

## Database Configuration
Update `appsettings.json` -> `ConnectionStrings:DefaultConnection` if deploying to another SQL Server instance:
```json
"DefaultConnection": "Data Source=STAMENS-PC\\SQLEXPRESS;Initial Catalog=HRAttendanceMVC;Integrated Security=True;Trust Server Certificate=True"
```
On startup, `DesktopSchemaInitializer` safely creates `DesktopSessions`, `DesktopWorkLogs`, and `DesktopSyncEvents` if they do not exist (without altering existing `Users`, `Employees`, or `Attendances` tables). See `sql/create_desktop_tables.sql` for the raw SQL script.

## Run Locally
```powershell
dotnet restore
dotnet run --urls "http://localhost:5150"
```
Swagger UI: `http://localhost:5150/swagger`  
Health Check: `GET http://localhost:5150/api/health`

## Endpoints
- `POST /api/desktop/auth/login` — Authenticate using Email or Employee Code + Password (and optional `Organization` filter). Returns Bearer token, Organization info, Employee profile, and today's summary.
- `POST /api/desktop/auth/logout` — Flushes pending offline events and revokes active desktop session.
- `GET /api/desktop/auth/me` — Returns current Organization, Employee profile, and today's summary.
- `POST /api/desktop/activity/sync` — Idempotently ingests batched online/offline events (`ClientEventId`), updates `DesktopWorkLogs` (Active/Break/Idle seconds) and syncs `CheckIn`, `CheckOut`, `IsOnBreak`, and `TotalBreakSeconds` into `Attendances`.
- `GET /api/desktop/activity/today` — Fetches today's desktop activity summary for the logged-in employee & organization.
- `GET /api/desktop/activity/history?fromDate=&toDate=` — Fetches date-range desktop activity logs for the logged-in employee & organization.
- `GET /api/desktop/organization/activity?date=` — (Admin/HR) Fetches desktop activity across all employees in the organization.
