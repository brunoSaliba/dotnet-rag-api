# Plan — TASK-006: corrigir o comentário de AllowedHosts no ForwardedHeaders

## Goal and acceptance criteria

Em `ForwardedHeadersExtensions.cs`, o comentário diz que o `AllowedHosts` é `"*"`. Desde a FEAT-012, isso só vale em dev: em produção, ele aceita só o domínio. Era uma pendência apontada na revisão da FEAT-012.

- **AC1:** o comentário descreve o comportamento real. O NGINX repassa o Host original, o `AllowedHosts` o filtra (o domínio em produção, `"*"` em dev) e nada depende do esquema.

## Repository write scope

`src/RagApi.Api/ForwardedHeadersExtensions.cs` e a pasta da task.

## Ordered tasks and tests

1. Trocar o comentário. Não há teste: a mudança é só de comentário, sem efeito em runtime (orçamento de TASK, de 0 a 2 testes).

## Evidência e revisão

- **AC1:** OK. Só o comentário muda, em 2 linhas. `grep` em `src` não encontra `UseHttpsRedirection`, `UseHsts`, `Request.Scheme` nem `IsHttps`, o que confirma que "nada depende do esquema". O Host repassado vem de `proxy_set_header Host $host` em `deploy/nginx/rag.bneli.tech.conf`, e o `AllowedHosts` de produção, de `deploy/docker-compose.yml`.
- **Revisão em contexto:** o diff só tem comentário, com a mesma codificação e o mesmo fim de linha. Sem achados.
