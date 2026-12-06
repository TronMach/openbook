# PostgreSQL migrations (loaded when working in this project)

This project holds only the PostgreSQL migrations. Each one pairs with a SQLite migration of the same name in `src/OpenBook.Infrastructure`, and the rules for both (triggers, never letting EF rebuild the journal or audit tables, backfills, `MigrationTests` / `PostgresMigrationTests`) are in `src/OpenBook.Infrastructure/CLAUDE.md`: read it before adding or changing a migration.

- New migration, every time a SQLite one is added: `dotnet ef migrations add <Name> -p src/OpenBook.Infrastructure.Postgres -s src/OpenBook.Infrastructure.Postgres -o Migrations`
- Store `DateTimeOffset`s in UTC for Npgsql; run the integration suite on PostgreSQL after schema or SQL changes (`docs/dev/testing.md`, `docs/dev/platform.md`).
