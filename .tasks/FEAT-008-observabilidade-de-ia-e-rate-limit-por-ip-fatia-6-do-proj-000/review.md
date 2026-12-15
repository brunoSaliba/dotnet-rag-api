# Review

## Result

`APPROVED`. Os achados das duas revisões foram corrigidos ou registrados como risco residual. Nenhum Critical ou High ficou aberto.

## Code review

Revisor independente (subagente novo), diff `e9cfac2..20c0b6a`. Veredito: CHANGES_REQUESTED (2 Medium, 4 Low). Não achou bugs de segurança nem de correção.

| Severidade | Achado | Ação |
|---|---|---|
| Medium | `Outcome` era logado como o nome do enum (`Ok`), fora do AC-O1. | Corrigido: snake_case (`ok`, `content_filter`…), com os asserts ajustados. |
| Medium | Desvio dos limiters não encadeados não registrado; o I6 dependia de IA ≤ geral. | Corrigido: validação `AskPerMinute`/`UploadsPerMinute` ≤ `RequestsPerMinute`, com teste. Desvio registrado no plan.md. |
| Low | Comentário sobre o consumo de tokens impreciso. | Corrigido. |
| Low | Valor não booleano no switch do framework dava erro confuso. | Corrigido: mesma comparação do framework (`"true"`, sem diferenciar maiúsculas). |
| Low | Mudar o ipam de uma rede que já existe exige recriá-la. | Documentado no `.env.example`: `docker compose down` (sem -v) uma vez. |
| Low | Sem teste de `timeout`/`canceled`/`content_filter` no log de uso. | Aceito: não é exigido pelo plano, e o mapeamento foi verificado por leitura. |

## Verification against acceptance criteria

Suíte completa verde depois das correções: 95 testes unitários e 131 de integração.

| AC | Evidência |
|---|---|
| AC-O1 | `AiUsageLogTests.Each_ai_call_logs_tokens_cost_and_outcome_without_content` (eventos `embedding`, `embedding`, `chat`, com tokens, modelo e outcome) e `Failed_chat_call_is_logged_with_outcome_and_no_tokens`. |
| AC-O2 | `AiPricingOptionsTests` (cálculo, nulos, validação); custo checado no teste de integração. |
| AC-O3 | Scope `RequestId` presente em cada evento de uso; JSON com scopes em `appsettings.json`. |
| AC-R1 | `RateLimitTests.Ask_beyond_the_per_client_limit_gets_429_with_retry_after_and_other_clients_pass` e `Upload_beyond_the_per_client_limit_gets_429`. |
| AC-R2 | `Other_endpoints_have_the_general_limit_and_only_liveness_is_exempt`. |
| AC-R3 | `Forged_forwarded_for_is_ignored_without_a_trusted_proxy`, `Forwarded_for_is_honored_only_from_the_trusted_proxy` e `Framework_forwarded_headers_switch_is_refused_at_startup`. |
| AC-R4 | `ClientIpTests.Partition_key_maps_ipv4_and_groups_ipv6_by_64` e `Missing_address_falls_into_a_shared_limited_partition`. |
| AC-R5 | `ClientIpTests.Trusted_proxies_are_validated` e `Ai_limits_cannot_exceed_the_general_limit`; `ValidateOnStart`. |

## Scope check

Arquivos alterados todos dentro de `repo_write_scope`: sim.

## Security review

Revisor independente (subagente novo), revisão do diff `e9cfac2..20c0b6a`. Probe com o `ForwardedHeadersMiddleware` do .NET 10.0.16. Veredito: CHANGES_REQUESTED (2 Medium, 3 Low). Não achou bypass do I10 nem vazamento do I7.

**Verificado:**
- **I10:**
  - sem proxy configurado, o `X-Forwarded-For` é ignorado;
  - com proxy configurado, vale o IP mais à direita (`ForwardLimit` 1), e o proxy mapeado em IPv6 é reconhecido;
  - conexão de outra origem ignora o header;
  - o guard do `FORWARDEDHEADERS_ENABLED` cobre maiúsculas, o prefixo `DOTNET_` e a chave sem prefixo.
- **I21:** sem IP, a requisição cai na partição limitada.
- **Concorrência:** continua encadeada depois do limite global.
- **I7:** os logs novos só têm números, enums e o modelo vindo da configuração. O `RequestPath` nos scopes só traz rotas e GUIDs.
- **I9:** mantido.

**Achados e o que foi feito:**
1. **Medium, `/health/ready` isento consultava o banco a cada chamada:** corrigido. Só o `/health/live` fica isento, e o ready está no limite geral (com teste).
2. **Medium, `TRUSTED_PROXY` vazio no deploy com NGINX faz todos dividirem um limite:** mantido vazio por padrão, conforme a D21 (a) aprovada. A configuração fica documentada no `.env.example` e no compose, e a API loga um Warning em Production. **Decisão para o humano:** colocar `TRUSTED_PROXY=172.30.80.1` no `.env` do VPS no deploy.
3. **Low, CIDR amplo e IP abreviado aceitos:** corrigido. A forma canônica é exigida, e o CIDR precisa ser no mínimo /16 (IPv4) ou /48 (IPv6), com testes.
4. **Low, confiar no gateway é confiar em qualquer processo do host:** risco residual registrado. O NGINX deve usar `proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for` (ou `$remote_addr`).
5. **Low, um /48 IPv6 gera 65 mil partições /64:** risco residual registrado (D23). A limpeza de limiters ociosos limita a memória; um limite no NGINX seria a segunda camada.

**Evidência de testes negativos:**
- `Forged_forwarded_for_is_ignored_without_a_trusted_proxy`;
- `Forwarded_for_is_honored_only_from_the_trusted_proxy`;
- `Framework_forwarded_headers_switch_is_refused_at_startup`;
- `Trusted_proxies_are_validated`;
- `Ai_limits_cannot_exceed_the_general_limit`;
- `Partition_key_maps_ipv4_and_groups_ipv6_by_64`;
- `Missing_address_falls_into_a_shared_limited_partition`;
- 429 por cliente (ask, upload, geral);
- sentinelas fora dos logs (`AiUsageLogTests`, em Trace).

**Risco residual:** ver o `plan.md`. Inclui:
- botnet ou NAT compartilhado;
- custo estimado (preços podem ficar desatualizados);
- limiters em memória, por instância;
- token gasto em recusa pela concorrência;
- `KnownNetworks` amplo (agora limitado a /16 ou /48);
- processos do host atrás do gateway confiável;
- partições IPv6.

A aceitação é do humano no review do PR.
