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
| `Swagger__Enabled` | `true` for a portfolio demo, `false` otherwise |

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

The CI workflow builds and tests the solution and then builds the container
image, so a green check means the image definition is valid before it reaches
the host.

A public Swagger page is useful for a portfolio link, but it also documents
every endpoint. Leave `Swagger__Enabled` off for anything that is not a demo.
