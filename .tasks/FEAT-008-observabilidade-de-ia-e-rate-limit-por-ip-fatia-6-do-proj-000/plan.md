# Plan — FEAT-008 Observabilidade de IA e rate limit por IP (fatia 6 do PROJ-000)

Status: **aguardando Plan Gate.** O produto e o threat model (I6, I7, I10) já foram aprovados no `PROJ-000-init/plan.md`. Lá estão o AC9 (log por chamada de IA com tokens, latência e custo estimado, sem conteúdo) e o AC11 (rate limit por IP → 429). Este plano detalha a fatia 6 e pede as decisões D20–D24.

Branch: `feature/FEAT-008-observabilidade-rate-limit`, a partir da `main` (7d89626).

**Fora desta fatia:**
- paginação de `GET /documents`;
- métricas ou tracing com OpenTelemetry, que exigiriam uma dependência nova e um exporter;
- autenticação (D5).

## Goal and acceptance criteria

**Objetivo:** saber quanto cada requisição gastou e quanto demorou, e impedir que um único cliente esgote o orçamento de IA ou a capacidade da API.

- **AC-O1 (AC9), log por chamada de IA:** cada chamada ao provedor gera **um** evento `Information` na categoria `RagApi.Ai.Usage`. Vale para cada lote de embeddings da ingestão, para o embedding da pergunta e para o chat.
  - **Campos:**
    - `Operation` (`embedding` | `chat`);
    - `Model` (da configuração);
    - `InputTokens` e `OutputTokens` (do `UsageDetails` do MEAI; nulos se o provedor não informar);
    - `ElapsedMs`;
    - `EstimatedCostUsd`;
    - `Outcome` (`ok`, `content_filter`, `unavailable`, `timeout`, `canceled`).
  - Falha também gera o evento, com a latência e os tokens nulos.
  - O evento **não** tem texto da pergunta, dos trechos, da resposta nem do corpo de erro (I7).
- **AC-O2, custo estimado:**
  - Preço por milhão de tokens em `Ai:Pricing`: `EmbeddingPerMillionTokens`, `ChatInputPerMillionTokens`, `ChatOutputPerMillionTokens`. São `decimal`, ≥ 0 e validados no startup.
  - Conta: `tokens / 1_000_000 × preço`. Sem tokens informados, o custo fica nulo, nunca zero.
  - Os padrões são os preços públicos de `text-embedding-3-small` e `gpt-4o-mini` (D22).
- **AC-O3, correlação e formato:**
  - Fora de Development, os logs saem em JSON no console com scopes (D24). O `TraceId`/`RequestId` do ASP.NET Core aparece em cada evento e liga as chamadas de IA à requisição.
  - O log de consulta do `/ask` ganha `ElapsedMs` total.
- **AC-R1 (AC11), limite por IP nos endpoints de IA:**
  - `POST /ask`: `Rag:RateLimit:AskPerMinute`, padrão 10. `POST /documents`: `UploadsPerMinute`, padrão 5.
  - Cada um usa um token bucket por IP (D20) com `TokenLimit = TokensPerPeriod = N`, período de 1 min, `QueueLimit` 0 e `AutoReplenishment`. A reposição é inteira, sem frações, o que mantém os testes determinísticos.
  - Acima do limite → **429** ProblemDetails com título "Limite de requisições de IA atingido para este cliente. Tente novamente mais tarde." e `Retry-After` = `ceil(RetryAfter.TotalSeconds)`. Um IP diferente não é afetado.
  - O título sai **do limiter que rejeitou**, não do atributo do endpoint. Lease com `RetryAfter` é um limite por IP: IA ou geral, conforme o limiter que recusou. Sem `RetryAfter` é a concorrência, com os títulos atuais.
  - Os limiters de concorrência globais da FEAT-006/007 continuam.
- **AC-R2, limite geral por IP:** todo endpoint, exceto `/health/*`, tem `Rag:RateLimit:RequestsPerMinute` (padrão 120) por IP → 429 com título "Muitas requisições deste cliente. Tente novamente mais tarde." e `Retry-After`. Isso cobre `GET` e `DELETE /documents`. Health fica fora, para o healthcheck do Docker não ser barrado.
- **AC-R3 (I10), IP do cliente:**
  - `X-Forwarded-For` só é aplicado quando a conexão vem de um proxy listado em `Network:KnownProxies` (IPs) ou `Network:KnownNetworks` (CIDR). Os dois ficam vazios por padrão, e então vale o IP da conexão (D21).
  - Os defaults do framework (`::1` e `127.0.0.0/8`) são **limpos** e substituídos só pela configuração.
  - Só `XForwardedFor` é aplicado. `X-Forwarded-Host` nunca (`AllowedHosts=*`), e `X-Forwarded-Proto` também não, porque nada aqui depende do esquema.
  - Com um proxy configurado, `ForwardLimit` = 1: vale o IP que o proxy confiável acrescentou.
  - `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` liga o middleware com as listas limpas, ou seja, confia em qualquer origem. Por isso o startup **falha** quando essa variável está ligada, com uma mensagem que aponta para `Network:*`.
  - Em Production sem proxy configurado, o startup loga um Warning: todos os clientes atrás do NGINX dividem uma partição.
- **AC-R4, partição:** IPv4 mapeado em IPv6 (`::ffff:a.b.c.d`, que é como o Kestrel em `[::]` entrega IPv4) é convertido para IPv4 antes de tudo. IPv4 usa o endereço inteiro. IPv6 é agrupado por `/64`, para impedir rodízio de endereços dentro de um mesmo prefixo (D23). Sem IP (`RemoteIpAddress` nulo), tudo cai em uma partição única `"unknown"`, que continua limitada (fail closed).
- **AC-R5, configuração validada no startup:** `Rag:RateLimit` com valores de 1 a 10 000. CIDR e IP inválidos em `Network` derrubam o startup com mensagem clara.

## Architecture

- **Infrastructure (`Ai/`):**
  - **`UsageLoggingEmbeddingGenerator` e `UsageLoggingChatClient`** são decorators (`DelegatingEmbeddingGenerator`/`DelegatingChatClient`). Ficam **por fora** dos mappers de erro, então enxergam `AiProviderException.Kind` e a resposta de content filter.
    - Medem o tempo com `Stopwatch.GetTimestamp` e leem o `Usage` da resposta.
    - Calculam o custo com `AiPricing` (puro, com teste unitário).
    - Logam via `[LoggerMessage]` só com campos numéricos ou de configuração.
  - Não uso o `UseLogging()` do MEAI: em `Trace` ele loga mensagens e respostas completas, o que violaria I7.
  - Também não uso o `UseOpenTelemetry()`: fica para quando houver exporter. Registro isso como trade-off no README (fatia 8).
- **Api:**
  - **`RateLimitingExtensions`:**
    - `GlobalLimiter` = `PartitionedRateLimiter.CreateChained`: o limiter geral por IP, mais o de IA por IP com chave `ask:{ip}` ou `upload:{ip}` (só nos endpoints marcados).
    - O endpoint de health usa `DisableRateLimiting`.
    - As policies de concorrência continuam por endpoint.
    - O `OnRejected` passa a escrever `Retry-After`, a partir do `MetadataName.RetryAfter` do lease.
  - **`ClientIp.PartitionKey(HttpContext)`:** função pura que implementa o IPv6 `/64` e o `"unknown"`.
  - **`ForwardedHeaders`:** só é ligado quando `Network:KnownProxies` ou `Network:KnownNetworks` tem algum valor. Roda antes do rate limiter, com `KnownNetworks`/`KnownProxies` limpos e preenchidos só pela configuração.
  - **`appsettings.json`:**
    - `Logging:Console:FormatterName = json` com `IncludeScopes`;
    - `appsettings.Development.json` volta para `simple`;
    - seções `Rag:RateLimit` e `Ai:Pricing`.
- **Compose / `.env.example`:**
  - `Network__KnownNetworks` fica comentado, com uma explicação. No deploy padrão o NGINX roda no host, e a conexão chega ao container pelo gateway da bridge do Docker. Sem configurar a rede, todos os clientes caem em uma partição só: o limite continua seguro, mas é compartilhado.
  - O compose declara uma rede `default` com `ipam` de subnet fixa (`172.30.80.0/24`, configurável). Assim o gateway da bridge, que é por onde chega o NGINX do host, fica determinístico (`172.30.80.1`) e pode ir em `Network__KnownProxies` no deploy. A configuração vem documentada, mas desligada por padrão (D21).
  - O compose não ganha porta nova (I9 mantido).

## Threat model

- **Assets:**
  - orçamento da API de IA;
  - disponibilidade da API;
  - confidencialidade do texto dos PDFs e das perguntas, que não podem ir para os logs.
- **Entradas do atacante:**
  - volume e ritmo de requisições;
  - IP de origem, inclusive rodízio de IPv6;
  - os headers `X-Forwarded-For`, `X-Forwarded-Proto` e `X-Forwarded-Host`;
  - o conteúdo das perguntas e dos PDFs, que chega aos decorators de log.
- **Invariantes:**
  - **I6 (completa):** um IP não passa de `AskPerMinute`/`UploadsPerMinute` nos endpoints de IA nem de `RequestsPerMinute` no geral. O limiter de concorrência global continua.
  - **I7:** os eventos `RagApi.Ai.Usage` e o log de consulta têm só números, enums e o nome do modelo (que vem da configuração). Nenhum texto de usuário, documento, modelo ou erro do provedor entra neles, em nenhum nível de log.
  - **I10:** sem proxy configurado, `X-Forwarded-*` é ignorado. Com proxy configurado, só conexões vindas dele aplicam o header.
  - **I21 (nova), sem IP não é sem limite:** a falta de IP leva à partição `"unknown"`, que é limitada.
- **Abusos → mitigação → evidência:**
  - Flood de `/ask` de um IP → token bucket por IP → teste de 429 com `Retry-After` e outro IP liberado.
  - `X-Forwarded-For` forjado para trocar de partição → I10 → teste negativo: sem proxy configurado, mudar o header não libera; com proxy configurado e conexão vinda de outro IP, também não.
  - Rodízio de IPv6 → `/64` → teste unitário de `PartitionKey`.
  - Vazamento em logs de uso → I7 → teste com sentinela na pergunta, no PDF e no erro do provedor, capturando em `Trace`, e checando que o evento de uso existe com os números esperados.
  - Muitos IPs criando partições (memória) → o `PartitionedRateLimiter` descarta limiters ociosos (bucket cheio) e o `/64` reduz a cardinalidade → risco residual. Um `/48` IPv6 ainda gera 65 mil partições `/64`.
  - Todos os IPv4 numa partição por causa do IPv4 mapeado em IPv6 → `MapToIPv4` → teste unitário.
- **Segredos:** nada novo. Os preços são configuração pública.
- **Risco residual:**
  - Rate limit por IP é contornável com muitos IPs (botnet) e penaliza NAT compartilhado. Sem auth (D5), não há chave melhor que o IP.
  - O custo é uma **estimativa**: os preços da configuração podem ficar desatualizados, e o custo do Azure depende do contrato.
  - Os limiters vivem em memória e valem por instância: com várias réplicas, o limite efetivo multiplica.
  - No encadeamento, uma requisição recusada pelo limiter de IA ou pela concorrência já consumiu um token do limite geral: o bucket não devolve tokens. Aceito.
  - Se o operador configurar `KnownNetworks` amplo demais (por exemplo `0.0.0.0/0`), I10 cai: isso fica documentado no `.env.example`.

## Repository write scope

`src/**`, `tests/**`, `docker-compose.yml`, `.env.example`, `.memory-bank/**`, `.tasks/FEAT-008-observabilidade-de-ia-e-rate-limit-por-ip-fatia-6-do-proj-000/**`.

## Ordered tasks and tests

1. **`AiPricing` + `Ai:Pricing` com validação:**
   - unitário: cálculo e nulos (AC-O2);
   - Theory de opções inválidas (AC-R5/AC-O2).
2. **Decorators de uso e registro na DI:**
   - integração: o upload gera eventos `embedding` com tokens e custo; o `/ask` gera `embedding` + `chat` com tokens e custo, e o chat 500 gera `Outcome=unavailable` (AC-O1);
   - teste I7 com sentinelas em `Trace`;
   - o `CapturingLoggerProvider` passa a guardar os scopes (hoje o `BeginScope` devolve `null`), para checar o `TraceId`/`RequestId` (AC-O3);
   - os stubs passam a devolver `usage`.
3. **Logs JSON e scopes:** só configuração (AC-O3), sem teste dedicado. A correlação é checada no teste de AC-O1 pelo scope capturado.
4. **`ClientIp` + `ForwardedHeaders` condicional:**
   - unitário de `PartitionKey` (IPv4, IPv4 mapeado em IPv6, IPv6 `/64`, nulo);
   - unitário ou integração: `ASPNETCORE_FORWARDEDHEADERS_ENABLED` ligado falha o startup;
   - integração do I10 (header forjado sem proxy; com proxy).
   - Nos testes, o IP da conexão vem de um `IStartupFilter` do projeto de testes que define `RemoteIpAddress` por requisição. Isso fica só nos testes. O filtro roda antes do pipeline do app, ou seja, antes do `UseForwardedHeaders`, como uma conexão real.
   - Ordem no `Program.cs`: `UseForwardedHeaders` é o **primeiro** middleware, antes do `UseExceptionHandler` e do `UseRateLimiter`.
5. **Rate limit por IP:**
   - integração: `/ask` acima do limite → 429 + `Retry-After` + título, e outro IP passa (AC-R1);
   - upload acima do limite (AC-R1);
   - `GET` acima do limite geral, com health liberado (AC-R2).
6. **Compose, `.env.example`, Memory Bank, `review.md`.**

Sem IP, os testes existentes dividem a partição `"unknown"`. Por isso a fixture configura os limites por IP em 10 000, dentro do teto do AC-R5 e acima do total de requisições da suíte (em torno de 300). Os testes novos usam factories próprias com limites baixos e IPs distintos.

## Decisões para o Plan Gate (recomendação: a)

- **D20, algoritmo por IP:**
  - (a) **token bucket**: permite uma rajada curta e mantém a média, e o lease traz `RetryAfter`;
  - (b) janela fixa: mais simples, mas permite o dobro na virada da janela;
  - (c) janela deslizante: suaviza, mas não informa `RetryAfter`.
- **D21, proxies confiáveis:**
  - (a) **lista vazia por padrão**, só a configuração habilita, então o IP da conexão vale até o operador declarar o NGINX. A subnet fixa do compose deixa o valor a declarar (`172.30.80.1`) conhecido;
  - (b) confiar na bridge do Docker por padrão: funciona direto no VPS, mas confia em qualquer container da rede.
- **D22, preços:**
  - (a) **padrões públicos em `appsettings.json`, sobrescrevíveis**, com o custo marcado como estimado;
  - (b) sem padrão, com custo só se configurado.
- **D23, IPv6:**
  - (a) **agrupar por `/64`**;
  - (b) endereço inteiro, contornável por quem tem um `/64` (o normal em VPS e residências).
- **D24, formato do log:**
  - (a) **JSON no console fora de Development**, com scopes, legível por Loki, CloudWatch e `jq`;
  - (b) texto simples, mais legível no terminal e pior para consultas.

## Dependency / supply-chain changes

Nenhuma. `Microsoft.AspNetCore.RateLimiting`, `HttpOverrides` e o console JSON já vêm no framework compartilhado do ASP.NET Core.

## Desvios na implementação (registrados para o review)

- **Limiters não encadeados.** O `GlobalLimiter` escolhe **uma** partição por requisição: `ask:{ip}` no `/ask`, `upload:{ip}` no upload, `all:{ip}` nos demais. Os endpoints de IA não contam no limite geral.
  - Motivo: o 429 tem título inequívoco, e o limite de IA já é o mais estrito.
  - Para o I6 continuar valendo, `AskPerMinute` e `UploadsPerMinute` ≤ `RequestsPerMinute` é validado no startup.
  - Ainda vale que uma recusa pela concorrência gasta um token do limite por cliente (o global roda antes).
- **`Outcome` no log** sai em snake_case (`ok`, `content_filter`, `unavailable`, `timeout`, `canceled`), como no AC-O1.
- **Health:** só o `/health/live` fica fora do rate limit. O `/health/ready` consulta o Postgres e continua no limite geral (achado da security review).
- **Validação de `Network`:** os IPs precisam estar na forma canônica, e os CIDR precisam ser no mínimo /16 (IPv4) ou /48 (IPv6).
