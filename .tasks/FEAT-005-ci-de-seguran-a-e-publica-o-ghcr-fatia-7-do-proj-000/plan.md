# Plan — FEAT-005: CI de segurança e publicação no GHCR (fatia 7 do PROJ-000)

Origem: `.tasks/PROJ-000-init/plan.md` (Deploy / CI, critério 13, fatia 7, D5: sem deploy público, só imagem no GHCR). Padrão de imagem: `.ai/deployment-standard.md`.
Classificação: `aip.py classify` → FEATURE, sensível (workflows e Dockerfile).

## Goal and acceptance criteria

Hoje o CI só faz restore (com NuGetAudit), build, testes e `docker build`. Falta SAST, secret scanning no CI, scan da imagem, revisão de dependências no PR e publicação da imagem.

- AC1 **SAST:** CodeQL C# (`setup-dotnet` antes do `init`, build manual com `dotnet build --no-incremental`, `queries: security-extended`) roda em PR, em push na `main` e semanalmente; alerta de segurança aparece em *Security → Code scanning*.
- AC2 **Secrets:** gitleaks varre o histórico completo do branch em PR e push; qualquer achado falha o job. O relatório sai com `--redact`.
- AC3 **Dependências:** NuGetAudit continua erro no restore (já existe). Em PR, `dependency-review-action` falha com vulnerabilidade de severidade `low` ou acima em dependência nova ou alterada que o dependency graph enxergar (Actions sempre; NuGet só no que o graph resolver: com Central Package Management e lock files a cobertura não é garantida, e o controle efetivo para NuGet é o NuGetAudit).
- AC4 **Imagem:** o job `docker-build` do CI salva a imagem e roda Trivy sobre ela; vulnerabilidade `HIGH`/`CRITICAL` com correção disponível falha o job.
- AC5 **Publicação:** `publish.yml` só publica um commit da `main` que passou no CI inteiro. Gatilho `workflow_run` com `workflows: [ci]` e `types: [completed]`; o job exige `workflow_run.event == 'push'`, `head_branch == 'main'`, `conclusion == 'success'` e `workflow_run.head_repository.full_name == github.repository`.
  - Checkout com `ref: workflow_run.head_sha`, e a tag `<sha>` vem do mesmo campo, nunca de `github.sha` (que no `workflow_run` é o HEAD da `main`).
  - Reconstrói a imagem, roda Trivy de novo (gate antes do push) e publica `ghcr.io/brunosaliba/dotnet-rag-api/api:<sha>`.
  - `:latest` só é movida se `head_sha` ainda for o HEAD atual da `main` (`git ls-remote`, sem token). Run atrasado ou re-run de commit antigo publica só `:<sha>`.
  - O digest vai para o *job summary*.
- AC6 **Mínimo privilégio:** `permissions: {}` ou `contents: read` no nível do workflow. `packages: write` só no job de publish e `security-events: write` só no job do CodeQL. Todo `checkout` com `persist-credentials: false`. Todo job com `timeout-minutes`.
- AC7 **Supply chain:** toda action fixada por SHA de commit com comentário de versão. Imagens de ferramenta (Trivy, gitleaks) rodadas por `docker run` fixadas por digest, sem socket do Docker montado e o gitleaks com `--network none`.
- AC8 Memory Bank (`architecture.md`, linha **CI:**) descreve o pipeline e os ajustes manuais pendentes.

Fora do escopo (decisão humana, recomendada no PR): proteger a `main` com checks obrigatórios; ativar *Dependabot security updates*; tornar o pacote GHCR público. Também ficam fora: deploy na VPS (D5) e atestado de proveniência e SBOM (não pedidos no PROJ-000; ficam como sugestão).

## Architecture

Muda só o pipeline. Não muda nenhum componente da aplicação.

- `ci.yml` (PR, push `main`, `schedule` semanal):
  - `build-test`: sem mudança;
  - `docker-build`: passa a rodar Trivy;
  - `gitleaks`: job novo;
  - `codeql`: job novo;
  - `dependency-review`: job novo, só em PR.
  O `schedule` reavalia NuGetAudit, Trivy e CodeQL contra CVEs novos, sem mudança no código.
  `concurrency` passa a `cancel-in-progress: ${{ github.event_name == 'pull_request' }}` e o group inclui `github.event_name`. Assim o cron não cancela o CI de push na `main`, o que deixaria de publicar a imagem sem aviso.
  Permissões de job substituem as do workflow, então `codeql` e `publish` repetem `contents: read`.
- `publish.yml`: novo. Gatilho `workflow_run` (`ci` completed). O fluxo é docker build com labels OCI (`source`, `revision`), Trivy, `docker login` com `GITHUB_TOKEN` via stdin, push das tags `<sha>` e `latest`, digest no summary e `docker logout` com `if: always()`.
- `concurrency` no publish sem `cancel-in-progress`, para não deixar push pela metade.
- Dockerfile não muda: as labels entram via `docker build --label`.

## Threat model

- **Assets / dados:**
  - `GITHUB_TOKEN`: escrita em packages no job de publish;
  - a integridade da imagem publicada, que é o artefato que um avaliador vai rodar;
  - o código e o histórico, que podem conter segredos;
  - os alertas de code scanning.
  Não há dado de usuário no CI.
- **Entradas controladas por atacante:**
  - conteúdo de PR: código, workflows e Dockerfile de um PR;
  - nomes de branch e títulos, que podem cair em `run:`;
  - dependências NuGet e imagens base;
  - actions e imagens de ferramentas de terceiros;
  - o banco de CVEs do Trivy, que vem pela rede.
- **Invariantes:**
  - **S1:** nenhum job acionado por PR tem token com escrita (`packages`, `contents`). Apenas `security-events: write` no CodeQL, que com PR de fork é rebaixado pelo GitHub para read.
  - **S2:** a imagem só é publicada para um commit da `main`, do próprio repositório, após CI verde (inclui testes, Trivy, gitleaks, CodeQL), e passa de novo no Trivy imediatamente antes do push.
  - **S3:** nenhum dado do evento (`head_branch`, títulos, mensagens) é interpolado com `${{ }}` dentro de `run:`; vai por `env:` e é usado entre aspas.
  - **S4:** toda action de terceiro é fixada por SHA de 40 caracteres e toda imagem de ferramenta por digest `sha256:`.
  - **S5:** o token não aparece em log nem em comando. O login usa `--password-stdin`, `persist-credentials: false` vale em todo checkout e o `docker logout` roda ao final.
  - **S6:** o scanner que encontra problema falha o job (fail closed); não há `continue-on-error` em passo de segurança.
  - **S7:** o SHA construído e publicado é o mesmo SHA que passou no CI (`workflow_run.head_sha`), e `:latest` nunca regride para um commit que não é o HEAD da `main`.
  - Em PR de fork, o upload do SARIF do CodeQL pode falhar com token read-only. Isso é esperado e não justifica ampliar permissão.
- **Abusos → mitigação → evidência:**
  - PR malicioso tenta publicar imagem ou usar o token: S1 (gatilho `pull_request`, sem `pull_request_target`) e S2 (filtros do `workflow_run` mais permissões por job). A evidência é a revisão de permissões e gatilhos no `## Security review`, mais o log do run do PR sem o job de publish.
  - Injeção via nome de branch no `run:`: S3. A evidência é um `grep '\${{' .github/workflows` revisado: só aparecem em `with:`, `if:` e `env:`.
  - Action ou imagem de ferramenta comprometida por tag movida (o caso real do `trivy-action` em 2026): S4. Trivy e gitleaks rodam como containers por digest, com o diretório montado read-only, sem socket do Docker e sem token. A evidência é a revisão do diff.
  - Segredo commitado: gitleaks no CI (AC2), além do secret scanning e do push protection do GitHub, que já estão **ativos** (verificado via API em 2026-12-13). Teste negativo local: a mesma imagem do gitleaks, por digest e com os mesmos argumentos do workflow, roda sobre um repositório git temporário no scratchpad com um commit de segredo falso. Ela precisa sair com código ≠ 0 e a saída redigida vira evidência no `review.md`. Nada é enviado ao GitHub (um PR deixaria o segredo falso para sempre em `refs/pull/N`).
  - Publicação de imagem velha como `latest` (run fora de ordem ou re-run): S7, com a checagem do HEAD da `main` antes de mover `latest`. A evidência é a revisão do diff e o checklist pós-merge.
  - Dependência vulnerável: NuGetAudit (erro), dependency-review (PR) e Trivy (imagem), com reavaliação semanal.
  - Imagem com CVE fixável publicada: Trivy no CI e de novo no publish, antes do push (S2, S6).
  - Push direto na `main` sem PR (a `main` **não tem proteção**, verificado em 2026-12-13): o publish exige `conclusion == success` do CI no mesmo SHA, então um push direto ainda passa por todos os scans antes de publicar. O risco remanescente é quem tem push direto conseguir mudar o próprio workflow. Recomenda-se ao humano proteger a `main`.
- **Raio de dano da credencial:**
  - `GITHUB_TOKEN` é efêmero (expira no fim do job), escopo `packages: write` + `contents: read`, só no job de publish da `main`.
  - Vazado, permite sobrescrever tags do pacote enquanto o job roda.
  - Nenhum PAT nem segredo novo é criado.
- **Risco residual / premissas:**
  - Imagens de ferramenta fixadas por digest não são atualizadas pelo Dependabot. A atualização é manual, comentada no workflow.
  - Trivy com `--ignore-unfixed` aceita CVEs sem correção da imagem base da Microsoft.
  - O banco de CVEs vem da rede e é confiável por premissa.
  - `latest` é mutável por definição (o padrão pede); o consumidor deve fixar por `<sha>` ou digest.
  - Sem atestado de proveniência/assinatura nesta fatia.
  - O dependency-review pode não ver as dependências NuGet com CPM; para NuGet vale o NuGetAudit.
  - Os digests do Trivy e do gitleaks vêm das releases oficiais. O comprometimento de 2026 atingiu também imagens do Trivy, então na implementação confiro a assinatura cosign do digest, se o `cosign` estiver disponível; senão, registro a limitação.

## Production plan

Não se aplica. O publish roda pelo pipeline no merge; não há mudança fora dele.

Os ajustes de configuração do repositório (proteção da `main`, Dependabot security updates, visibilidade do pacote) ficam como **recomendação ao humano** e não são feitos pelo agente.

## Repository write scope

`.github/workflows/ci.yml`, `.github/workflows/publish.yml`, `.github/dependabot.yml`, `.gitleaks.toml` (só se houver falso positivo no histórico, com allowlist por caminho/regra justificada), `.memory-bank/**`, `.tasks/FEAT-005-ci-de-seguran-a-e-publica-o-ghcr-fatia-7-do-proj-000/**`.

Não toca em `src/`, `tests/` nem `Dockerfile`; a sessão das fatias 4 e 5 trabalha neles.

## Ordered tasks and tests

1. `ci.yml`:
   - Trivy em `docker-build`:
     - `docker save` → `aquasec/trivy:0.77.0@sha256:6c905f47…` com `image --input`;
     - `--severity HIGH,CRITICAL --ignore-unfixed --exit-code 1`;
     - `--db-repository mirror.gcr.io/aquasec/trivy-db,ghcr.io/aquasecurity/trivy-db`;
     - só o diretório do tarball montado `:ro`;
   - job `gitleaks`:
     - `ghcr.io/gitleaks/gitleaks:v8.30.1@sha256:c00b6bd0…`, `fetch-depth: 0`;
     - modo `git`, `--redact --exit-code 1`, sem report em disco;
     - `--network none` e `--user $(id -u):$(id -g)`, para não precisar de `safe.directory`;
   - job `codeql` (`github/codeql-action` v4.39.6 `81959589…`, `build-mode: manual`);
   - job `dependency-review` (`actions/dependency-review-action` v5.0.1 `bbc44d14…`, `fail-on-severity: low`, `if: github.event_name == 'pull_request'`);
   - `schedule` semanal.
2. `publish.yml` conforme AC5/AC6.
3. `dependabot.yml`: sem mudança esperada (o ecossistema `github-actions` já cobre as actions novas). Mudo só se a revisão apontar lacuna.
4. Memory Bank: linha **CI:** em `architecture.md`.

**Testes** (budget FEATURE, 1 por AC; aqui a evidência é a execução do pipeline):

- AC1, AC2, AC3, AC4, AC6 e AC7: run verde do CI no PR, mais a revisão de permissões e pins.
- AC2 negativo: execução local da imagem do gitleaks sobre um repo temporário com segredo falso, que precisa sair com código ≠ 0. Nada vai ao GitHub.
- AC5: no PR, a evidência é a revisão dos filtros e de S7. O checklist pós-merge fica no `review.md`: run do `publish` verde, digest no summary e `docker pull ghcr.io/brunosaliba/dotnet-rag-api/api:<sha>`.
- Validação local: `python tools/aip.py validate --stage pr`.

## Dependency / supply-chain changes

| Item | Fixação | Atualização |
|---|---|---|
| `github/codeql-action` (init/analyze) v4.39.6 | SHA `819595899d1cfe1cc8699600736abce75d59edb3` | Dependabot (`github-actions`) |
| `actions/dependency-review-action` v5.0.1 | SHA `bbc44d14a204704ccc493733616cd1e93a0321ec` | Dependabot |
| `aquasec/trivy:0.77.0` | digest `sha256:6c905f47039ccead7e05e9c452b9a880e02d5a410d7eb6b70fa71fd9f7f54a36` | manual |
| `ghcr.io/gitleaks/gitleaks:v8.30.1` | digest `sha256:c00b6bd0aeb3071cbcb79009cb16a60dd9e0a7c60e2be9ab65d25e6bc8abbb7f` | manual |

Escolhi rodar Trivy e gitleaks como container em vez de `aquasecurity/trivy-action` e `gitleaks-action` por quatro motivos:
- não há JS de terceiro com acesso ao token;
- a versão do binário fica fixada (a action baixa o binário por tag);
- o gitleaks-action pede token para a API;
- houve o comprometimento de tags do `trivy-action` em 2026.

Nenhuma dependência de aplicação (NuGet) muda.

## Ações externas

- Push de branch e abertura do PR, só após perguntar ao usuário.
- Publicação no GHCR, feita pelo pipeline no merge (humano).

## Alteração pós-gate (2026-12-13): aceitação de risco no Trivy

O primeiro run do PR #6 reprovou a imagem base `aspnet:10.0-noble-chiseled` (digest atual, igual ao fixado) pela CVE-2026-136270. É uma glibc HIGH, corrigida em `2.39-0ubuntu8.13`, mas a Microsoft ainda não fez o rebuild da imagem.

O humano aceitou o risco no chat, com expiração.

A exceção fica em `TRIVY_ACCEPTED` (`CVE-2026-136270 exp:2026-12-27`) nos dois workflows, que já estavam no escopo aprovado. Ela é passada ao Trivy via `--ignorefile` gerado em runtime. Não há arquivo novo, e o `repo_write_scope` não muda.

Depois de 2026-12-27 o Trivy volta a falhar. O caminho esperado é antes disso atualizar o digest da imagem base, numa task própria que toca o `Dockerfile`.

Justificativa técnica: a CVE exige um programa AT_SECURE (setuid). A imagem chiseled não tem binários setuid e roda com uid não-root.
