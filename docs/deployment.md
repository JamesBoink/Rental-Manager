# Deployment notes

The API is a single container that listens on port 8080 and applies EF Core
migrations plus the reference data on startup. Any host that runs an OCI image
and can reach a MySQL 8 instance will work.

## Required settings

`appsettings.json` deliberately contains no usable signing key or database
password. Set these in the hosting environment:

| Variable | Notes |
| --- | --- |
| `ConnectionStrings__MySql` | `Server=host;Port=3306;Database=rental_manager;User Id=...;Password=...` |
| `Jwt__Key` | at least 32 characters; the app refuses to start without it |
| `Jwt__Issuer` | keep `RentalManager` unless the token audience changes too |
| `Jwt__Audience` | keep `RentalManagerClients` |
| `Seed__AdminEmail` | first admin account, created only if the users table is empty |
| `Seed__AdminPassword` | use a strong value; there is no password-change endpoint yet |
| `Swagger__Enabled` | `true` for demos, `false` otherwise |

`ASPNETCORE_HTTP_PORTS=8080` is already set in the image. Use `/health` as the
platform health check path. Run one instance: startup migrations are not safe
to run from several replicas at once.

## Local container run

```
cp .env.example .env
docker compose up --build
```

The API is then at http://localhost:5080 and Swagger at
http://localhost:5080/swagger. MySQL is internal to the Compose network, so it
does not collide with a MySQL instance already listening on port 3306.

## Publishing to a host

Typical sequence for a container-based host:

1. Push the repository to the account the host is connected to.
2. Point the host at the root `Dockerfile` and expose port 8080.
3. Add the settings above as environment variables or secrets.
4. Provision MySQL 8 separately and allow the host's IP range to connect.
5. Set the health check path to `/health` and deploy.

CI builds the solution, runs the tests and builds the container image.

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
   `/health`.
4. In the API service's **Variables**, add the settings from the table above.
   Build the connection string from the MySQL service's variables, replacing
   `MySQL` with the actual name of that service:

   ```
   Server=${{MySQL.MYSQLHOST}};Port=${{MySQL.MYSQLPORT}};Database=${{MySQL.MYSQLDATABASE}};User Id=${{MySQL.MYSQLUSER}};Password=${{MySQL.MYSQLPASSWORD}}
   ```

   Railway also exposes `MYSQL_URL`, but Pomelo needs the individual parts
   above rather than a `mysql://` URL.
5. Deploy, generate a public domain for the API service, and check `/health`
   and `/swagger/index.html` (with `Swagger__Enabled=true`).
6. Log in with the seeded admin credentials. Change the password if the link
   stays public. There is no password-change endpoint.

Railway may offer to import `.env.example`. Its values are local development
defaults, so add the variables individually with real values.

Swagger documents every endpoint. Keep `Swagger__Enabled` off outside demos.
