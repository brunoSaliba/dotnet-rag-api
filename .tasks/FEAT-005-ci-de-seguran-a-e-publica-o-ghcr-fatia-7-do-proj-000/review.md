# Review — FEAT-005

## Result

`APPROVED`, condicionado ao CI verde no PR e ao checklist pós-merge do AC5.

## Code review

Feita por um subagente revisor novo sobre a working tree: `ci.yml`, `publish.yml`, `.gitleaks.toml` e `architecture.md`.

Veredito APPROVED, sem Critical, High nem Medium. Os SHAs das actions foram conferidos contra as tags via `gh api`.

| Severity | Finding | Evidence | Required action |
|---|---|---|---|
| Low | Falha do `git ls-remote` deixava `MAIN_SHA` vazio e passava em silêncio | `publish.yml`, passo "Push de latest" | **Corrigido:** valida 40 hex, senão falha |
| Low | Commits intermediários podem ficar sem tag `<sha>` (o run pendente mais antigo é cancelado) | `concurrency` em `ci.yml`/`publish.yml` | **Aceito e documentado** em `architecture.md`; a `latest` continua correta |
| Low | `RepoDigests` do image store local podia divergir do registry | `publish.yml`, passo "Push da tag imutável" | **Corrigido:** o digest vem de `docker buildx imagetools inspect` e é validado |
| Low | O `main` local estava defasado; diffs devem usar `origin/main` | — | Sem ação no código |

## Verification against acceptance criteria

- **AC1 (CodeQL):** job `codeql` com `security-extended` e build manual. Evidência: run do PR (pendente).
- **AC2 (gitleaks):** evidência local com a mesma imagem por digest e os mesmos argumentos, incluindo `--config`:
  - repo temporário com segredo falso de formato AWS: `leaks found: 2`, **exit 1** (teste negativo);
  - clone do histórico real (35 commits) com `.gitleaks.toml`: `no leaks found`, exit 0;
  - sem a exceção, o histórico real tem 1 falso positivo: `generic-api-key` na prosa de `production-change.md:3`.
  Evidência no CI: run do PR (pendente).
- **AC3 (dependências):** NuGetAudit inalterado (erro no restore); job `dependency-review` só em PR com `fail-on-severity: low`. Evidência: run do PR (pendente).
- **AC4 (Trivy no CI):** `docker-build` + Trivy com `HIGH,CRITICAL`, `--ignore-unfixed`, `--exit-code 1`. Evidência: run do PR (pendente).
- **AC5 (publicação):** filtros do `workflow_run` revisados (code e security review). Checklist pós-merge (humano):
  1. run do `publish` verde;
  2. digest no job summary;
  3. `docker pull ghcr.io/brunosaliba/dotnet-rag-api/api:<sha>`.
- **AC6 (privilégio mínimo):** revisado. `permissions` por job, `persist-credentials: false` e `timeout-minutes` em todos os jobs.
- **AC7 (fixação):** revisado. Actions por SHA de 40 caracteres e imagens de ferramenta por digest.
- **AC8 (Memory Bank):** `architecture.md`, seções **CI** e **Publish**.

## Scope check

Changed files all inside `repo_write_scope`: yes. São eles `.github/workflows/ci.yml`, `.github/workflows/publish.yml`, `.gitleaks.toml`, `.memory-bank/system/architecture.md` e `.tasks/FEAT-005-*/**`. Nada em `src/`, `tests/` ou `Dockerfile`.

## Security review

Escrita por um subagente revisor independente, que não participou da autoria. O escopo foi `ci.yml`, `publish.yml` e `.gitleaks.toml` contra o threat model do `plan.md` (S1–S7). Repositório público; a `main` está sem proteção (API: 404 "Branch not protected").

**Invariantes:**

- **S1 — PASS:**
  - workflow com `contents: read`;
  - só o `codeql` tem `security-events: write`;
  - sem `pull_request_target`;
  - `packages: write` só no job de `publish.yml`, que é acionado por `workflow_run`, com `permissions: {}` no workflow.
- **S2 — PASS:**
  - o `if` exige `conclusion == success`, `event == push`, `head_branch == main` e `head_repository == github.repository`, e (após B1) `path == .github/workflows/ci.yml`;
  - PR de fork vindo de uma branch chamada `main` chega como `event = pull_request` e é barrado; o `schedule` também não publica;
  - build e Trivy rodam antes do login e do push.
- **S3 — PASS:**
  - `${{ }}` aparece só em `concurrency`, `env:`, `with:` e `if:`;
  - `HEAD_SHA` é validado com `^[0-9a-f]{40}$`;
  - `base_ref` entra via `env:`.
- **S4 — PASS:**
  - actions fixadas por SHA de 40 caracteres;
  - imagens por tag + digest, que conferem com o registry em 2026-12-13;
  - assinatura cosign **não** verificada (residual).
- **S5 — PASS:** token via `env` + `--password-stdin`, `persist-credentials: false` e `docker logout` com `if: always()`.
- **S6 — PASS:**
  - sem `continue-on-error`;
  - Trivy e gitleaks usam `--exit-code 1`;
  - falha no download do DB do Trivy derruba o job;
  - falha do `ls-remote` ou do digest derruba o job.
- **S7 — PASS:**
  - checkout em `workflow_run.head_sha`;
  - `latest` só se `head_sha` ainda for o HEAD da `main`, como retag remoto do digest;
  - publish serializado.
- **Mounts — PASS:** Trivy monta só o tarball `:ro`; gitleaks roda com `--network none`, repo e config `:ro` e uid do runner; sem `docker.sock`.

**Achados e tratamento:**

- **M1 (Médio) — corrigido.** O gitleaks lia o `.gitleaks.toml` da árvore do PR, então um PR podia alargar o allowlist e calar o próprio scan.
  - Agora a config vem de `origin/<base>` via `--config`.
  - Única exceção: o bootstrap. Se a base ainda não tem o arquivo (só este PR), usa o da árvore e emite um warning.
  - Evidência: re-teste local com `--config`, histórico real exit 0 e teste negativo exit 1.
- **B1 (Baixo) — corrigido.** Filtro `workflow_run.path == '.github/workflows/ci.yml'`, para que um workflow novo chamado `ci` não dispare o publish.
- **B2 (Baixo) — corrigido.** A tag `<sha>` não é sobrescrita se já existir (re-run). `latest` aponta para o digest do registry, não para um rebuild local.
- **B3 (Baixo) — documentado.** Um commit intermediário pode ficar sem tag `<sha>`.
- **Info (fora do escopo):** `ai-governance.yml` interpola step outputs em `run:`. Os valores são restritos por regex ou choice, então não é explorável hoje. Ali o checkout está na v4, sem `persist-credentials: false`. Sugestão de task própria.
- **Allowlist do gitleaks — aceitável.** Usa AND entre a regra `generic-api-key`, o path exato e a frase literal. Só esconderia um segredo genérico na mesma linha dessa frase nesse arquivo; as demais regras continuam valendo.

**Aceitação de risco (humano, 2026-12-13):** CVE-2026-136270 (glibc HIGH, com correção no Ubuntu) na imagem base chiseled, que ainda não teve rebuild pela Microsoft.
- Está ignorada só por ID, com `exp:2026-12-27`, via `TRIVY_ACCEPTED` em `ci.yml` e `publish.yml`.
- Expira sozinha, e o Trivy volta a falhar.
- Não é explorável no contexto: precisa de um binário setuid, e a imagem chiseled não tem nenhum; o processo roda com uid não-root.
- Follow-up: atualizar o digest da imagem base quando a Microsoft publicar.
- Revisão independente do delta: APROVADO, sem Critical, High ou Medium.
  - Low: o ignore por ID vale para qualquer pacote com essa CVE. Aceito, porque é a mesma CVE.
  - Low: a exceção está duplicada nos dois workflows; atualizar juntos.
  - Info: `exp:` vence às 00:00 UTC de 27/12.

**Risco residual:**

- `--ignore-unfixed` aceita CVE HIGH/CRITICAL sem correção na base da Microsoft; o scan semanal reavalia.
- O DB do Trivy é confiável por premissa.
- Os digests das ferramentas são atualizados à mão, sem cosign.
- Não há proveniência nem assinatura da imagem.
- **A `main` está sem proteção:** quem tem write pode alterar o `ci.yml` e, com ele, o gate do publish. Recomendação ao humano: proteger a `main` com checks obrigatórios, ligar as Dependabot security updates e decidir a visibilidade do pacote GHCR.

**Evidência de teste negativo:** gitleaks local (exit 1 com segredo falso, mesma imagem, args e `--config`). No PR, o log precisa mostrar que o `publish` não roda (pendente, no run do PR).

**Veredito:** aprovável. Nenhum Critical ou High aberto; M1, B1 e B2 corrigidos, B3 documentado.
