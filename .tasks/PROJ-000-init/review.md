# Review — PROJ-000 (fatia 0: scaffold)

Revisor independente (subagente novo, só o diff `5427b68..HEAD` + papéis code-reviewer e security-reviewer), 2026-12-12. Correções do autor no commit `6d46c8c`.

## Result

`APPROVED` — código aprovado; achados de segurança resolvidos nesta branch.

## Code review

| Severity | Finding | Evidence | Resolução |
|---|---|---|---|
| Medium | SDK da imagem com tag flutuante, podendo divergir do `global.json`; CI não compilava a imagem | Dockerfile:4, global.json:3 | SDK fixado em `10.0.405-noble@sha256`; job `docker-build` no `ci.yml` |
| Low | Sem teste de ProblemDetails 404/500 | HealthEndpointsTests.cs | Fica para o critério 12, quando os endpoints existirem |
| Low | `AllowedHosts: "*"` | appsettings.json:8 | Sem deploy público (D5); restringir se houver deploy |

## Verification against acceptance criteria

Escopo desta fatia: scaffold (critérios de produto ficam para as fatias 1–8).
- Build Release sem avisos e `dotnet test`: 2/2 (`HealthEndpointsTests`).
- `docker compose up --build`: `/health/live` 200, `/health/ready` `Healthy`, rota inexistente → 404 em ProblemDetails, container com usuário 1654 e rootfs somente leitura, porta só em `127.0.0.1:8080`, Postgres sem porta no host, sem warnings no log.
- Revisor confirmou: `RestoreLockedMode` ativo no CI (`CI=true`), NU1901–NU1904 como erro, lock files coerentes com o Dockerfile, SHAs das actions batem com as tags.

## Scope check

Changed files all inside `repo_write_scope`: yes (`aip.py validate`: 31 arquivos, 20 padrões).

## Security review

Revisor independente (não o autor). Resultado inicial `CHANGES_REQUESTED`; todos os itens resolvidos ou aceitos abaixo.
- Invariantes verificadas nesta fatia: I9 (API só em loopback, Postgres sem porta) atendida; imagem não-root chiseled; OpenAPI só em Development; `.env` ignorado e sem segredo versionado; workflow com `contents: read`, `persist-credentials: false`, actions por SHA e sem `${{ }}` de entrada não confiável em `run:`; NuGet.config com fonte única e source mapping.

| Severity | Finding | Evidence | Resolução |
|---|---|---|---|
| Medium | Imagens sem digest; `pg18` sem semver deixa o Dependabot inerte | Dockerfile:1,4,18; docker-compose.yml:20 | Todas com tag + digest; banco em `0.8.4-pg18` |
| Low | Senha do Postgres na connection string via env | docker-compose.yml:14 | Aceito para dev local; `.env.example` proíbe `;` e aspas; compose secrets avaliados na fatia 1 |
| Low | Serviço api sem hardening de runtime | docker-compose.yml | `read_only`, `tmpfs /tmp`, `cap_drop: ALL`, `no-new-privileges` |
| Low | `.dockerignore` só cobria a raiz | .dockerignore | Padrões `**/` para segredos e artefatos |
| Info | Docker sem `groups` no Dependabot; CodeQL/Trivy/gitleaks ausentes | dependabot.yml; ci.yml | Grupos adicionados; CodeQL, Trivy e gitleaks entram na fatia 7, conforme o plano |

- Testes negativos: nenhum nesta fatia (não há entrada de usuário ainda); os das invariantes I1–I8/I10 entram nas fatias 2–6.
- Risco residual: NU1900 (feed de vulnerabilidades indisponível) quebra o CI — fail-closed, aceito. Até a fatia 7 não há scan de imagem (Trivy) nem SAST.

## Artifact review (plan.md, antes do Plan Gate)

Revisor independente (subagente novo, só plan.md + papel artifact-reviewer), 2026-12-12: `CHANGES_REQUESTED`, 2 High, 8 Medium, 5 Low, sem overengineering relevante.

| Sev | Achado | Resolução no plan.md |
|---|---|---|
| High | Sem timeout, retry nem mapeamento de erro do provedor; gravação parcial | Seção Resiliência; AC3/AC7 (503/504, transação só após embeddings); teste na fatia 4 |
| High | Compose pode expor API sem auth na LAN | I9, só `127.0.0.1`; Postgres sem porta |
| Medium | Corrida de duplicados → 500 | AC4 (hash antes da extração, 23505 → 409); risco residual |
| Medium | PDF sem texto | AC2 → 422; teste na fatia 2 |
| Medium | Status e limites do upload indefinidos | Tabela de erros, `RequestSizeLimit`, `MaxExtractedChars` |
| Medium | Timeout de parse inviável com PdfPig | Trocado por limites + limiter de concorrência |
| Medium | Resposta do LLM fora do contrato | AC7 (≥1 citação válida; JSON inválido/recusa → `answered=false`) |
| Medium | X-Forwarded-For forjado | I10 + limiter global |
| Medium | I6 sem valores nem teste | AC5, defaults em D6, teste na fatia 5 |
| Medium | I7 não verificável | I7 com proibições explícitas + teste com sentinela |
| Low | `--vulnerable` não falha o CI; ferramenta de secrets indefinida | NuGetAudit como erro; gitleaks por SHA + push protection |
| Low | Limites do modelo de embedding; pacote do tokenizer | Validação de options; `EmbeddingBatchSize`; pacote Cl100kBase |
| Low | Estratégia de migrations; arquivos fora do escopo | Seção Migrations; escopo ampliado |
| Low | Fake de embeddings não determinístico | AC14 |
| Low | I8 sem evidência | I8 restringe a `FromSql`/LINQ, checado na revisão |

Resolução feita pelo autor; nenhum achado em aberto. A conferência final cabe ao humano no Plan Gate.
