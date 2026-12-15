# Review — FEAT-011

**Resultado:** APPROVED, pendente do CI e da revisão humana do PR.

## Code review

Revisor independente (subagente novo): **CHANGES_REQUESTED**, 2 Medium + Lows, todos aplicados.
- O revisor confirmou a ordem do pipeline, a partição por chave ou IP, o `GetNoLimiter` sem chave, a validação no startup e a chave efêmera do eval.

| # | Severidade | Achado | Ação |
|---|---|---|---|
| 1 | Medium | `IProblemDetailsService.WriteAsync` lança com `Accept: text/plain`; o 401/403 virava 500 com log de erro | `TryWriteAsync` + fallback `application/problem+json` (igual ao 429); caso `accept-text` no teste de 401 |
| 2 | Medium | O teste de I26 não provava a `FallbackPolicy` (removê-la deixava a suíte verde) | O teste lê a fallback do `IAuthorizationPolicyProvider` e exige `DenyAnonymousAuthorizationRequirement` |
| 3 | Low | 401 com 20 casos (excesso) | `none` nos 5 endpoints; variações da credencial em 1 endpoint (9 casos) |
| 4 | Low | Allowlist só exigia `/health/live` | Exige os dois health checks |
| 5 | Low | `sha256sum` não existe no macOS | `openssl dgst -sha256 -r` |
| 6 | Low | `$RAG_API_KEY` indefinido no README | `export` com o placeholder |
| 7 | Low | `:?` no Compose bloqueia até `down`/`logs` | Documentado no `.env.example` (fail-closed aceito) |
| 8 | Low | Ordem de `using` e linha longa | Corrigidos |

## Verificação dos critérios

- **AC1:**
  - 401 com título único e `WWW-Authenticate: ApiKey` nos 5 endpoints;
  - header vazio, chave desconhecida, dois headers e `Accept: text/plain` também dão 401;
  - health anônimo; o teste de enumeração garante I26.
- **AC2:** 403 em 5 combinações de escopo.
- **AC3:**
  - testes de validação: lista vazia, id, hash, tamanho, escopo, duplicados;
  - o host não sobe sem chaves;
  - o Compose recusa subir sem `API_KEY_HASH`, verificado com `docker compose config`.
- **AC4:** testes de rate limit:
  - mesmo IP, outra chave, outro bucket;
  - chave inválida limitada por IP (401 e depois 429);
  - testes de IP sem chave mantidos.
- **AC5:** README (endpoints, erros, geração de chave em PowerShell 5.1 e bash conferida contra `HashOf`, configuração, decisões, segurança, limitações, resumo em inglês), `.env.example`, `docker-compose.yml` e Memory Bank.
- **AC6:** suíte completa antes dos achados: 101 unitários + 168 de integração, 0 warnings. Depois dos achados: build limpo e testes de Auth e RateLimiting verdes (54). O console de avaliação compila com a chave efêmera. Não foi rodado contra o provedor, porque tem custo e o caminho HTTP é o mesmo dos testes.

## Security review

Revisor independente (subagente novo, somente leitura): **APPROVED**, sem Critical nem High.
- **I26:** fallback + `AllowAnonymous` só nos health checks e no OpenAPI (Development); `UseStatusCodePages` e `UseExceptionHandler` não reexecutam a requisição.
- **I27:** policies por endpoint, com testes de 403.
- **I28:** mensagem de falha constante; o log scope só tem o id; sem HttpLogging; o eval não imprime a chave; `.env.example` vazio; o teste de sentinela roda em Trace.
- **I29:** `ValidateOnStart` registrado, com teste de host.
- **I30:** digests, `FixedTimeEquals` e laço sem `break`, com limite de tamanho antes do hash.
- **I31:** ordem autenticação → rate limiter → autorização; sem chave a partição é o IP; a concorrência não é consumida por anônimos.

Achados:
1. **Medium:** o mesmo 500 com `Accept: text/plain`. Aplicado (code review #1).
2. **Low:** as migrations rodavam antes do `ValidateOnStart`. Aplicado: a validação vem antes.
3. **Low:** SHA-256 por requisição no `/health/live`, que não tem rate limit. Aceito: o custo é desprezível e a resposta não depende da chave.
4. **Low:** o caso de dois headers passa pelo TestServer, não pelo Kestrel. Aceito: no Kestrel os valores chegam juntos e falham no hash do mesmo jeito.

**Riscos residuais:**
- revogar exige mudar a configuração e reiniciar; não há expiração;
- sem TLS a chave trafega em claro: o proxy precisa terminar HTTPS e não logar `X-API-Key`; um `TRUSTED_PROXY` errado junta os anônimos num bucket só;
- toda chave vê o corpus inteiro (sem multi-tenant), e uma chave `write` pode apagar qualquer documento;
- uma chave vazada tem só o próprio bucket, de qualquer IP, até ser rotacionada;
- força bruta distribuída passa o limite por IP, mas 256 bits tornam o palpite inviável;
- uma chave sem o escopo ocupa por um instante um slot de concorrência antes do 403.
