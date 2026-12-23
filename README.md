# Expense Tracker API

An ASP.NET Core (.NET 10) API for daily expense tracking: categories, expenses, monthly and daily budgets, income, receipt photos, reports and CSV/PDF export. Each account gets its own private workspace. It is built to be used from a phone app.

## Run it

You need the .NET 10 SDK and SQL Server LocalDB (it comes with Visual Studio, or with SQL Server Express).

```
dotnet run --project src/ExpenseTrackerAPI.Api
```

Set `Email:FromEmail` and `Email:HubUrl` first (see Settings): the app won't start without them.

Swagger opens at http://localhost:5080. The database is created and updated at startup. To try it: call `register` with an address you can open, then `verify-email` with the code you get, copy `accessToken` from the reply, press **Authorize** and paste it.

## Settings

Set these in `appsettings.json`, user-secrets or environment variables (`Jwt__SecretKey` and so on).

| Setting | What it does |
|---|---|
| `ConnectionStrings:DefaultConnection` | The SQL Server database. LocalDB by default. |
| `Jwt:SecretKey` | Signs access tokens: at least 32 random characters. **Required outside Development**, or the app won't start. |
| `Jwt:AccessTokenMinutes`, `Account:RefreshTokenDays` | Token lifetimes: 60 minutes and 14 days. |
| `RateLimits:AuthPerMinute` | Sign-in requests per IP address per minute (60). |
| `RateLimits:EmailCodesPer15Minutes` | Email verification and password reset requests per IP address per 15 minutes (20). |
| `Email:FromEmail`, `Email:FromName` | The sender of every email. **`FromEmail` is required, in Development too**, or the app won't start. |
| `Email:Provider` | `NotificationHub` (default): the same HTTP relay SchoolManagementAPI uses. **It needs `Email:HubUrl`**, the relay's https `send-multiple` address, and sends through `Email:HubProvider` (SendGrid). `Smtp`: your own mail server, set in `Email:Host`, `Port` (587 or 465), `Username` and `Password`. |
| `Reminders:Enabled` | Sends the evening reminders (`true`). |
| `ForwardedHeaders:KnownProxies`, `ForwardedHeaders:KnownNetworks` | Your reverse proxy's addresses. Set them when hosting behind one, or every client seems to share the proxy's IP address. |

Keep secrets (this one and `Email:Password`) out of the repository:

```
dotnet user-secrets set "Jwt:SecretKey" "<at least 32 random characters>" --project src/ExpenseTrackerAPI.Api
```

The app sends six emails: a code to verify a new account's address, a welcome once that is done, password reset codes, an evening reminder, and notices that a password was changed or an account deleted. They share one design, in `EmailTemplates.cs`. Emails are always sent, never written to the console. The sender address and the hub's address go in user-secrets as well. The hub asks for no password, so keep its address private. On a server, use the environment variables `Email__FromEmail` and `Email__HubUrl`.

```
dotnet user-secrets set "Email:FromEmail" "<from-address>" --project src/ExpenseTrackerAPI.Api
dotnet user-secrets set "Email:HubUrl" "<https address of the hub>" --project src/ExpenseTrackerAPI.Api
```

## Using the API

Every reply has the same shape, errors included. `message` can be shown to the user as it is.

```json
{ "success": true, "message": "Expense added.", "data": { } }
```

- Send `Authorization: Bearer <accessToken>` on everything except register, verify-email, resend-verification, login, refresh and the password reset.
- A 401 with the header `Token-Expired: true` means: call `refresh`, then repeat the request. Any other 401 means: log in again.
- Each refresh replaces the refresh token, so store the new one. A replaced token used again later ends the session.
- Send a new GUID as `clientRequestId` with each expense you add (on each item of a batch). If the reply gets lost, send the same request again: what was already saved is returned, not added twice.
- Dates are `yyyy-MM-dd`, months are `yyyy-MM`, and enums are names such as `"Cash"`. "Today" is today in the workspace's time zone.

### Browsers

A website uses the `auth/web/` versions of login, verify-email, refresh and logout. They keep the refresh token in an `HttpOnly`, `Secure`, `SameSite=Strict` cookie, which page scripts can't read, and `refreshToken` in the reply is empty. Every call needs the header `X-Web-Client: 1`; refresh and logout take no body. The API has no CORS, so the website must forward `/api` from its own address, and that address goes in `ForwardedHeaders:KnownProxies`.

All tabs of a browser share the cookie. Logging in ends the session the cookie held before. Logout ends the cookie's session, or, when a valid access token is sent, only that token's session: a cookie that belongs to another session is left alone. A slow reply to a logout can still remove the cookie of a login made meanwhile, so the website must send login, verify-email, refresh and logout one at a time across its tabs.

## Deleted accounts

A deleted account is closed at once and kept for 30 days (`Users.DeletedAt`). `ErasureWorker` then erases it and everything in it: it checks when the API starts and every hour after that, so an API that is off erases late, not never. There is no way to reopen an account in between. Database backups are not touched.

## Evening reminder

A background job in the API emails everyone once an evening, around 8 pm in their workspace's time zone, to log the day's expenses. It says how many are logged so far. It skips people who turned it off (`PUT me` with `eveningReminder: false`), and those who have logged nothing for 14 days. It only runs while the API does: an API that starts between 8 and 10 pm still sends that evening's, and one that is off all evening sends none.

## Endpoints

All under `/api/v1`.

| Endpoint | |
|---|---|
| `POST auth/register`, `auth/login`, `auth/refresh`, `auth/logout`, `auth/change-password` | Accounts and sessions |
| `POST auth/forgot-password`, `auth/reset-password` | A 6-digit code by email: valid for 15 minutes and 5 tries, at most 3 codes an hour |
| `POST auth/verify-email`, `auth/resend-verification` | Finishes signing up, with the same kind of code. Until then `login` answers 403. |
| `POST auth/web/login`, `auth/web/verify-email`, `auth/web/refresh`, `auth/web/logout` | The same for a website: see Browsers |
| `GET`, `PUT me` | Your name, the evening reminder, and the workspace's name, currency and time zone |
| `DELETE me` | Delete the account. Needs the password. A soft delete: every session ends, nobody can sign in to it again and its email address is free, and its rows are erased for good 30 days later. |
| `GET`, `POST categories`; `GET`, `PUT`, `DELETE categories/{id}` | 8 defaults plus your own. Deleting one that is in use archives it. |
| `GET`, `POST expenses`; `GET`, `PUT`, `DELETE expenses/{id}` | List with filters, search, sort and paging |
| `GET expenses/daily?date=` | One day with its totals |
| `POST expenses/batch` | Up to 50 expenses for one day, all or nothing |
| `GET expenses/frequent?take=` | What is bought most often, for one-tap adding |
| `GET expenses/export?format=csv|pdf` | Download, with the same filters as the list |
| `PUT`, `GET`, `DELETE expenses/{id}/receipt` | A receipt photo (JPEG, PNG or WebP, up to 10 MB, form field `file`). Stored as a JPEG of at most about 500 KB, without its location data. |
| `GET budgets?month=&period=`; `PUT budgets`; `DELETE budgets/{id}` | Monthly limits and per-day limits, overall or per category |
| `POST budgets/copy` | Copy one month's budgets into another |
| `GET`, `POST income`; `GET`, `PUT`, `DELETE income/{id}` | Optional: reports work without any |
| `GET reports/summary?from=&to=` | Totals by category and payment method, compared with the previous period, plus income and net |
| `GET reports/daily-totals?from=&to=` | One row per day |
| `GET reports/budget-status?month=` | A month against its budgets |
| `GET reports/budget-status/daily?date=` | A day against the daily limits |
| `GET reports/balance?year=` | Income, spending and net for each month |

## Projects

| Project | |
|---|---|
| `Api` | Controllers, authentication and middleware |
| `Contracts` | Request and response classes. No dependencies, so a .NET client can reference it directly. |
| `Service` | The rules |
| `Domain`, `Infrastructure` | Entities, database context and migrations |
| `Utilities` | Service results and settings |

Workspace isolation is enforced in `ExpenseDbContext`: reads are filtered to the caller's workspace, and saving into another one throws.

## Hosting on MonsterASP.NET

`.github/workflows/deploy-monsterasp.yml` tests and deploys every push to `main`, once the repository has these (**Settings → Secrets and variables → Actions**). Both are on the website's **Deploy** page, after WebDeploy is enabled there.

| | |
|---|---|
| Variable `MONSTERASP_SITE` | The website's ID, such as `site1234`. Without it nothing is deployed. The deployment deletes everything else on that website except `logs`. |
| Secret `MONSTERASP_PASSWORD` | The WebDeploy password |

The settings above go in the website's own environment variables, never in the repository.

## Hosting on Linux

Receipt photos use SkiaSharp, whose Linux files are a separate package. Add `SkiaSharp.NativeAssets.Linux.NoDependencies`, in the same version as `SkiaSharp`, to the `Service` project.

## Licences

Every dependency is free for any use (MIT or Apache 2.0). The Open Sans fonts in the PDFs are under the SIL Open Font License, included next to them.

## Tests

```
dotnet test
```

The tests run the real API on temporary LocalDB databases, which are removed afterwards.

To change the database, edit the model and add a migration (needs `dotnet tool install -g dotnet-ef`):

```
dotnet ef migrations add <Name> -p src/ExpenseTrackerAPI.Infrastructure -s src/ExpenseTrackerAPI.Infrastructure -o Data/Migrations
```
