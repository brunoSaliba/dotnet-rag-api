# Review — FEAT-009

**Resultado:** APPROVED (pendente: CI e revisão humana do PR).

## Code review

| Item | Resultado |
|---|---|
| Semântica e ordem do `.dockerignore` (`*` → `!` → re-exclusões `**/…/**`) | OK, após corrigir `**/bin/` → `**/bin/**` (achado da verificação) |
| Dockerfile inalterado; CI, publish e compose usam o mesmo contexto `.` | OK |
| Arquivo novo copiado pelo Dockerfile precisa ser liberado | Documentado no próprio `.dockerignore`; o COPY falha alto |

## Verificação dos critérios

- **AC1/AC2 (I21):** build descartável (`COPY . /ctx` + `find`, `--no-cache`), com iscas em:
  - `secrets/`, `.claude/`, raiz e `.env`;
  - `src/RagApi.Api/`: `appsettings.Production.json`, `appsettings.Staging.json`, `x.pem`, `.env`, `.ENV`, `Secrets/X.PEM`, `Credentials.json`, `bin/`, `secrets/`.

  Resultado: 66 arquivos. Fora de `src/`, só `Directory.Build.props`, `Directory.Packages.props`, `NuGet.config` e `global.json`. Em `src/`, só 54 `.cs`, 3 `.csproj` e 5 `.json` (`appsettings.json`, `appsettings.Development.json` e 3 `packages.lock.json`). Nenhuma isca, `bin` ou `obj`.
- **AC3/AC4:** build local do Dockerfile real com `--no-cache`: sucesso. O CI confirma no PR.

## Security review

Revisor independente (subagente novo, somente leitura): **APPROVED**, sem Critical/High. Achados Low aplicados:
- variações de caixa e `appsettings.*.json` dentro de `src/` → lista de permissão por tipo em `src/`;
- `Dockerfile.dockerignore` teria precedência → aviso no topo do `.dockerignore`.

`appsettings.Development.json` vai na imagem, mas só tem configuração de logging, e o runtime roda como Production.

**Riscos residuais:**
- um segredo commitado em `src/` com nome benigno (ex.: dentro de um `.cs`) não é barrado pelo ignore; o gitleaks no CI cobre esse caso;
- um `Dockerfile.dockerignore` futuro substituiria esta lista em silêncio;
- a imagem base com a CVE-2026-136270 (item 1) continua sob a exceção até 27/12, fora do escopo desta task.
