# Review

Short sections. Findings by severity with file:line evidence.

## Result

`APPROVED`. Code review e security review por subagentes independentes (contexto novo, só leitura), ambos APPROVED; achados corrigidos ou aceitos abaixo.

## Code review

Revisor independente (subagente), diff `project/PROJ-000-scaffold...HEAD`. Veredito: APPROVED.

| Severity | Finding | Evidence | Required action |
|---|---|---|---|
| Medium | `pg_isready` sem `-h` testa o socket unix; durante o `init.sql` o db fica healthy antes do TCP e do role existirem, e a API cai no `MigrateAsync` | `docker-compose.yml` healthcheck | Corrigido: `-h 127.0.0.1` + `start_period: 10s`; smoke do zero com 0 reinícios |
| Low | Senha limpa de formas diferentes (API `Trim()`, init.sql só CR/LF) | `DependencyInjection.cs` | Corrigido: `TrimEnd('\r', '\n')` |
| Low | Truncar `FileName` em 255 pode partir um par substituto | `Domain/Document.cs` | Corrigido: `Truncate` recua 1 char se a borda for high surrogate |
| Low | Postgres rejeita U+0000 em `text`; PDF pode trazer NUL | `Domain/Chunk.cs` | Aceito: requisito da fatia de extração (sanitizar NUL antes de criar o chunk) |
| Low | Só o caminho de duplicidade limpa o ChangeTracker | `DocumentRepository.AddAsync` | Corrigido: `finally { ChangeTracker.Clear(); }` |
| Low | `ListAsync` sem desempate | `DocumentRepository.ListAsync` | Corrigido: `.ThenByDescending(d => d.Id)` (Guid v7) |
| Low | `FrameworkReference Microsoft.AspNetCore.App` na Infrastructure | `RagApi.Infrastructure.csproj` | Aceito: removê-la quebra o restore (NU1102, transitivos `Microsoft.Extensions.*` 10.0.16 vêm do shared framework) |

## Verification against acceptance criteria

- AC1: `SchemaTests.Migration_creates_vector_extension_unique_hash_and_hnsw_index` (pg_extension + pg_indexes).
- AC2: `DocumentRepositoryTests.Add_list_and_delete_cascades_to_chunks`.
- AC3: `DocumentRepositoryTests.Search_returns_top_k_ordered_by_cosine_similarity` (scores 1,0 e √0,5).
- AC4: `DocumentRepositoryTests.Add_with_existing_hash_throws_duplicate_with_existing_id` (dois escopos, sem pré-checagem).
- AC5: `RagApi.UnitTests` (`DocumentTests`, `ChunkTests`).
- AC6: `HealthEndpointsTests` (`/health/live` e `/health/ready` com Postgres real).
- AC7: smoke `docker compose up --build` do zero: ready `Healthy`, live 200, 0 reinícios; desvio de secrets registrado no plan.md.
- Execução local: `dotnet test --solution RagApi.slnx -c Release` → 20/20 aprovados (após as correções da revisão).

## Scope check

Changed files all inside `repo_write_scope`: yes (`src/**`, `tests/**`, `Directory.Packages.props`, `.config/dotnet-tools.json`, `docker-compose.yml`, `deploy/db/init.sql`, `.env.example`, `.memory-bank/**`, pasta da task).

## Security review

Revisor independente (subagente, contexto novo, não o autor). Veredito: APPROVED, sem Critical/High/Medium.

- **I7:** sem `EnableSensitiveDataLogging`; `Include Error Detail` rejeitado em `BuildConnectionString` (o builder normaliza aliases); EF loga SQL sem valores de parâmetro; `/health/ready` com writer padrão (só status). Smoke: senha 0 vezes nos logs da API.
- **I8:** `SqlQuery` com `FormattableString` (vetor e topK viram parâmetros); sem `SqlRaw`/`FromSqlRaw`/`migrationBuilder.Sql`.
- **I9:** db sem `ports:`; API só em `127.0.0.1`.
- **I11:** API conecta como `ragapi_app` (`rolsuper/createdb/createrole = f` no smoke); `:'app_password'` é quoting literal do psql (sem injeção); secret ausente → role sem senha → API falha fechada.
- **Secrets:** Compose secrets de arquivo em `./secrets/` (git-ignorada); senha 0 vezes no `docker inspect`; connection string montada com `NpgsqlConnectionStringBuilder.Password` (escapa `;` e aspas); `git log -p` sem valores reais.
- **Hardening mantido:** `read_only`, `cap_drop: ALL`, `no-new-privileges`, uid 1654. `Gss Encryption Mode=Disable` sem impacto (sem Kerberos).
- **Dependências:** versões fixadas no CPM, lock files, `--locked-mode`; `dotnet-ef` 10.0.16 com `rollForward: false`; Design com `PrivateAssets=all`.

| Severity | Finding | Required action |
|---|---|---|
| Low | `ragapi_app` dono do schema `public`: após comprometimento da API, poderia plantar objetos que rodem como superuser se o admin operar nas tabelas | Aceito como residual (local); alvo de deploy: schema próprio do app, extensão em schema do superuser, `REVOKE CREATE ON SCHEMA public FROM PUBLIC` |
| Low | `chmod 644 secrets/*` deixa senhas legíveis a todos no host | Corrigido: `.env.example` indica 644 só em host de um usuário; 640 com grupo em host compartilhado |
| Low | Testcontainers conecta como superuser; I11 não é exercida no CI | Aceito: coberto pelo smoke manual (limitação registrada) |
| Low | Sem TLS entre API e db na rede do Compose | Aceito no local; deploy deve exigir `SSL Mode=VerifyFull` |

**Testes negativos:** duplicidade (23505 → `DuplicateDocumentException`, nada gravado do segundo documento); validações de entidade e de `SearchAsync` (dimensão, valores não finitos, vetor zero, topK fora de 1..40) nos testes unitários/de integração.

**Risco residual:** o role do app tem DDL e é dono dos objetos (necessário para migrations no startup); uma injeção SQL ainda pode alterar dados/schema, mas não escala a superuser sem ação do admin. Produção exige bundle de migrations com role separado, TLS e secrets fora de bind mount. I11 sem evidência automatizada no CI.

## Artifact review (plan.md, antes do Plan Gate)

Revisor independente (subagente novo), 2026-12-12: `CHANGES_REQUESTED`, 4 Medium, 6 Low; sem scope creep nem overengineering. Todos incorporados ao plan.md:
- Medium: `ChunkId`/`DocumentId` no `ChunkSearchResult` (AC3); `23505` filtrado pela constraint, tracker limpo e teste com dois contextos (AC4); Compose secret especificado com `target`, `uid`, `mode` e `POSTGRES_PASSWORD_FILE` (AC7); superuser do compose registrado como decisão D7 + invariante I11.
- Low: `ORDER BY` por distância e validação de `topK`/dimensão (AC3); valores finitos e norma > 0 (AC5); `ValueComparer` explícito e pacote `Pgvector` no plano B; `Include Error Detail` proibido e health com timeout/writer padrão (I7, AC6); `SaveChanges` único + `ExecuteDeleteAsync` (AC2); evidência do AC7 no review.md.
