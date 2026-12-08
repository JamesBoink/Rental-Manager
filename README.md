# RentalManager

[![CI](https://github.com/JamesBoink/Rental-Manager/actions/workflows/ci.yml/badge.svg)](https://github.com/JamesBoink/Rental-Manager/actions/workflows/ci.yml)

Backend for an equipment rental business: the catalogue, customers, reservations,
availability checks, pricing and monthly reporting.

## Stack

- .NET 8, ASP.NET Core, controllers
- EF Core 8 with MySQL 8.4 (Pomelo provider)
- JWT bearer auth, role-based authorisation
- FluentValidation, xUnit, Testcontainers
- Swagger / OpenAPI

## Running

Needs the .NET 8 SDK and a MySQL 8.4 instance.

```
dotnet run --project src/RentalManager.Api
```

Swagger: http://localhost:5080/swagger
Health: http://localhost:5080/health/live and http://localhost:5080/health/ready

The development connection string in `appsettings.Development.json` points at a
local MySQL instance. Change it there or override `ConnectionStrings__MySql`.

On startup the application applies pending migrations, inserts reference data
(categories, equipment, customers) into tables that are still empty, and creates
the seeded admin account if it does not exist yet (see Authentication).

Swagger is controlled by `Swagger:Enabled`: true in Development, false by
default. Override it with `Swagger__Enabled=true`.

## Docker

```
cp .env.example .env
docker compose up --build
```

Compose starts MySQL 8.4 and the API together. The API is at
http://localhost:5080 and Swagger at http://localhost:5080/swagger. The database
stays on the Compose network and does not publish port 3306. The API connects
as the dedicated MySQL user from `MYSQL_USER` / `MYSQL_PASSWORD` (default
`rental_app`), not as root. The API container runs in the Production
environment, and Compose sets `Seed__AllowDefaultPassword=true` so it may start
with the development admin password; that setting is for local use only.

A `mysql-data` volume created before these changes needs one
`docker compose down -v` (which deletes the local data): MySQL creates the
`rental_app` user only when it initialises an empty volume, and an 8.0 volume is
upgraded in place to 8.4 on first start and cannot go back to 8.0 afterwards.
Host settings are listed in `docs/deployment.md`.

## Authentication

`POST /api/auth/login` takes an email and password and returns a signed JWT.
Emails are stored and compared in lower case, so the login email is not
case-sensitive. Passwords are hashed with PBKDF2 (SHA-256, 100 000 iterations,
per-user salt). The stored hash includes the iteration count.

`POST /api/auth/change-password` changes the signed-in user's password. It takes
`currentPassword` and `newPassword`; the new password must be at least 12
characters and differ from the current one. It returns 204, or 400 when the
current password is wrong.

Signing is configured under the `Jwt` section. In Development a local key and a
seeded admin account are supplied in `appsettings.Development.json`. For any
other environment, set `Jwt__Key`, `Jwt__Issuer`, `Jwt__Audience` and optionally
`Seed__AdminEmail` / `Seed__AdminPassword`. The app refuses to start if the
signing key is missing or shorter than 32 characters. Outside Development it
also refuses to start while `Seed__AdminPassword` is the development default
`dev-password-2026`, unless `Seed__AllowDefaultPassword=true`.

On every startup, when `Seed:AdminEmail` and `Seed:AdminPassword` are both set
and no user with that email exists yet, an Admin user with that email and
password is created. An existing user is left as it is: changing
`Seed__AdminPassword` later does not change its password, and a seeded admin
that was demoted or deactivated is not restored.

Tokens last `Jwt:ExpiresInMinutes` (60 by default) and are not revoked early. A
token issued before a password change, a role change or a deactivation stays
valid until it expires; a deactivated user cannot log in again.

Roles are `Staff`, `Manager` and `Admin`. `/api/auth/me` needs a valid token;
`/api/system/diagnostics` is restricted to Manager and Admin by the
`ManagerOrAdmin` policy; `/api/users` is restricted to Admin. `/health`,
`/health/live`, `/health/ready` and `/api/system/info` stay public.

## Endpoints

### Auth, system and health

| Method | Route | Access | Purpose |
| --- | --- | --- | --- |
| POST | `/api/auth/login` | public | email and password to a JWT |
| GET | `/api/auth/me` | any role | the signed-in user |
| POST | `/api/auth/change-password` | any role | change the signed-in user's password |
| GET | `/api/system/info` | public | service name, version, environment, UTC time |
| GET | `/api/system/diagnostics` | Manager/Admin | machine name and UTC time |
| GET | `/health` | public | liveness, same as `/health/live` |
| GET | `/health/live` | public | the process answers; checks nothing else |
| GET | `/health/ready` | public | the database can be reached; 503 when it cannot |

### Users (Admin only)

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/api/users?page&pageSize` | paged user list, ordered by email |
| POST | `/api/users` | create a user (`email`, `displayName`, `password` of at least 12 characters, `role`) |
| PATCH | `/api/users/{id}/role` | change a user's role (`role`: `Staff`, `Manager` or `Admin`) |
| POST | `/api/users/{id}/deactivate` | deactivate a user; returns `alreadyInactive` |

Demoting or deactivating the last active admin returns 409
`At least one active admin is required.` On MySQL every role change and
deactivation locks the active admin rows and reads the user again before
deciding, until the change is saved, so two simultaneous changes (for example
two admins deactivating each other) cannot remove the last active admin: one
succeeds and the other returns 409. A change that times out waiting for that
lock returns 409 `Another change to admin users is in progress; try again.`
An unknown role returns 400. The
`Location` header of a created user points at the user list; there is no
single-user route.

### Catalogue, customers, reservations and reports

All routes below require a token. Catalogue, customer, reservation and report
reads are available to every authenticated role; catalogue/customer writes and
the overdue sweep need Manager or Admin. Any authenticated role can manage
reservations.

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/api/categories?page&pageSize` | paged category list |
| GET | `/api/categories/{id}` | single category |
| POST | `/api/categories` | create category |
| PUT | `/api/categories/{id}` | rename category |
| GET | `/api/equipment?page&pageSize&categoryId&status&search` | paged equipment list |
| GET | `/api/equipment/{id}` | single item |
| POST | `/api/equipment` | add item; optional `stock` (at least 1, default 1) |
| PUT | `/api/equipment/{id}` | rename item / change daily rate / change `stock` (omit `stock` to keep it) |
| PATCH | `/api/equipment/{id}/status` | set status to `Available`, `Maintenance` or `Retired` |
| GET | `/api/customers?page&pageSize&activeOnly&search` | paged customer list |
| GET | `/api/customers/{id}` | single customer |
| POST | `/api/customers` | create customer |
| PUT | `/api/customers/{id}` | update customer details |
| POST | `/api/customers/{id}/deactivate` | deactivate customer |
| GET | `/api/reservations?page&pageSize&status&customerId&from&to` | paged reservation list |
| GET | `/api/reservations/availability?from&to` | stock and booked units per item |
| GET | `/api/reservations/{id}` | single reservation |
| POST | `/api/reservations` | create draft with lines |
| POST | `/api/reservations/{id}/lines` | add a line to a draft |
| POST | `/api/reservations/{id}/confirm` | draft to confirmed |
| POST | `/api/reservations/{id}/start` | confirmed to active |
| POST | `/api/reservations/{id}/complete` | active or overdue to completed |
| POST | `/api/reservations/{id}/cancel` | cancel a draft or confirmed reservation |
| POST | `/api/reservations/mark-overdue?now` | mark expired active reservations overdue (Manager/Admin) |
| GET | `/api/reports/monthly?year&month&asOf` | monthly revenue, rental days and overdue bookings |

Equipment `stock` is the number of identical units. Lowering it below the
number of units booked at the busiest moment from now on returns 409; units
still out on an active or overdue reservation past its end date count until
the reservation is completed (see Reservations).

Validation failures return a 400 Validation Problem Details body, and a request
that breaks a domain rule (for example an invalid status change) returns 400.
Duplicate category names, customer and user emails, unavailable equipment and
the other conflicts described below return 409. A MySQL duplicate-key error,
for example from two simultaneous creates with the same email, also returns 409
with the title `A record with the same unique value already exists.` A request
that times out waiting for a MySQL row lock or is picked as a deadlock victim is
rolled back and returns 409, so it can be retried; the paths below that lock on
purpose give a more specific title, and any other path answers
`The data is being changed by another request; try again.`

## Dates

Every date is an instant in UTC. Request bodies and query strings accept ISO
8601 dates with or without an offset; a date with an offset is converted to UTC,
and **a date without an offset is read as UTC** (`2026-03-01T09:00` means 09:00
UTC). Responses always write UTC with a `Z` and without trailing zero fractions,
for example `2026-03-01T09:00:00Z`. A value that is not a date returns 400.

## Reservations

A reservation starts as a draft and holds one or more equipment lines. Its
reference is `R-{year}-{number}`: a counter per year, taken from the year of the
reservation's start date, written with at least four digits (`R-2026-0001`) and
continuing past 9999 as `R-2026-10000`. On MySQL each number is taken under a
row lock in the create's transaction, so simultaneous creates get distinct
references and a create that fails does not use up a number.

Billing is per started day: a line's days are its length rounded up to whole
days, at least 1, so 12 hours bills 1 day and 1 day 20 hours bills 2. A line's
total is `unit price × days × quantity`, where the unit price is the item's
daily rate captured when the line is added.

Equipment has a `Stock` count; confirmed, active and overdue lines count as
booked for their period and drafts do not. Units on an active or overdue
reservation whose line has passed its end date have not come back, so that line
counts as booked from its start with no end until the reservation is completed:
it blocks every later booking, confirm, retirement and stock lowering. An active
line that has not reached its end date keeps its normal period. Periods are
half-open, so a booking ending on the 4th does not collide with one starting on
the 4th. Stock is checked when a draft is created or a line is added, counting
the draft's own overlapping lines, and checked again when the draft is
confirmed. Equipment in `Maintenance` or `Retired` cannot be booked or
confirmed (409).

A confirmed reservation that is started after a line's end date puts that unit
out from the line's start until the reservation is completed, so the start checks
stock: at the busiest moment from now on, the other bookings
plus this reservation's lines must fit in the item's stock, or the start returns
409 and the reservation stays confirmed. Starting on time needs no check.

On MySQL, adding a line, confirming, starting, completing and cancelling each
lock the reservation's row first, so changes to one reservation run one at a
time. Confirm and start then also lock the reservation's lines and its equipment
rows in ascending id order, so two confirms for the last unit give one 200 and one 409,
and a line added while the draft is being confirmed is either saved first and
checked by the confirm, or refused because the draft is no longer a draft.
Any change to an item's stock, and retiring it, take the same equipment row lock
as confirm (whether the new stock is lower is decided under the lock), and the
overdue sweep locks each reservation it marks by its row, in ascending id order,
and skips one that changed before its lock. A request that
times out waiting for a lock or is picked as a deadlock victim returns 409 and
can be retried; the server does not retry it.

An inactive customer cannot create a reservation or have a draft confirmed
(409). A draft can still get lines, and reservations already confirmed move
through their later statuses as usual.

Equipment status is `Available`, `Maintenance` or `Retired`. Units out with
customers are derived from reservations (see the availability endpoint), so
`Rented` cannot be set (400). The value is kept only so old data and filters
still parse, which means `?status=Rented` always returns nothing. Retiring an
item that has an active or overdue line (whatever its end date) or a confirmed
line ending in the future returns 409.

Only a draft or confirmed reservation can be cancelled. An active or overdue
reservation has equipment out with the customer and must be completed instead
(400), and a completed or cancelled one cannot be cancelled (400).

## Overdue and reporting

An active reservation past its end date is marked `Overdue` by the
`mark-overdue` endpoint. The sweep is idempotent. The optional `now` parameter
fixes the reference time. Units on an overdue reservation, or on an active one
past its end date that the sweep has not marked yet, stay booked until the
reservation is completed, so they block new bookings, retirement and stock
lowering. An overdue reservation can only be completed, not cancelled.

The monthly report includes reservations whose end date falls in the requested
month, excluding drafts and cancellations. Revenue is the sum of captured line
prices, grouped by equipment category, plus rental days (`days × quantity`,
with days counted per started day as above) and a list of overdue bookings.
`asOf` is optional and only affects the overdue day counts.

## Database

The app targets MySQL 8.4. Migrations live in
`src/RentalManager.Infrastructure/Persistence/Migrations` and are managed with
the EF Core tools, pinned in `.config/dotnet-tools.json`:

```
dotnet tool restore
dotnet ef migrations add <Name> --project src/RentalManager.Infrastructure
dotnet ef database update --project src/RentalManager.Infrastructure
```

## Tests

```
dotnet test RentalManager.sln --filter Category!=MySql
dotnet test RentalManager.sln --filter Category=MySql
```

The first command runs the unit and API tests. API tests use
`WebApplicationFactory` with an EF Core in-memory provider, so no MySQL server
is required. Domain rules, password hashing and JWT generation have unit tests.

The second command runs the tests tagged `Category=MySql` against a `mysql:8.4`
container started by Testcontainers, so Docker must be running. These tests
share one container and one database and do not run in parallel, so each test
uses its own data or cleans up. A plain `dotnet test` runs both groups and
therefore also needs Docker. CI runs them as two separate steps.

## Layout

```
src/
  RentalManager.Domain          entities and rules, no dependencies
  RentalManager.Application     use cases, DTOs, abstractions
  RentalManager.Infrastructure  EF Core, migrations, external services
  RentalManager.Api             controllers, validation, auth, host
tests/
  RentalManager.Tests           unit and integration tests
```
