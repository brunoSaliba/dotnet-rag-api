# Plan — FEAT-011 Autenticação por API key

## Objetivo e critérios de aceite

Hoje qualquer cliente com acesso à API envia, lista e apaga documentos e gasta crédito de IA. A API não pode ser exposta (pré-requisito do deploy na VPS). Esta feature exige uma API key em todos os endpoints de negócio, com escopos e rate limit por chave.

- **AC1 — autenticação obrigatória:** `POST /documents`, `GET /documents`, `GET /documents/{id}`, `DELETE /documents/{id}` e `POST /ask` sem chave, ou com chave inválida, respondem 401 em ProblemDetails, com `WWW-Authenticate: ApiKey`. A mensagem é a mesma para chave ausente, malformada ou desconhecida. Os health checks (`/health/live`, `/health/ready`) seguem anônimos. O OpenAPI também, mas ele só existe em Development.
- **AC2 — escopos:** uma chave sem o escopo exigido pelo endpoint recebe 403 (ProblemDetails).
- **AC3 — configuração segura:**
  - as chaves são configuradas só como hash SHA-256 (nunca o valor), com id e escopos;
  - o startup falha se não houver chave nenhuma, ou se houver hash malformado, id duplicado, hash duplicado ou escopo desconhecido.
- **AC4 — rate limit por chave:** requisições autenticadas são limitadas por id da chave, não por IP. As não autenticadas continuam limitadas por IP.
- **AC5 — documentação:** o README traz como gerar uma chave, exemplos com o header, a seção de segurança atualizada e a limitação "Sem autenticação" trocada pelas novas limitações. Também atualizar `.env.example`, `docker-compose.yml` e `docs/evaluation.md` se mudar.
- **AC6 — sem regressão:** a suíte existente e o console de avaliação continuam funcionando.

## Decisões para o Plan Gate

| # | Decisão | Opções | Recomendação |
|---|---|---|---|
| D30 | Onde vivem as chaves | (a) Configuração (env/user-secrets/Compose), só hashes; rotação = trocar config e reiniciar. (b) Tabela no banco com endpoints de admin para criar e revogar | **(a)**: nenhuma superfície nova (sem endpoint de admin nem bootstrap de chave mestre). Dá para defender como "o mais simples que resolve" para poucos clientes; (b) fica como evolução |
| D31 | Formato e verificação | (a) Chave aleatória de 256 bits (`rag_` + base64url de 32 bytes); guarda SHA-256 em hex; compara o hash recebido com **todos** os configurados via `CryptographicOperations.FixedTimeEquals`, sem saída antecipada. (b) Hash lento (PBKDF2/bcrypt) | **(a)**: hash lento protege senha de baixa entropia; 256 bits aleatórios já são inviáveis de força bruta. Um hash lento só criaria um vetor de DoS |
| D32 | Escopos | (a) Dois: `read` (`GET /documents`, `GET /documents/{id}`, `POST /ask`) e `write` (`POST`/`DELETE /documents`); uma chave pode ter os dois. (b) Um escopo por endpoint | **(a)**: separa quem só consulta de quem altera o corpus, com o mínimo de configuração |
| D33 | Header | (a) `X-API-Key`. (b) `Authorization: Bearer` | **(a)**: convenção de API key; não se confunde com token OAuth/JWT |
| D34 | Padrão para endpoints novos | (a) `FallbackPolicy` exigindo usuário autenticado; health com `AllowAnonymous()` explícito. (b) `RequireAuthorization()` endpoint a endpoint | **(a)**: seguro por padrão; um endpoint esquecido fica fechado, não aberto |
| D35 | Ambiente sem chave | (a) Startup falha em qualquer ambiente; sem flag para desligar a auth. (b) Desligar em Development | **(a)**: falha fechada; em dev a chave vai no user-secrets |

## Arquitetura

- **Esquema de autenticação próprio:** `ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationOptions>` (ASP.NET Core, sem pacote novo).
  - Lê `X-API-Key`. Só a ausência do header retorna `NoResult`. Vazio, mais de um valor ou chave desconhecida retornam `Fail`, todos com a mesma mensagem; o 401 fica idêntico em qualquer caso.
  - Calcula o SHA-256 da chave e procura o hash em tempo constante (D31).
  - Em caso de sucesso, monta um `ClaimsPrincipal` com `NameIdentifier = id` e um claim `scope` por escopo.
  - Challenge 401 e Forbid 403 escrevem ProblemDetails via `IProblemDetailsService`, com `WWW-Authenticate: ApiKey`.
- **`ApiKeyOptions`** (`Auth:ApiKeys`): lista de `{ Id, Hash, Scopes[] }`.
  - Validação no startup (`ValidateOnStart`): ao menos 1 chave; `Id` com `[A-Za-z0-9_-]{1,64}`; hash com 64 caracteres hex; ids e hashes únicos; escopos dentro de {`read`, `write`} e não vazios.
  - Os hashes são pré-decodificados para bytes uma vez.
- **Autorização:** policies `read` e `write` (claim `scope`), aplicadas com `RequireAuthorization` nos grupos de endpoints, mais a `FallbackPolicy` (D34).
- **Pipeline:** `UseTrustedForwardedHeaders` → `UseExceptionHandler` → `UseStatusCodePages` → **`UseAuthentication`** → **middleware de log scope** → `UseRateLimiter` → **`UseAuthorization`** → `UseRequestTimeouts`.
  - A autenticação roda antes do rate limiter, para particionar pela chave (AC4).
  - A autorização roda depois, para que tentativas sem chave também consumam o bucket por IP (anti força bruta).
  - O roteamento implícito do `WebApplication` resolve o endpoint antes de tudo; `RequireRateLimiting` continua valendo (revisor).
  - **Concorrência:** as policies de concorrência de upload e de pergunta usam `GetNoLimiter` para requisições não autenticadas. Assim, um flood sem chave não ocupa os slots globais das chaves válidas; esse flood já é barrado pelo bucket por IP e termina em 401.
- **Rate limit:** a partição do `GlobalLimiter` passa a ser `key:<id>` quando autenticado e `ip:<ip>` quando não. Os limites (`RequestsPerMinute`, `AskPerMinute`, `UploadsPerMinute`) não mudam; a concorrência global continua igual.
- **Logs:** um middleware logo depois do `UseAuthentication` abre o log scope `ApiKeyId` com o `NameIdentifier` (um scope aberto dentro do handler terminaria com ele). A chave e o hash nunca são logados. A falha de autenticação é logada em Debug, sem o valor recebido.
- **Console de avaliação:** gera uma chave aleatória por execução e **substitui a lista inteira** de chaves via `ConfigureTestServices` + `PostConfigure<ApiKeyOptions>`. `UseSetting` por índice não serve: o `WebApplicationFactory` roda em Development e carregaria as chaves do user-secrets do desenvolvedor; o `HttpClient` manda o header. Nenhuma chave fica persistida.
- **Geração de chave:** comandos documentados no README (PowerShell e bash/openssl) que imprimem a chave (vai para o cliente) e o hash (vai para a config). Sem projeto novo.

## Threat model

- **Ativos:** o corpus de documentos (confidencialidade e integridade), o crédito do provedor de IA e as próprias chaves.
- **Entradas controladas pelo atacante:** o header `X-API-Key` (ausente, vazio, repetido, enorme, com caracteres não ASCII) e o caminho e método de qualquer requisição.
- **Invariantes:**
  - **I26:** nenhum endpoint de negócio responde sem chave válida. Todo endpoint mapeado exige autenticação, exceto a allowlist explícita (health e OpenAPI em dev). Verificado por um teste que enumera o `EndpointDataSource`.
  - **I27:** uma chave só acessa endpoints do seu escopo (403 caso contrário).
  - **I28:** a chave recebida nunca aparece em log, ProblemDetails ou exceção; a configuração só contém hashes.
  - **I29:** a API não sobe sem configuração de chaves válida (falha fechada).
  - **I30:** a comparação é feita sobre digests SHA-256, percorrendo todos os hashes configurados, sem saída antecipada. O `FixedTimeEquals` é defesa em profundidade, porque comparar digests já não vaza nada útil da chave.
  - **I31:** o rate limit de requisições autenticadas é por chave; as não autenticadas, incluindo as de chave inválida, são limitadas por IP.

| Abuso | Mitigação | Evidência |
|---|---|---|
| Acesso sem chave ou com chave inventada | Handler + FallbackPolicy (D34) | Teste parametrizado: 401 nos 4 endpoints (sem header, vazio, chave errada, dois headers); teste de enumeração dos endpoints (I26) |
| Chave `read` tentando apagar ou enviar documento | Policies por escopo | Teste: 403 em `POST`/`DELETE` com chave `read`; 403 em `/ask` com chave só `write` (I27) |
| Força bruta / enumeração | 256 bits + rate limit por IP antes da autorização + mensagem única | Teste: chave inválida consome o bucket por IP e recebe 429 (I31) |
| Timing attack | Comparação de digests SHA-256, `FixedTimeEquals`, sem saída antecipada | Teste unitário de **correção** do verificador (casa a última chave, rejeita prefixo correto); a ausência de saída antecipada é verificada no code review (I30) |
| Vazamento da chave em log | Nunca logada; teste de sentinela | Teste: requisições com chave válida e inválida sentinela, logs capturados em Trace não contêm o valor (I28) |
| Config insegura (sem chave, valor em vez de hash, hash de exemplo) | Validação no startup; `.env.example` com hash vazio; o README não mostra hash de exemplo que funcione | Testes unitários de validação: vazio, hash não hex, tamanho errado, ids ou hashes duplicados, escopo desconhecido; e um teste de que o host sem chaves não sobe (`OptionsValidationException`), que prova o `ValidateOnStart` registrado (I29) |
| Uma chave esgotando o limite de outra no mesmo NAT | Partição por chave | Teste: duas chaves, mesmo IP, buckets independentes (I31) |

- **Raio de explosão de uma credencial:** uma chave `write` vazada permite apagar e envenenar o corpus inteiro, porque o corpus é compartilhado e não há multi-tenant; uma chave `read` permite ler o corpus via `/ask` e gastar crédito até o rate limit. A revogação é remover o hash da config e reiniciar.
- **Riscos residuais e premissas:**
  - TLS é obrigatório fora de localhost: a chave trafega em claro sem HTTPS, e o TLS fica a cargo do NGINX na VPS;
  - logs de proxy não devem registrar o header;
  - sem expiração, sem revogação a quente e sem auditoria por chave além do log scope;
  - todas as chaves veem todos os documentos;
  - as policies de concorrência são avaliadas antes da autorização, mas só contam requisições autenticadas; uma chave válida ainda pode ocupar os slots globais até o limite dela;
  - o hash na config não é segredo forte, mas segue fora do repositório.

## Repository write scope

`src/RagApi.Api/**`, `tests/RagApi.IntegrationTests/**`, `tests/RagApi.UnitTests/**`, `eval/RagApi.Evaluation/**`, `docker-compose.yml`, `.env.example`, `README.md`, `docs/**`, `.memory-bank/**`, a pasta desta task.

## Tarefas e testes

1. **Opções e verificador:** `src/RagApi.Api/Auth/ApiKeyOptions.cs` + `ApiKeyVerifier.cs`, com validação e comparação em tempo constante.
   - Testes unitários: validação (I29) e verificador (I30).
2. **Handler, policies e pipeline:** `ApiKeyAuthenticationHandler.cs` e `AuthExtensions.cs`. Atualizar `Program.cs` (ordem do pipeline, FallbackPolicy, `AllowAnonymous` nos health checks) e `RequireAuthorization` em `Endpoints/*.cs`, com `ProducesProblem(401/403)` no OpenAPI.
3. **Rate limit por chave:** `RateLimitingExtensions.cs`.
4. **Testes de integração:**
   - um helper compartilhado (`TestApiKeys`) substitui a lista inteira de chaves (`PostConfigure`, não `UseSetting`) em **toda** `WebApplicationFactory`, incluindo as próprias de cada teste; a fixture registra duas chaves (`read+write` e `read`) e expõe `CreateClient` autenticado;
   - os testes de rate limit da FEAT-008 continuam cobrindo a partição **por IP** sem chave (tudo 401, mas o 429 por IP aparece antes); os de limite de IA passam a usar uma chave e a afirmar a partição por chave;
   - novos testes em `tests/RagApi.IntegrationTests/Auth/`: AC1/I26 (401 parametrizado + enumeração de endpoints), I27 (403), I28 (sentinela nos logs), I31 (partição por chave e 429 com chave inválida);
   - um teste por critério, sem duplicar.
5. **Console de avaliação:** chave efêmera por execução.
6. **Docs:** `docker-compose.yml` passa os hashes por env (`Auth__ApiKeys__0__...` a partir do `.env`); `.env.example`, README e `.memory-bank/system/architecture.md`.

Verificação: build com 0 warnings; testes afetados durante o desenvolvimento e a suíte completa uma vez no fim. Code review e security review independentes (subagentes novos), registrados em `review.md`.

## Dependências

Nenhuma nova: a autenticação e a autorização vêm do shared framework do ASP.NET Core.

## Revisão do plano

Revisor independente (subagente novo): **CHANGES_REQUESTED**, 3 Medium + 3 Low, todos incorporados:
1. **Testes de rate limit existentes:** helper `TestApiKeys` em toda factory; a cobertura por IP é mantida sem chave.
2. **User-secrets mesclando chaves nos testes e no eval:** a lista inteira é substituída via `PostConfigure`.
3. **Log scope:** vira middleware depois do `UseAuthentication`.
4. **Concorrência gasta por requisições sem chave:** `GetNoLimiter` quando não autenticado.
5. **I30:** reescrito; o teste é de correção, e o timing fica para o code review.
6. **Lacunas de escopo e config:**
   - `GET /documents/{id}` mapeado para `read`;
   - `.env.example` com hash vazio;
   - header vazio vira `Fail` com mensagem única;
   - teste de que o host sem chaves não sobe.

O revisor confirmou a ordem do pipeline, que a FallbackPolicy não afeta health nem 404, e as decisões D30–D35.

## Desvios na implementação

- **Testes do verificador e da validação:** ficam em `tests/RagApi.IntegrationTests/Auth/ApiKeyOptionsTests.cs`, sem banco nem host. O projeto de testes unitários não referencia `RagApi.Api`.
- **Chave somente `write` nos testes:** além de `read+write` e `read`, para provar o 403 em `/ask` e no `GET`.
- **Validação antes das migrations:** as chaves são validadas antes das migrations e do probe do worker (achado do security review), não só no `ValidateOnStart`.
- **Hash no bash:** `openssl dgst -sha256 -r`, que funciona também no macOS (`sha256sum` não existe lá).
