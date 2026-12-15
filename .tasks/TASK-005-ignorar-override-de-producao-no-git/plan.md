# Plan — TASK-005: ignorar o override de produção no Git

## Goal and acceptance criteria

Na VPS, as chaves de API extras ficam em `deploy/docker-compose.override.yml` (veja `docs/deploy.md`). Esse arquivo tem hashes de chaves e não pode ser versionado por engano. Pendência da FEAT-012.

- **AC1:** `git check-ignore deploy/docker-compose.override.yml` reconhece o arquivo como ignorado.

## Repository write scope

`.gitignore` e a pasta da task.

## Ordered tasks and tests

1. Incluir `deploy/docker-compose.override.yml` no `.gitignore`. Evidência: `git check-ignore -v`. Não há teste automatizado: o orçamento de TASK é de 0 a 2 testes, e a mudança é só de configuração do Git.

## Evidência e revisão

- **AC1:** OK. `git check-ignore -v` → `.gitignore:13:deploy/docker-compose.override.yml`. Nenhum arquivo versionado em `deploy/` foi afetado.
- **Revisão em contexto:** só uma regra exata, sem curinga, então não esconde outros arquivos de `deploy/`. Na VPS, o `git pull` não é afetado, porque o arquivo nunca foi rastreado. Sem achados.
