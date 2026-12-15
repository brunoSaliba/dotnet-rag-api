# Plan — FEAT-009 Excluir segredos do contexto de build Docker

## Contexto

O `.dockerignore` hoje é uma lista de bloqueio. Hoje entram no contexto de build:
- **`secrets/`**, com as senhas reais do banco e a chave de IA;
- **`.claude/`**, com worktrees (cópias do repositório) e configurações locais da ferramenta;
- `.config/`, `deploy/`, `docker-compose.yml` e outros arquivos que a imagem não usa.

O Dockerfile só copia arquivos explícitos (`global.json`, `NuGet.config`, `Directory.*.props`, `src/`), então nada disso chega à imagem final. O risco está no contexto em si:
- ele é enviado ao daemon/BuildKit e pode parar em cache ou num builder remoto;
- um `COPY . .` futuro levaria tudo para a imagem.

No CI, `secrets/` não existe (é git-ignorada), então o risco é dos builds locais (`docker compose up --build`).

## Requisitos e critérios de aceite

- **AC1:** o contexto de build contém só o que o Dockerfile usa: `global.json`, `NuGet.config`, `Directory.Build.props`, `Directory.Packages.props` e `src/` (sem `bin/`, `obj/` nem segredos dentro de `src/`).
- **AC2:** `secrets/`, `.env`, `.claude/`, `.git/`, `tests/` e qualquer arquivo novo na raiz ficam fora por padrão.
- **AC3:** a imagem continua sendo construída e o CI (`docker-build` + Trivy) passa sem mudança no Dockerfile.
- **AC4:** a listagem do contexto (verificação abaixo) é comparada com uma lista esperada, e um build local do Dockerfile real termina com sucesso. CI (`ci.yml`, `publish.yml`) e compose usam o mesmo contexto `.`, portanto o mesmo `.dockerignore`.

## Decisão

- **D25** Lista de permissão (recomendado) × acrescentar `secrets/` e `.claude/` à lista de bloqueio.
  - **(a) Permissão:** `*` exclui tudo e `!` reabre só os arquivos do build; os padrões de segredo são reaplicados dentro de `src/`. Fecha por padrão: arquivo novo na raiz nunca entra. O custo é ter de lembrar de liberar um arquivo novo que o Dockerfile passe a copiar, mas o build falha alto (COPY sem arquivo), não em silêncio.
    - **Ordem exata:**
    1. `*` (só entradas da raiz);
    2. os `!` (`!global.json`, `!NuGet.config`, `!Directory.Build.props`, `!Directory.Packages.props`, `!src`);
    3. por último, as re-exclusões `**/` (`bin`, `obj`, `TestResults` e padrões de segredo).

    A última regra que casa vence. `!src` funciona porque a raiz em si não está excluída. O `!.env.example` sai, porque fica inútil depois de `*`.
  - **Re-exclusões dentro de `src/` (defesa em profundidade; o controle principal é a lista de permissão):**
    - `**/.env`, `**/.env.*`;
    - `**/secrets/`, `**/secrets.json`;
    - `**/*.local.json`, `**/*.local.*`, `**/appsettings.Production.json`, `**/launchSettings.json` (não usado no publish);
    - `**/*.pfx`, `**/*.p12`, `**/*.pem`, `**/*.key`, `**/*.p8`, `**/*.jks`, `**/*.keystore`;
    - `**/credentials*`, `**/.npmrc`.
  - **Lacuna conhecida (follow-up, fora de escopo):** o `.editorconfig` da raiz já não é copiado hoje, então as severidades de analyzer não se aplicam no build Docker; o CI de `build-test` as aplica. Ele continua fora da lista, porque incluí-lo poderia quebrar o build com `TreatWarningsAsErrors`.
- **(b) Bloqueio:** mudança mínima, mas cada nova pasta sensível exige lembrar de bloqueá-la; foi assim que `secrets/` ficou de fora.

## Threat model

- **Ativo:** senhas do Postgres e chave de IA em `./secrets/`, `.env`, configurações locais.
- **Ameaça:** vazamento pelo contexto de build (cache do BuildKit, builder remoto, `COPY . .` futuro, camada de imagem publicada no GHCR).
- **Invariante I21:** nenhum arquivo fora da lista de permissão entra no contexto de build. Em particular, nada de `secrets/`, `.env*` (exceto `.env.example`, que também fica fora), `*.pfx`/`*.p12`/`*.pem`/`*.key`, `secrets.json`, `.claude/` ou `.git/` (o histórico pode conter segredos antigos). `Dockerfile` e `.dockerignore` sempre são enviados pelo BuildKit e são esperados na listagem.
- **Fora de escopo:** imagem base (item 1, aguardando rebuild da Microsoft) e segredos em tempo de execução (Compose secrets, inalterados).

## Testes (negativos para I21)

Não há teste automatizado de contexto Docker no repositório. Como evidência:
- build `--no-cache --progress=plain` com um Dockerfile descartável que lista o contexto (`COPY . /ctx` + `find`);
- arquivos-isca em `secrets/`, `.claude/`, na raiz e em `src/RagApi.Api/` (`appsettings.Production.json`, `x.pem`, `.env`, `bin/x`);
- confirmar que só os arquivos permitidos aparecem;
- registrar a saída no `review.md`.

O CI confirma o AC3.

## Escopo

- **`repo_write_scope`:** `.dockerignore`, `.memory-bank/system/architecture.md`, a pasta desta task.
- **Ações externas:** nenhuma além de push e PR.

## Revisão do plano

Revisor independente: CHANGES_REQUESTED, sem bloqueios. Os achados foram incorporados:
- ordem e semântica do `.dockerignore`;
- padrões de segredo dentro de `src/`;
- AC4 e a verificação com iscas em `src/`;
- `.git/` no threat model;
- `.editorconfig` registrado como lacuna conhecida.

## Desvios na implementação

- **Lista de permissão também dentro de `src/`:** por tipo de arquivo (`*.cs`, `*.csproj`, `packages.lock.json`, `appsettings.json`, `appsettings.Development.json`), por recomendação do security review. Cobre variações de caixa (`.ENV`, `Secrets/`, `X.PEM`) e `appsettings.Staging.json` etc., que a re-exclusão por nome não pegava. Os padrões de segredo continuam, como defesa em profundidade.
- **Padrões de diretório como `**/bin/**`:** antes eram `**/bin/`. Com os `!` dentro de `src/`, `**/bin/` não re-excluía os arquivos internos, e a verificação mostrou `obj/*.cs` e `bin/*.json` no contexto.
