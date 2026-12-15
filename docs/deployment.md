# Deployment notes

The API is a single container that listens on port 8080 and applies EF Core
migrations plus the reference data on startup. Any host that runs an OCI image
and can reach a MySQL 8.4 instance will work.

## Required settings

`appsettings.json` deliberately contains no usable signing key or database
password. Set these in the hosting environment:

| Variable | Notes |
| --- | --- |
| `ConnectionStrings__MySql` | `Server=host;Port=3306;Database=rental_manager;User Id=...;Password=...;SslMode=Required`; connect as a dedicated user, not root (see below) |
| `Jwt__Key` | at least 32 characters; the app refuses to start without it |
| `Jwt__Issuer` | keep `RentalManager` unless the token audience changes too |
| `Jwt__Audience` | keep `RentalManagerClients` |
| `Jwt__ExpiresInMinutes` | optional, 60 by default; tokens are not revoked early, so this is also how long a token outlives a password change or deactivation |
| `Seed__AdminEmail` | admin account created on startup when no user with this email exists yet; an existing user is left as it is |
| `Seed__AdminPassword` | use a strong value; it is only used when the account is created, so change the password later with `POST /api/auth/change-password` |
| `Seed__AllowDefaultPassword` | leave unset; see below |
| `Swagger__Enabled` | `true` for demos, `false` otherwise |

`ASPNETCORE_HTTP_PORTS=8080` is already set in the image. Run one instance:
startup migrations are not safe to run from several replicas at once.

## Default admin password guard

Outside the Development environment the app refuses to start while
`Seed__AdminPassword` is still the development default `dev-password-2026`,
because the admin account would be created with a known password. The error
message names both ways out: set `Seed__AdminPassword` to a strong value, or set
`Seed__AllowDefaultPassword=true`.

`Seed__AllowDefaultPassword=true` exists for local Docker Compose only, which
runs the API in Production with the development default. Never set it on a real
deployment.

## Dedicated MySQL user

The app should connect as a user with rights on its own database only. It runs
migrations on startup, so that user needs schema rights (create and alter
tables) on that database as well as data access.

Docker Compose creates this user through the MySQL image: `MYSQL_USER` and
`MYSQL_PASSWORD` (defaults `rental_app` / `rental-app-dev-2026`, listed in
`.env.example`) give that user all privileges on `rental_manager` and nothing
else, and the API's connection string uses them. Root is used only by the
database healthcheck. The image creates the user only when it initialises an
empty volume, so a `mysql-data` volume made before this needs one
`docker compose down -v`, which deletes the local data.

On another MySQL host, create the equivalent user yourself, for example:

```
CREATE USER 'rental_app'@'%' IDENTIFIED BY '<strong password>';
GRANT ALL PRIVILEGES ON rental_manager.* TO 'rental_app'@'%';
```

## MySQL version

The app targets MySQL 8.4. Starting 8.4 on an existing 8.0 data directory
upgrades it in place, and the upgraded data cannot be opened by 8.0 again. For
local Compose, going back to 8.0 means `docker compose down -v`; on a hosted
server, take a backup before the upgrade.

## Health probes

Two endpoints, both public:

| Probe | Path | Checks |
| --- | --- | --- |
| Liveness | `/health/live` | nothing, only that the process answers |
| Readiness | `/health/ready` | that the database can be reached; 503 when it cannot |

Point the platform's liveness probe at `/health/live` and its readiness probe at
`/health/ready`. A restart should follow a failing liveness probe; traffic should
stop being sent after a failing readiness probe. `/health` answers like
`/health/live` and stays for hosts that only accept a single path; it says
nothing about the database.

## Local container run

```
cp .env.example .env
docker compose up --build
```

The API is then at http://localhost:5080 and Swagger at
http://localhost:5080/swagger. MySQL is internal to the Compose network, so it
does not collide with a MySQL instance already listening on port 3306. Compose
sets `Seed__AllowDefaultPassword=true` and connects as the dedicated user
described above.

## Publishing to a host

Typical sequence for a container-based host:

1. Push the repository to the account the host is connected to.
2. Point the host at the root `Dockerfile` and expose port 8080.
3. Add the settings above as environment variables or secrets, including a
   strong `Seed__AdminPassword`.
4. Provision MySQL 8.4 separately, create the dedicated user, and allow the
   host's IP range to connect.
5. Set the liveness probe to `/health/live` and the readiness probe to
   `/health/ready`, then deploy.

CI builds the solution, runs the unit and API tests and the MySQL integration
tests as separate steps, and builds the container image.

## Railway

Railway detects the root `Dockerfile` automatically. No deploy config file is
required. Railway's older `railway.json` / `railway.toml` config-as-code is
deprecated and stops being read in January 2027, so deployment is configured in
the dashboard.

1. Push the repository, then create a project and add **Database → MySQL**.
2. Add a **GitHub Repo** service pointing at `Rental-Manager`. The build log
   should say it detected the Dockerfile.
3. In the API service's **Settings → Networking**, use port **8080**, which
   matches `ASPNETCORE_HTTP_PORTS` in the image. Set the healthcheck path to
   `/health/ready`, so a container without a database is not sent traffic.
4. In the API service's **Variables**, add the settings from the table above.
   Build the connection string from the MySQL service's variables, replacing
   `MySQL` with the actual name of that service:

   ```
   Server=${{MySQL.MYSQLHOST}};Port=${{MySQL.MYSQLPORT}};Database=${{MySQL.MYSQLDATABASE}};User Id=${{MySQL.MYSQLUSER}};Password=${{MySQL.MYSQLPASSWORD}}
   ```

   Railway also exposes `MYSQL_URL`, but Pomelo needs the individual parts
   above rather than a `mysql://` URL. If `MYSQLUSER` is `root`, create a
   dedicated user as described above and put its name and password in the
   connection string instead.
5. Deploy, generate a public domain for the API service, and check `/health/ready`
   and `/swagger/index.html` (with `Swagger__Enabled=true`).
6. Log in with the seeded admin credentials. If the link stays public, change
   the password with `POST /api/auth/change-password`.

Railway may offer to import `.env.example`. Its values are local development
defaults, so add the variables individually with real values. In particular, do
not add `Seed__AllowDefaultPassword`.

Swagger documents every endpoint. Keep `Swagger__Enabled` off outside demos.
