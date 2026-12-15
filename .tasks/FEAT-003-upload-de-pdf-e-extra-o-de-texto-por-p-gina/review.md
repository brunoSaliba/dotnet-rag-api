# Review — FEAT-003 Upload de PDF e extração de texto

## Result

`APPROVED`. Todos os achados das revisões finais foram corrigidos ou registrados como risco residual. A aprovação final é a revisão humana do PR, que inclui a `## Security review`.

## Code review

Subagente novo, sobre `3668b60..5a1a1e2` (parse em processo isolado). Revisões anteriores da fatia: CHANGES_REQUESTED (3 Medium) e depois APPROVED, com 4 Low (dois corrigidos, dois registrados em `plan.md`).

| Severity | Finding | Evidence | Required action |
|---|---|---|---|
| High | O teste de cancelamento lia o PID do probe e passava sem testar | `FakePdfWorker/Program.cs`, `PdfWorkerIsolationTests.cs` | Corrigido: PID só fora do probe, escrita atômica, e o teste confere que o worker estava vivo antes de cancelar |
| Medium | `process.Start()` fora do try virava 500 | `ProcessPdfTextExtractor.RunAsync` | Corrigido: falha `Start` → `ProcessingLimit` |
| Medium | `AggregateException` do `Kill` ou de pipes escapava do `finally` e pulava o reap | `KillAndReapAsync` | Corrigido: a limpeza engole tudo |
| Low | `pages: []` deixava o worker escolher o 422 | `PdfWorkerProtocol.Interpret` | Corrigido: o pai exige ≥ 1 página e o worker devolve `Malformed` |
| Low | O teste com o worker real exigia `InvalidOutput` (instável num runner lento) | `PdfWorkerIsolationTests` | Corrigido: aceita qualquer `PDF worker failed:` |
| Low | `ReferenceOutputAssembly=false` não aplicado; testes "unitários" no projeto de integração | csproj, `PdfWorkerProtocolTests` | Registrado como desvio em `plan.md` |

## Verification against acceptance criteria

- **AC1** (válido → 200, nada gravado): `Valid_pdf_returns_preview_and_persists_nothing`; no smoke do compose, `contrato.pdf` → 200 com 2 páginas e 79 caracteres.
- **AC3** (sem texto → 422): teste 422 de `UploadDocumentTests`.
- **AC4** (duplicado → 409): `Already_stored_pdf_returns_409_with_existing_id_before_extraction`.
- **I1:** testes 413, 415 (×2), 400 (dois arquivos, vazio, malformado, páginas, texto); extrator: cifrado, orçamento, LZW, forms, Type3.
- **I2:** `TextSanitizerTests` (CR/LF, RLO, zero-width, truncamento).
- **I7:** sentinela ausente da resposta e dos logs; o stderr do worker não é logado (`Megabytes_of_stderr_without_newline_are_drained_and_discarded`).
- **I12:** `Uploads_above_concurrency_limit_get_429_without_queueing`.
- **I13:** `Failing_worker_becomes_400_and_is_killed_while_api_keeps_serving`, com os modos crash, hang, flood-stdout, garbage, forged-reason e alloc. Mais `Cancelled_request_kills_the_worker` e `Real_worker_stack_overflow_is_contained_in_the_child`.
- **I14:** `Untrusted_worker_output_that_does_not_match_the_protocol_is_processing_limit` (14 casos); allowlist do ambiente e heap em hex.
- **Suíte completa** (local, Windows): 26 unitários e 63 de integração, todos verdes. O CI roda no Linux.
- **Smoke do compose:**
  - probe e checagem de memória ok, `/health/ready` 200;
  - PDF válido → 200; cadeia de 20 mil forms → 400 (filho com exit 134);
  - `/health/live` 200 e `RestartCount` 0;
  - `init`, `cpus=2`, `pids_limit=256`, 1 GiB, rootfs só leitura;
  - nenhum Warning de prioridade ou de `oom_score_adj`.

## Scope check

Changed files all inside `repo_write_scope`: yes. Os arquivos tocados ficam em `src/**`, `tests/**`, `docker-compose.yml`, `Directory.Packages.props`, `.memory-bank/**` e na pasta da task. D10 (a) não exigiu `Dockerfile` nem `.slnx`.

## Security review

Revisões independentes (subagentes novos, sem participação do autor), em 4 rodadas:
1. **Parse no processo da API:** High (bypass do limite por stream), 2 Medium e 3 Low, corrigidos em `ef6af07`.
2. Mais dois High (streams sem filtro, divergência na pilha de recursos) e um Medium (Type3), corrigidos em `0d5af8c` e `495970b`.
3. **CHANGES_REQUESTED de novo:** contagem de `Do` com comentários, StackOverflow por cadeia de forms, Type3 por código. O humano escolheu voltar ao Planning: D9 (b), parse em processo isolado.
4. **Processo isolado** (`3668b60..5a1a1e2`): nenhum Critical ou High. Achados:
   - **Medium:** conta de memória errada e `oom_score_adj` sem verificação. Corrigido: heap da API em 256 MB, checagem no startup, `oom_score_adj` aplicado pelo pai, com Warning se falhar e asserção no Linux.
   - **Medium:** "CPU limitada" prometia demais. Corrigido: nice 10 no filho e texto do I13 ajustado no risco residual.
   - **Low:** start fora do try (corrigido); slot solto antes da memória se o reap passar de 5 s (residual); RCE no worker ≈ comprometer a API (residual explícito, mais `pids_limit`); heap da API só no compose (Memory Bank atualizado, e a checagem no startup protege outros alvos).

**Verificado sem achado na rodada 4:**
- heap em hex correto, e as variáveis `DOTNET_` têm precedência sobre o runtimeconfig;
- ambiente do filho limitado à allowlist;
- sem injeção (`ArgumentList`, só inteiros);
- pipes em paralelo, teto de saída, kill e reap antes de soltar o slot, watchdog e `init`;
- I14 restrito a 6 motivos e a páginas revalidadas;
- I7 sem stderr nem conteúdo no log.

**Risco residual** (detalhes em `plan.md`, "Desvios na implementação do replanejamento"):
- um RCE no PdfPig compromete o container (segredos, banco, a API);
- um atacante segura os 2 slots por 20 s em ciclo até o rate limit por IP (fatia 6);
- a cota de CPU é compartilhada;
- o parse estrito rejeita alguns PDFs reais.

## Artifact review (plan.md, antes do Plan Gate)

- **Plano original:** revisor independente devolveu CHANGES_REQUESTED (1 High, 4 Medium, 3 Low), todos incorporados. O High virou a decisão D9.
- **Replanejamento D9 (b):** CHANGES_REQUESTED (3 High, 6 Medium, 4 Low), todos incorporados antes do segundo Plan Gate, aprovado em 2026-12-13.
