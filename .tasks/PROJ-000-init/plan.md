# Plan — PROJ-000 API RAG .NET

Status: **Decisões D1–D6 aceitas pelo humano em 2026-12-12 (todas as recomendações). Aguardando revisão independente e Plan Gate.** Nenhum código de aplicação antes da aprovação.

## Discovery

- **Problema:** perguntar em linguagem natural sobre PDFs e receber respostas com fontes verificáveis (documento, página, trecho).
- **Sucesso:** projeto de portfólio que um avaliador clona, sobe com `docker compose up` e entende/defende cada decisão; CI verde; README claro.
- **Atores:** um único usuário anônimo (sem auth no MVP); operador que configura a chave do provedor de LLM.
- **Fluxos:** (1) upload → extração → chunking → embeddings → gravação; (2) pergunta → busca vetorial → prompt → resposta + fontes ou "não sei"; (3) listar/remover documentos.
- **Integrações:** OpenAI e Azure OpenAI (chat + embeddings), PostgreSQL + pgvector.
- **Dados:** texto extraído de PDFs enviados pelo usuário (classificação: *Confidential* por padrão, pois o conteúdo é desconhecido); perguntas; logs operacionais sem conteúdo.
- **Deploy:** imagem publicada no GHCR; execução local via Docker Compose. Deploy público: decisão D5.
- **Fora do escopo:** autenticação, multi-tenant, frontend, formatos além de PDF, OCR.
- **Premissas (reversíveis):** PDFs com camada de texto (sem OCR); idioma livre; um único corpus compartilhado.

## Goal and acceptance criteria

1. `POST /documents` (multipart, 1 PDF) valida antes de qualquer custo de IA, conforme a tabela de erros abaixo; válido → 201 com id, nome, páginas, chunks.
2. Chunking por tokens com tamanho e sobreposição configuráveis, dentro de cada página; cada chunk guarda documento, página e índice. PDF sem texto extraível (zero chunks) → 422, nada gravado.
3. Embeddings gerados em lotes de `EmbeddingBatchSize` e gravados no pgvector em **uma transação aberta só depois de todos os embeddings**; falha/timeout do provedor → 503/504 ProblemDetails e nada gravado.
4. PDF duplicado (mesmo SHA-256, checado **antes** da extração) → 409 com id existente, sem custo de embedding; corrida concorrente que viola `sha256 unique` (Postgres 23505) → 409.
5. `POST /ask` com corpo `{ "question": string }` (1..`MaxQuestionChars`; top-k definido só no servidor) retorna `answer`, `answered` e `sources[]` (documentId, nome, página, trecho, score). Pergunta inválida → 400 sem chamada de IA.
6. Sem chunk com similaridade ≥ `MinSimilarity` → `answered=false` com mensagem padrão **sem chamar o LLM**.
7. Se o LLM declarar contexto insuficiente → `answered=false`. Ids citados são filtrados para os chunks recuperados; `answered=true` exige ≥1 citação válida após o filtro, senão `answered=false`. JSON inválido, recusa ou content filter → `answered=false` sem expor o texto bruto do modelo. Falha/timeout do provedor → 503/504.
8. `GET /documents` lista; `DELETE /documents/{id}` remove documento e chunks (204/404).
9. Log estruturado por requisição de IA: tokens de entrada/saída, latência, custo estimado (preços em configuração), sem conteúdo do documento nem da pergunta.
10. `/health/live` e `/health/ready` (Postgres).
11. Rate limit por IP em `/ask` e `POST /documents` → 429 ProblemDetails.
12. Erros sempre em ProblemDetails (RFC 9457), sem stack trace fora de Development.
13. Nenhum segredo no repositório; `.env.example` documentado; CI com secret scanning, auditoria de dependências, SAST e scan de imagem.
14. Testes: chunking, montagem de prompt, regra "não sei", fluxo ingestão + consulta (integração com Postgres real via Testcontainers e LLM falso). O fake de `IEmbeddingGenerator` gera vetores determinísticos por texto (mapa texto→vetor fixo) para controlar a similaridade; o fake de `IChatClient` retorna respostas roteirizadas ou lança exceção.

### Tabela de erros do upload

| Causa | Status |
|---|---|
| Corpo acima de `MaxFileSizeMb` (`RequestSizeLimit` no endpoint, antes do buffer) | 413 |
| Sem arquivo, mais de um arquivo | 400 |
| Magic bytes diferentes de `%PDF-` | 415 |
| PDF malformado, cifrado, páginas > `MaxPages`, texto > `MaxExtractedChars` | 400 |
| Zero texto extraível | 422 |
| Duplicado | 409 |
| Provedor de IA indisponível / timeout | 503 / 504 |

## Architecture

### Stack (versões verificadas em 2026-12-12)

- **.NET 10 (LTS, suporte até nov/2028)**. .NET 11 é STS; não usar.
- ASP.NET Core **Minimal APIs** (validação nativa no .NET 10), ProblemDetails, RateLimiter e HealthChecks nativos.
- **D1 — Abstração de IA:** recomendado `Microsoft.Extensions.AI` (`IChatClient`, `IEmbeddingGenerator`) + `Microsoft.Extensions.AI.OpenAI` + `Azure.AI.OpenAI`. Semantic Kernel não é necessário (ver justificativa na apresentação).
- **D2 — Vetores:** recomendado EF Core 10 + Npgsql + `Pgvector.EntityFrameworkCore` (migrations, SQL explícito, índice HNSW controlado).
- PDF: `UglyToad.PdfPig` (Apache-2.0, .NET puro, texto por página).
- Tokens: `Microsoft.ML.Tokenizers` (chunking e contagem de tokens).
- Testes: xUnit v3, Testcontainers (`pgvector/pgvector`), `WebApplicationFactory`, fakes de `IChatClient`/`IEmbeddingGenerator`. Sem FluentAssertions (licença comercial na v8) nem MediatR/AutoMapper.
- Logging: `ILogger` nativo com console JSON e `LoggerMessage` source generator.

### Projetos (D4 — recomendado 3 + testes)

```
src/RagApi.Api            HTTP: endpoints, validação de upload, ProblemDetails, rate limit, health, DI
src/RagApi.Application    Casos de uso (Ingest, Ask, List, Delete), Chunker, PromptBuilder, regra "não sei",
                          entidades Document/Chunk (pasta Domain), portas (IDocumentRepository, IPdfTextExtractor)
src/RagApi.Infrastructure EF Core/pgvector, PdfPig, registro de provedores OpenAI/Azure OpenAI
tests/RagApi.UnitTests
tests/RagApi.IntegrationTests
```

Regra de dependência: Api → Application ← Infrastructure. Application depende só de abstrações (inclusive `Microsoft.Extensions.AI.Abstractions`).

### Dados

- `documents(id uuid, file_name, sha256 unique, page_count, chunk_count, created_at)`
- `chunks(id uuid, document_id fk on delete cascade, page_number, chunk_index, content text, token_count, embedding vector(N))`
- Índice HNSW `vector_cosine_ops`; busca por distância cosseno (`<=>`). N fixado pelo modelo de embedding (padrão `text-embedding-3-small`, 1536). Trocar modelo = nova migration + reindexação.
- PDF original **não** é armazenado (só texto extraído + hash): menor superfície de dados.

### Fluxos

- **Ingestão (D3 — recomendado síncrona no MVP):** validar → extrair texto por página → chunk → embeddings em lote → gravar em transação → 201.
- **Consulta:** embedding da pergunta → top-k por cosseno → filtro `MinSimilarity` → (vazio: "não sei") → prompt com chunks delimitados → saída estruturada JSON `{answered, answer, citedChunkIds}` → validar ids → resposta.

### Resiliência

Chamadas ao provedor com timeout por tentativa e retry limitado com backoff (`Microsoft.Extensions.Http.Resilience` no `HttpClient` do SDK). Exceções do provedor são mapeadas para 503/504 por um `IExceptionHandler`, com mensagem genérica (sem corpo da requisição/resposta). Upload com limiter de concorrência (2 simultâneos) para conter custo de CPU do parse, já que o PdfPig é síncrono e não cancelável.

### Configuração e segredos

`Rag:Chunking` (`ChunkTokens`, `OverlapTokens`), `Rag:Retrieval` (`TopK`, `MinSimilarity`, `MaxQuestionChars`), `Rag:Upload` (`MaxFileSizeMb`, `MaxPages`, `MaxExtractedChars`), `Ai:Provider` (`OpenAI`|`AzureOpenAI`), modelos, endpoint, `EmbeddingBatchSize`, `Ai:Pricing`. Validação no startup (fail fast): `OverlapTokens < ChunkTokens ≤ 8191` (limite do modelo de embedding), valores positivos. Chave só por variável de ambiente / user-secrets / `.env` local (git-ignorado).

### Migrations

Aplicadas no startup (`Database.MigrateAsync`) apenas no ambiente local/compose, onde o usuário do banco é o dono do schema. A imagem do `pgvector/pgvector` já traz a extensão; a migration roda `CREATE EXTENSION IF NOT EXISTS vector`. Para ambientes reais, o caminho documentado é o *migration bundle* com usuário privilegiado separado (próximo passo).

### Observabilidade

Log por chamada de IA (operação, modelo, tokens, latência, custo estimado, correlation id). Health: live sem dependências; ready checa Postgres (não checa o LLM, para não gerar custo nem acoplar disponibilidade).

### Deploy / CI

- `Dockerfile` multi-stage, imagem runtime não-root (chiseled), `docker-compose.yml` local com API + `pgvector/pgvector`: API publicada só em `127.0.0.1:<porta>`; Postgres sem porta publicada (o acesso para dev, quando necessário, também só em `127.0.0.1`); credenciais via `.env`.
- **D5:** recomendado sem deploy público no MVP; apenas publicação da imagem no GHCR.
- GitHub Actions: `ci.yml` (build, testes, NuGetAudit com `NuGetAuditMode=all` e NU1901–NU1904 como erro, CodeQL C#, gitleaks fixado por SHA; secret scanning + push protection do GitHub ativados nas configurações do repositório), `publish.yml` (push em `main`: build, scan Trivy, push GHCR com `GITHUB_TOKEN` e `packages: write` só nesse job). Actions fixadas por SHA; permissões mínimas.

## Threat model

- **Ativos / classificação:** texto dos PDFs (Confidential), chave do provedor de LLM (Secret), orçamento de API (custo), integridade das respostas, banco.
- **Entradas controladas pelo atacante:** arquivo PDF (bytes e nome), texto da pergunta, conteúdo dos PDFs que chega ao prompt, cabeçalhos HTTP (IP para rate limit).
- **Invariantes de segurança:**
  - I1 Arquivo não-PDF (magic bytes), acima do tamanho ou de páginas, cifrado ou malformado é rejeitado antes de embeddings.
  - I2 Nome do arquivo nunca é usado como caminho; é truncado e tratado só como metadado.
  - I3 Conteúdo de documento entra no prompt apenas como dado delimitado; o modelo não tem tools/function calling.
  - I4 Fontes retornadas ⊆ chunks recuperados nesta consulta (ids citados pelo modelo são validados).
  - I5 Sem contexto acima do limiar, o LLM não é chamado.
  - I6 Endpoints de IA têm rate limit por IP e um limiter global de custo; pergunta > `MaxQuestionChars` → 400 sem chamada de IA; top-k só do servidor.
  - I7 Segredos e conteúdo de documentos/perguntas não aparecem em logs nem em ProblemDetails. Proibidos: `EnableSensitiveDataLogging`, log de parâmetros do Npgsql, HTTP logging de corpo, repasse de mensagens de exceção do SDK de IA.
  - I8 Acesso a dados só via LINQ (com pgvector) ou `FromSql`/`SqlQuery` interpolados; `FromSqlRaw`/`ExecuteSqlRaw` com concatenação proibidos (checado na revisão).
  - I9 Compose publica portas só em `127.0.0.1`; Postgres sem porta pública.
  - I10 `X-Forwarded-For` só é considerado com `KnownProxies`/`KnownNetworks` configurados; sem isso, o IP é o da conexão.
- **Abusos → mitigação → evidência:**
  - PDF malicioso / bomba de descompressão → `RequestSizeLimit`, limites de páginas e `MaxExtractedChars`, limiter de concorrência no upload, try/catch → 400 → teste negativo I1.
  - Vazamento de conteúdo em logs/erros → configuração de logging restrita + `IExceptionHandler` genérico → teste de integração com logger de captura e string sentinela na pergunta e no PDF (I7).
  - Bypass do rate limit com `X-Forwarded-For` forjado → I10 + limiter global → revisão de configuração.
  - Prompt injection no documento ("ignore as instruções…") → delimitadores, instrução de sistema, remoção de delimitadores forjados no texto, sem tools, saída estruturada validada → teste de PromptBuilder (I3) e de validação de citações (I4).
  - Abuso de custo (pergunta gigante, flood) → rate limit, tamanho máximo, "não sei" sem LLM → testes 429 e I5.
  - Vazamento de chave → env/user-secrets, `.env` ignorado, secret scanning no CI, nenhum log de options.
  - SQL injection → EF Core parametrizado (I8).
  - Supply chain → Dependabot, auditoria NuGet, CodeQL, Trivy, Actions por SHA, imagem não-root.
- **Raio de dano da credencial:** chave do LLM permite gasto na conta → usar chave dedicada com limite de gasto no provedor (recomendação no README).
- **Risco residual / premissas:** prompt injection não é eliminável — um documento malicioso pode enviesar respostas sobre ele próprio; sem auth, qualquer cliente com acesso à API pode enviar, ler e apagar documentos do corpus compartilhado (aceitável apenas sem exposição pública — D5); texto dos PDFs é enviado ao provedor de LLM; rate limit por IP é contornável atrás de proxy/NAT; uploads duplicados simultâneos podem pagar embeddings duas vezes antes do 409 (custo baixo, aceito); o provedor Azure OpenAI não é exercitado no CI (só por configuração, documentado no README).

## Bootstrap plan e fatias de entrega

Cada fatia = uma task e um PR pequeno, com explicação dos conceitos no PR.

| # | Fatia | Testes |
|---|---|---|
| 0 | Scaffold: solução, `global.json`, `Directory.Build.props` (nullable, warnings as errors, analyzers), Central Package Management, Api mínima com ProblemDetails + health, Dockerfile, compose, `.env.example`, `ci.yml`, Dependabot (`nuget`, `docker`, `github-actions`) | 1 smoke de health |
| 1 | Persistência: entidades, DbContext, pgvector, migration, HNSW, repositório | integração Testcontainers |
| 2 | Upload + extração PDF (tabela de erros, I1/I2) | negativos I1/I2, PDF sem texto → 422 |
| 3 | Chunker por tokens + validação de options | unitários de chunking |
| 4 | Provedores de IA (OpenAI/Azure) + resiliência + ingestão ponta a ponta + duplicados + listar/remover | integração ingestão, falha do provedor → 503 sem gravação |
| 5 | Consulta: retrieval, PromptBuilder, saída estruturada, "não sei", fontes | prompt, I3, I4, I5, I6, resposta fora do contrato, fluxo ingestão+consulta |
| 6 | Observabilidade (tokens/latência/custo) + rate limiting | 429, I7 (logger de captura + sentinela) |
| 7 | CI de segurança + publicação GHCR (CodeQL, Trivy, publish) | pipeline verde |
| 8 | README pt + seção en, Mermaid, exemplos, decisões, limitações | — |

## Repository write scope (proposto)

`src/**`, `tests/**`, `RagApi.slnx`, `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `Dockerfile`, `.dockerignore`, `docker-compose.yml`, `.env.example`, `.github/workflows/ci.yml`, `.github/workflows/publish.yml`, `.github/dependabot.yml`, `README.md`, `.gitignore`, `.editorconfig`, `NuGet.config` (package source mapping), `.config/dotnet-tools.json` (dotnet-ef), `.memory-bank/**`, `.tasks/PROJ-000-init/**`.

## Dependency / supply-chain changes

Novas: EF Core 10 + Npgsql + Pgvector.EntityFrameworkCore, Microsoft.Extensions.AI(+OpenAI), Azure.AI.OpenAI, Microsoft.Extensions.Http.Resilience, PdfPig, Microsoft.ML.Tokenizers + Microsoft.ML.Tokenizers.Data.Cl100kBase, ferramenta local dotnet-ef, xUnit v3, Testcontainers.PostgreSql, Microsoft.AspNetCore.Mvc.Testing. Todas populares, licenças permissivas; versões fixadas via Central Package Management.

## Decisões (aceitas pelo humano em 2026-12-12, opção recomendada em todas)

- D1 Microsoft.Extensions.AI (recomendado) × Semantic Kernel
- D2 EF Core + Pgvector.EntityFrameworkCore (recomendado) × Microsoft.Extensions.VectorData + CommunityToolkit.VectorData.PgVector
- D3 Ingestão síncrona (recomendado) × assíncrona (202 + BackgroundService + status)
- D4 3 projetos (recomendado) × 4 com Domain separado
- D5 Sem deploy público no MVP (recomendado) × deploy na VPS (exige auth por API key antes)
- D6 Padrões: 10 MB, 100 páginas, chunk 500 tokens / overlap 75, top-k 5, `/ask` 10 req/min/IP, upload 5 req/min/IP
- Complementos pós-revisão (defaults técnicos, configuráveis): `MaxExtractedChars` 2.000.000, `MaxQuestionChars` 1.000, `MinSimilarity` 0,30 (calibrar com dados reais), `EmbeddingBatchSize` 64, limiter global 60 req/min em endpoints de IA, 2 uploads simultâneos.
