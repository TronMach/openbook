# OpenBook as a container: build with the .NET SDK, run on the ASP.NET runtime as a non-root user.
#   docker build -t openbook .
#   docker run -p 8080:8080 -v openbook-data:/data openbook
# Data (SQLite company file, backups, email folder, Data Protection keys) lives in /data. GET /healthz for probes.
# For PostgreSQL, set ConnectionStrings__OpenBook to "Host=...;Database=...;Username=...;Password=..." (see docker-compose.yml).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# .editorconfig marks EF migrations as generated code, which the analyzers (warnings as errors) skip.
COPY .editorconfig Directory.Build.props OpenBook.slnx ./
COPY src/OpenBook.Domain/OpenBook.Domain.csproj src/OpenBook.Domain/
COPY src/OpenBook.Application/OpenBook.Application.csproj src/OpenBook.Application/
COPY src/OpenBook.Infrastructure/OpenBook.Infrastructure.csproj src/OpenBook.Infrastructure/
COPY src/OpenBook.Infrastructure.Postgres/OpenBook.Infrastructure.Postgres.csproj src/OpenBook.Infrastructure.Postgres/
COPY src/OpenBook.Api/OpenBook.Api.csproj src/OpenBook.Api/
COPY src/OpenBook.Web/OpenBook.Web.csproj src/OpenBook.Web/
# No package vulnerability audit here: warnings are errors in this repository, so the day a package gets an advisory,
# every build of a release that has it would fail, on people's servers as much as here. The tests workflow and
# Dependabot keep the audit; this image is built from whatever version was chosen, as it is.
RUN dotnet restore src/OpenBook.Web/OpenBook.Web.csproj -p:NuGetAudit=false
COPY src/ src/
# The user guide, which the app shows at /help.
COPY docs/user-guide/ docs/user-guide/
# Restores again now the pages are here: the SDK adds the package that serves Blazor's own script
# (_framework/blazor.web.js) only for a project with Razor components, which the restore above can't see yet. With
# --no-restore the image had no such script, and every page that updates as you work stood still.
RUN dotnet publish src/OpenBook.Web/OpenBook.Web.csproj -c Release -o /app -p:NuGetAudit=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# Links the image published with each release (ghcr.io/tronmach/openbook) to this repository and its licence.
LABEL org.opencontainers.image.source="https://github.com/TronMach/openbook" \
      org.opencontainers.image.title="OpenBook" \
      org.opencontainers.image.description="Open-source bookkeeping server" \
      org.opencontainers.image.licenses="AGPL-3.0-or-later"
# PDF forms need a sans-serif font (see SystemFontResolver); Npgsql loads the Kerberos (GSSAPI) library when it connects.
RUN apt-get update \
    && apt-get install -y --no-install-recommends fonts-dejavu-core libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data && chown app:app /data
WORKDIR /app
COPY --from=build /app .
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    OpenBook__Install=Server \
    ConnectionStrings__OpenBook="Data Source=/data/openbook.db" \
    OpenBook__BackupDirectory=/data/backups \
    OpenBook__DataProtectionKeys=/data/keys
VOLUME /data
EXPOSE 8080
# The app asks its own /healthz (the image has no curl).
HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --retries=3 CMD ["dotnet", "OpenBook.Web.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "OpenBook.Web.dll"]
