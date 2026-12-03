FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Build.props RentalManager.sln ./
COPY src/RentalManager.Domain/RentalManager.Domain.csproj src/RentalManager.Domain/
COPY src/RentalManager.Application/RentalManager.Application.csproj src/RentalManager.Application/
COPY src/RentalManager.Infrastructure/RentalManager.Infrastructure.csproj src/RentalManager.Infrastructure/
COPY src/RentalManager.Api/RentalManager.Api.csproj src/RentalManager.Api/
COPY tests/RentalManager.Tests/RentalManager.Tests.csproj tests/RentalManager.Tests/

RUN dotnet restore RentalManager.sln

COPY . .
RUN dotnet publish src/RentalManager.Api/RentalManager.Api.csproj \
    -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

COPY --from=build --chown=app:app /app/publish .

USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "RentalManager.Api.dll"]
