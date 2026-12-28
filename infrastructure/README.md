# Infrastructure

`docker-compose.yml` provides an optional local PostgreSQL instance with pgvector for future face search. It is not required if you use the PostgreSQL server already installed on your computer.

Start it from the repository root:

```powershell
docker compose -f infrastructure/docker-compose.yml up -d postgres
```

The default password is for local development only. Set `PHOTOSFINDER_DB_PASSWORD` before starting Compose if you need a different local value. Never use that default for a hosted database.
