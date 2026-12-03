# RentalManager

[![CI](https://github.com/JamesBoink/Rental-Manager/actions/workflows/ci.yml/badge.svg)](https://github.com/JamesBoink/Rental-Manager/actions/workflows/ci.yml)

Backend for an equipment rental business: the catalogue, customers, reservations,
availability checks, pricing and monthly reporting.

## Stack

- .NET 8, ASP.NET Core, controllers
- EF Core 8 with MySQL (Pomelo provider)
- JWT bearer auth, role-based authorisation
- FluentValidation, xUnit
- Swagger / OpenAPI

## Running

Needs the .NET 8 SDK and a MySQL 8 instance.

```
dotnet run --project src/RentalManager.Api
```

Swagger: http://localhost:5080/swagger
Health: http://localhost:5080/health

The development connection string in `appsettings.Development.json` points at a
local MySQL instance. Change it there or override `ConnectionStrings__MySql`.

On startup the application applies pending migrations and inserts reference data
when the tables are empty.

Swagger is controlled by `Swagger:Enabled`: true in Development, false by
default. Override it with `Swagger__Enabled=true`.

## Docker

```
cp .env.example .env
docker compose up --build
```

Compose starts MySQL 8 and the API together. The API is at
http://localhost:5080 and Swagger at http://localhost:5080/swagger. The database
stays on the Compose network and does not publish port 3306. Host settings are
listed in `docs/deployment.md`.

## Authentication

`POST /api/auth/login` takes an email and password and returns a signed JWT.
Passwords are hashed with PBKDF2 (SHA-256, 100 000 iterations, per-user salt).
The stored hash includes the iteration count.

Signing is configured under the `Jwt` section. In Development a local key and a
seeded admin account are supplied in `appsettings.Development.json`. For any
other environment, set `Jwt__Key`, `Jwt__Issuer`, `Jwt__Audience` and optionally
`Seed__AdminEmail` / `Seed__AdminPassword`. The app refuses to start if the
signing key is missing or shorter than 32 characters.

Roles are `Staff`, `Manager` and `Admin`. `/api/auth/me` needs a valid token;
`/api/system/diagnostics` is restricted to Manager and Admin by the
`ManagerOrAdmin` policy. `/health` and `/api/system/info` stay public.

## Endpoints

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
| POST | `/api/equipment` | add item |
| PUT | `/api/equipment/{id}` | rename item / change daily rate |
| PATCH | `/api/equipment/{id}/status` | change availability status |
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
| POST | `/api/reservations/{id}/complete` | active to completed |
| POST | `/api/reservations/{id}/cancel` | cancel a non-finished reservation |
| POST | `/api/reservations/mark-overdue?now` | mark expired active reservations overdue (Manager/Admin) |
| GET | `/api/reports/monthly?year&month&asOf` | monthly revenue, rental days and overdue bookings |

Validation failures return a 400 Validation Problem Details body; duplicate
category names, customer emails and unavailable equipment return 409.

## Reservations

A reservation starts as a draft, holds one or more equipment lines and computes
its total from `unit price × days × quantity` at the time the line is added.
Equipment has a `Stock` count; confirmed, active and overdue lines count as
booked, and periods are half-open, so a booking ending on the 4th does not
collide with one starting on the 4th.

Availability is checked in the service layer when a line is written. Concurrent
writes still need database-level locking.

## Overdue and reporting

An active reservation past its end date is marked `Overdue` by the
`mark-overdue` endpoint. The sweep is idempotent. The optional `now` parameter
fixes the reference time. Overdue equipment still counts as booked, and an
overdue reservation can be completed or cancelled.

The monthly report includes reservations whose end date falls in the requested
month, excluding drafts and cancellations. Revenue is the sum of captured line
prices, grouped by equipment category, plus rental days (`days × quantity`) and
a list of overdue bookings. `asOf` is optional and only affects the overdue day
counts.

## Database

Migrations live in `src/RentalManager.Infrastructure/Persistence/Migrations` and
are managed with the EF Core tools, pinned in `.config/dotnet-tools.json`:

```
dotnet tool restore
dotnet ef migrations add <Name> --project src/RentalManager.Infrastructure
dotnet ef database update --project src/RentalManager.Infrastructure
```

## Tests

```
dotnet test
```

API integration tests use `WebApplicationFactory` with an EF Core in-memory
provider. No MySQL server or test schema is required. Domain rules, password
hashing and JWT generation have unit tests.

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

