# Plan — FEAT-002 Persistência (fatia 1 do PROJ-000)

Status: **aguardando Plan Gate.** Definição de produto, arquitetura e threat model geral já aprovados em `PROJ-000-init/plan.md`; este plano detalha só a fatia 1.
Branch: `feature/FEAT-002-persistencia-pgvector`, empilhada sobre `project/PROJ-000-scaffold` (PR #1 ainda não mergeado); o PR desta fatia aponta para a branch da fatia 0 até o merge dela.

## Goal and acceptance criteria

Persistir documentos e chunks com embeddings no PostgreSQL + pgvector e fazer busca por similaridade, sem ainda expor endpoints de negócio.

1. Migration cria a extensão `vector`, as tabelas `documents` e `chunks` (FK com `ON DELETE CASCADE`, `sha256` único) e um índice HNSW `vector_cosine_ops` em `chunks.embedding vector(1536)`.
2. Repositório grava um documento com seus chunks num único `SaveChanges` (atômico), lista documentos (mais recentes primeiro) e remove com `ExecuteDeleteAsync` + FK cascade; remover id inexistente retorna `false`.
3. `SearchAsync(embedding, topK)` valida `1 ≤ topK ≤ 40` (padrão de `hnsw.ef_search`) e a dimensão do vetor; retorna até `topK` chunks com `ChunkId`, `DocumentId`, nome do documento, página, índice, conteúdo e score (`1 - distância`), ordenados por `embedding <=> @q` ascendente (forma que usa o índice HNSW).
4. Gravar documento com `sha256` já existente lança `DuplicateDocumentException` com o id existente; nada é gravado. `AddAsync` não faz pré-checagem (a pré-checagem barata fica no caso de uso, fatia 4): o duplicado é detectado pelo `23505` **filtrado pelo nome da constraint** `ix_documents_sha256`; outro `23505` propaga. Após o erro, o ChangeTracker é limpo e o id existente é buscado. O teste grava o mesmo hash por dois `DbContext` diferentes.
5. Entidades validam invariantes na criação: nome não vazio (truncado em 255), SHA-256 com 64 hex, páginas > 0, chunk com página ≥ 1, índice ≥ 0, conteúdo não vazio, embedding com a dimensão esperada, valores finitos e norma > 0.
6. `/health/ready` checa o Postgres com timeout de 3 s e o writer padrão (sem detalhes de exceção); 200 com banco disponível. `/health/live` continua sem dependências.
7. Compose aplica as migrations no startup (`Database:ApplyMigrationsOnStartup=true`). A senha vai por Compose secret (`secrets: db_password: environment: POSTGRES_PASSWORD`): na API com `target: Database__Password`, `uid: "1654"`, `mode: 0400`, lida por `AddKeyPerFile("/run/secrets", optional: true)`; no db via `POSTGRES_PASSWORD_FILE`. A API não recebe a senha em variável de ambiente. Evidência registrada no `review.md`: `docker inspect` da API sem a senha + health 200.

## Architecture

- **Domain** (`Application/Domain`): `Document`, `Chunk` (embedding como `ReadOnlyMemory<float>`, sem dependência de pacote de banco), `DuplicateDocumentException`.
- **Porta** (`Application/Abstractions`): `IDocumentRepository` (`FindIdBySha256Async`, `AddAsync(document, chunks)`, `ListAsync`, `DeleteAsync`, `SearchAsync`) e o DTO `ChunkSearchResult` (com `ChunkId` e `DocumentId`, necessários para validar citações na fatia 5).
- **Infrastructure/Persistence:** `RagDbContext` (Npgsql + `UseVector()`), configurações Fluent API, conversão `ReadOnlyMemory<float>` ↔ `Pgvector.Vector` com `ValueComparer` explícito (compara conteúdo, não referência), `DocumentRepository`. Sem `EnableRetryOnFailure` nesta fatia.
  - Busca vetorial com `Database.SqlQuery<T>($"...")` **interpolado** (vira parâmetro, I8), deixando o operador `<=>` explícito. CRUD via LINQ.
  - Índice HNSW com parâmetros padrão (m=16, ef_construction=64); explicados no PR.
  - Dimensão 1536 é constante da migration; trocar modelo de embedding = nova migration + reindexação (registrado no plano geral).
- **Configuração:** `ConnectionStrings:Postgres` sem senha + `Database:Password` lido de arquivo (`/run/secrets/Database__Password`, `AddKeyPerFile`) ou user-secrets/env em dev; a senha entra via `NpgsqlConnectionStringBuilder` (sem concatenação). `Database:ApplyMigrationsOnStartup` (padrão `false`). Ausência de connection string → falha no startup.
- **Ferramentas:** `dotnet-ef` como ferramenta local (`.config/dotnet-tools.json`).

## Threat model

- Ativos: texto dos documentos (Confidential), credencial do banco.
- Entradas: nenhuma entrada HTTP nova; dados chegam pela Application (fatias 2–4).
- Invariantes desta fatia: **I8** acesso só por LINQ ou `SqlQuery`/`FromSql` interpolados (revisão); **I7** sem `EnableSensitiveDataLogging`, sem log de parâmetros e sem `Include Error Detail=true` na connection string, já que o `Detail` de `PostgresException` pode conter dados da linha (revisão de config); **I11** a API conecta com um role **não-superuser** (ver abaixo); **I9** Postgres continua sem porta no host; senha do banco não aparece em `docker inspect` da API nem em logs.
- Abuso → mitigação → evidência: SQL injection via vetor/ids → parâmetros → revisão do repositório; vazamento da senha → Compose secret + builder → revisão + `docker inspect` no smoke; corrida de duplicados → índice único + tradução de `23505` → teste AC4.
- **Role do banco (decisão D7: opção (a) escolhida pelo humano em 2026-12-12):** o `POSTGRES_USER` da imagem oficial é **superuser**; com ele, uma injeção SQL teria impacto de superuser (`COPY ... PROGRAM`). (a) Script de init do compose (`deploy/db/init.sql` montado em `docker-entrypoint-initdb.d`) cria a extensão `vector` como superuser e um role `ragapi_app` sem superuser, dono do schema `public` do banco; a API e as migrations usam esse role (a migration roda `CREATE EXTENSION IF NOT EXISTS`, que vira no-op). (b) Aceitar superuser no compose local e registrar como risco.
- Residual: com (a), o role da aplicação ainda é dono do schema e pode fazer DDL (necessário para migrations no startup; produção usaria migration bundle com role separado). `Pgvector.EntityFrameworkCore` 0.3.0 declara dependência mínima de EF/Npgsql 9; compatibilidade com EF 10 é verificada pelos testes de integração — se falhar, plano B: mapear `vector` só via SQL (`SqlQuery`) com o pacote `Pgvector` (Npgsql) 0.3.2, sem o plugin EF.

## Repository write scope

`src/**`, `tests/**`, `RagApi.slnx`, `Directory.Packages.props`, `.config/dotnet-tools.json`, `docker-compose.yml`, `deploy/db/init.sql`, `.env.example`, `.memory-bank/**`, `.tasks/FEAT-002-persistencia-documentos-e-chunks-com-ef-core-e-pgvector/**`.

## Ordered tasks and tests

1. Domain + porta + `RagApi.UnitTests` → teste de invariantes (AC5).
2. DbContext, configurações, migration inicial, DI e options → teste de schema/índice (AC1).
3. Repositório → testes de gravar/listar/remover (AC2), busca (AC3) e duplicado (AC4).
4. Health ready + migrations no startup + Compose secret → teste de health existente passa a usar Postgres via Testcontainers (AC6); smoke com `docker compose` (AC7).
5. Testes de integração compartilham um container `pgvector/pgvector:0.8.4-pg18` (mesmo digest do compose) via fixture de coleção.
6. Memory Bank: `system/architecture.md` (persistência).

## Dependency / supply-chain changes

Novas (todas MIT/Apache/PostgreSQL License, populares): `Microsoft.EntityFrameworkCore` 10.0.16, `Microsoft.EntityFrameworkCore.Design` 10.0.16 (só build), `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, `Pgvector.EntityFrameworkCore` 0.3.0, `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` 10.0.16, `Testcontainers.PostgreSql` 4.17.0 (testes), ferramenta `dotnet-ef` 10.0.16.

## Desvios na implementação

- AC7: secrets com origem `environment:` não funcionam em container com rootfs read-only ("`file` is the sole supported option"). Trocado para secrets de arquivo em `./secrets/` (git-ignorada); `uid`/`mode` não se aplicam a bind mounts. A invariante (senha fora de env e de `docker inspect`) se mantém. Instruções de geração no `.env.example`.
- Connection string do compose com `Gss Encryption Mode=Disable`: a imagem chiseled não tem `libgssapi_krb5`.
- `Microsoft.Extensions.Configuration.KeyPerFile` já vem no framework ASP.NET Core; não é PackageReference.
- Plano B do pgvector não foi necessário: `Pgvector.EntityFrameworkCore` 0.3.0 funcionou com EF Core 10 (testes de integração).
