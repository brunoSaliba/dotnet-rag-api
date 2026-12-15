# Plan — FEAT-006 Provedores de IA e ingestão ponta a ponta (fatia 4 do PROJ-000)

Status: **aguardando Plan Gate.** O produto, os critérios AC1–AC4 e AC8, a tabela de erros, D1–D6 e o threat model I1–I10 já foram aprovados no `PROJ-000-init/plan.md`. Este plano detalha a fatia 4.
ID FEAT-006: o FEAT-005 ficou com a fatia 7, planejada em paralelo noutra sessão.
Branch: `feature/FEAT-006-provedores-ia-ingestao`, empilhada sobre `feature/FEAT-004-chunker-por-tokens` (PR #5). Depois do merge do PR #5, faço rebase na `main`.

## Goal and acceptance criteria

Fechar o fluxo de ingestão: upload → extração → chunking → embeddings no provedor → gravação no pgvector. Também listar e remover documentos. O `/ask` fica para a fatia 5, e os logs de tokens e custo, para a fatia 6.

- **AC-I1 (AC1 do PROJ-000):** um upload válido gera um embedding por chunk e grava documento e chunks. A resposta é **201**, com `Location: /documents/{id}` e corpo `{ id, fileName, pageCount, chunkCount }`. O contrato provisório 200 da FEAT-003 deixa de existir.
- **AC-I2 (AC2):** zero chunks → 422 e nada gravado.
- **AC-I3 (AC3), lotes, transação e falhas:**
  - Embeddings em lotes de `Ai:EmbeddingBatchSize` (64).
  - A gravação acontece numa única transação, aberta só depois de todos os embeddings.
  - Falha do provedor → **503**; timeout → **504**. Em ambos, ProblemDetails com título fixo e nada gravado.
  - Resposta fora do contrato (quantidade de vetores ≠ entradas, ou dimensão ≠ 1536) → 503.
- **AC-I4 (AC4), duplicado:** 409 com o id existente e **zero** chamadas de embedding. A corrida que viola o índice único (23505) também vira 409; já está coberta pelo repositório desde a FEAT-002.
- **AC-I5 (pendência da FEAT-004):** mais de `Rag:Upload:MaxChunksPerDocument` chunks → 400 ("excede os limites de processamento") **antes** de qualquer chamada de embedding.
- **AC-I6 (AC8):**
  - `GET /documents` lista `{ id, fileName, pageCount, chunkCount, createdAt }`, do mais novo para o mais antigo.
  - `DELETE /documents/{id}` → 204, com os chunks removidos em cascata; id inexistente → 404.
- **AC-I7, configuração `Ai` validada no startup (fail fast):**
  - `Provider` ∈ {`OpenAI`, `AzureOpenAI`};
  - `ApiKey` obrigatório;
  - `Endpoint` obrigatório e `https` quando o provedor é Azure, e ignorado quando é OpenAI;
  - `EmbeddingModel` obrigatório (no Azure, é o nome do deployment);
  - `EmbeddingBatchSize` de 1 a 256;
  - timeouts positivos.
  
  Configuração inválida impede a API de subir. A chave nunca aparece em log.
- **AC-I8, resiliência:**
  - timeout por tentativa de 15 s e timeout total por lote de 30 s;
  - `NetworkTimeout` do SDK fixado em 35 s, acima do total (o padrão de 100 s fica implícito demais);
  - até 2 retries com backoff exponencial e jitter em erros transitórios (429, 5xx, rede), respeitando `Retry-After`. Um `Retry-After` maior que o restante do total vira 504 (aceito);
  - backoff configurável, para os testes rodarem rápido;
  - circuit breaker com `MinimumThroughput` 5, `FailureRatio` 0,5 e `SamplingDuration` 60 s (≥ 2 × timeout da tentativa, exigido pelo handler); aberto → 503 imediato, sem chamada. Os padrões (100 chamadas) nunca abririam neste volume;
  - os retries do próprio SDK ficam desligados (`ClientRetryPolicy(0)`), para não haver retry duplo.

## Architecture

- **Application (`Ingestion/`):**
  - O `DocumentIngestionService.IngestAsync` substitui o `PreviewAsync`, nesta ordem: hash e duplicado → extração → sanitização → `TokenChunker` → teto de chunks → embeddings em lotes → `Chunk.Create` → `repository.AddAsync` (uma transação).
  - Depende de `IEmbeddingGenerator<string, Embedding<float>>`, do pacote `Microsoft.Extensions.AI.Abstractions` (D1).
  - Novos tipos:
    - `AiProviderException(AiFailure Kind)`, com `Kind` ∈ {`Unavailable`, `Timeout`};
    - `PdfRejectionReason.TooManyChunks`.
- **Infrastructure (`Ai/`):** `AddAiProvider(configuration)`, com `AiOptions` validado no startup.
  - Um `HttpClient` nomeado (`IHttpClientFactory`) com `AddStandardResilienceHandler`, nos tempos do AC-I8.
  - Esse `HttpClient` vira o transporte do SDK (`HttpClientPipelineTransport`), com `ClientRetryPolicy(0)`.
  - **OpenAI:** `OpenAIClient` no endpoint padrão.
  - **Azure:** o mesmo `OpenAIClient`, apontado para `{Endpoint}/openai/v1/` (D13). Endpoint v1 em GA desde ago/2025, autenticado com `Authorization: Bearer <chave>` pelo `ApiKeyCredential`, sem `api-version`.
  - `.GetEmbeddingClient(model).AsIEmbeddingGenerator(defaultModelDimensions: 1536)`. O parâmetro `dimensions` exige `text-embedding-3-*`: o `ada-002` o rejeita, o que daria 503 permanente. Isso fica documentado no `.env.example`.
  - O primary handler do client nomeado tem `AllowAutoRedirect = false` (I19).
  - Os testes trocam o primary handler por um stub (`ConfigurePrimaryHttpMessageHandler`).
  - Esse gerador interno é registrado como serviço keyed. O gerador público é montado por cima, com um `ProviderErrorMappingEmbeddingGenerator` que:
    - `OperationCanceledException` com o token da requisição cancelado → relança sem traduzir. O token é o `RequestAborted`: no timeout de 60 s, o middleware responde 504; no abort do cliente, não há resposta;
    - `TimeoutRejectedException` (Polly, sai crua do transporte) e `TaskCanceledException` com token não cancelado (`NetworkTimeout`) → `Timeout`;
    - `ClientResultException` (o transporte embrulha `HttpRequestException` nela), `HttpRequestException` e `BrokenCircuitException` → `Unavailable`;
    - **`AiProviderException` nunca carrega `InnerException` nem a mensagem original**: a `Message` de `ClientResultException` inclui o corpo do erro do provedor;
    - valida a quantidade e a dimensão dos vetores (`EmbeddingSpec`).
    
    Os testes trocam só o gerador interno, então o mapeamento de erros real continua sendo exercitado. O falso interno lança os tipos reais (`TimeoutRejectedException`, `ClientResultException`), para o teste não virar tautologia.
  - `AiOptions` é uma classe, não `record`: o `ToString` de um record imprimiria a `ApiKey`. As mensagens de validação não ecoam valores.
- **Api:**
  - `POST /documents` → 201;
  - `GET /documents`;
  - `DELETE /documents/{id:guid}`;
  - `AiProviderException` → 503/504 por um `IExceptionHandler` (como pede o PROJ-000), com título fixo. O log registra só o `Kind`, sem o objeto da exceção.
- **Compose / `.env.example`:**
  - a chave vem do secret de arquivo `secrets/ai_api_key`, montado como `Ai__ApiKey` (o mesmo padrão das senhas, via `AddKeyPerFile`). O `.env.example` ensina a criar o arquivo com `tr -d '\r\n'`; sem ele, o `compose up` falha (fail fast, intencional). O CI só roda `docker build`, então não é afetado;
  - `AI_PROVIDER`, `AI_EMBEDDING_MODEL` e `AI_ENDPOINT` documentados;
  - o readiness continua sem checar o provedor.
- **Tempo do upload:** o timeout de 60 s continua valendo, e não há garantia de que 16 lotes caibam nele: os 60 s também cobrem a leitura do multipart e a extração, e um lote lento pode levar até 30 s. Se estourar, a resposta é 504 sem gravação (I18), registrado como risco.
  - 1000 chunks ÷ 64 = 16 lotes sequenciais, ~0,5–1 s cada no caso normal.
  - Um documento de 100 páginas de texto comum dá ~150 chunks, ou 3 lotes.
  - O cancelamento do timeout chega até o SDK e nada é gravado.

**Decisões:**
- **D12, linha de pacotes:**
  - **(a) recomendada:** `Microsoft.Extensions.AI.Abstractions` e `.OpenAI` 10.11.1, a linha alinhada ao .NET 10 LTS. Depende de `System.Text.Json` 10.0.13, abaixo dos nossos 10.0.16, e traz `OpenAI` 2.14.0. O pacote `Microsoft.Extensions.AI` não é necessário: o `DelegatingEmbeddingGenerator` está no Abstractions.
  - **(b):** 11.1.0, que puxa `Microsoft.Extensions.*.Abstractions` 11.x para dentro de um app .NET 10.
- **D13, Azure OpenAI (muda um item de stack do PROJ-000):**
  - **(a) recomendada:** usar o endpoint v1 do Azure OpenAI (`/openai/v1/`), compatível com a API da OpenAI, pelo mesmo SDK `OpenAI`. Fica um só caminho de código e não entra o `Azure.AI.OpenAI`.
  - **(b):** `Azure.AI.OpenAI`. A última versão estável é a 2.1.0, de 2024-12, feita para o `OpenAI` 2.1; a alternativa é a 2.9.0-beta. Uma é antiga e a outra é prerelease.
  
  Nenhuma das duas autentica por Entra ID nesta fatia; a autenticação é por chave, como já aprovado.
- **D14, teto de chunks:**
  - **(a) recomendada:** `Rag:Upload:MaxChunksPerDocument` = 1000. Equivale a ~500 mil tokens, cerca de US$ 0,01 no `text-embedding-3-small`, e 16 lotes cabem no timeout de 60 s.
  - **(b):** 2000. Dá mais folga para documentos longos, mas pode estourar os 60 s quando o provedor está lento.

## Threat model

- **Ativos:**
  - chave do provedor (Secret);
  - orçamento da API (custo);
  - texto dos PDFs (Confidential), que é enviado ao provedor (risco já aceito no PROJ-000);
  - integridade do banco.
- **Entradas do atacante:**
  - o PDF, que define quantidade e conteúdo dos chunks;
  - uploads repetidos;
  - respostas do provedor, que não são confiáveis quanto ao formato.
- **Invariantes:**
  - **I7 (existente, parte desta fatia):** a chave, a mensagem e o corpo de erro do provedor nunca aparecem em ProblemDetails nem em log, inclusive na telemetria do Polly, nos logs `System.Net.Http.HttpClient.*` e no `ToString` das opções.
  - **I17 (nova, teto de custo por upload):**
    - duplicado → 0 chamadas;
    - acima de `MaxChunksPerDocument` → 0 chamadas;
    - nos demais casos, no máximo ⌈chunks / lote⌉ × 3 chamadas (1 + 2 retries);
    - com o circuito aberto, nenhuma chamada.
  - **I18 (nova, atomicidade):** nenhuma falha deixa documento ou chunk parcial gravado. Valem falha do provedor, timeout, resposta fora do contrato e cliente que aborta.
  - **I19 (nova, destino de saída fixo):**
    - o host de saída vem só da configuração do operador: o endpoint fixo da OpenAI, ou o Endpoint do Azure, validado como URI absoluta `https` sem userinfo, query ou path;
    - redirects desligados;
    - nenhuma entrada de requisição muda o destino.
- **Abuso → mitigação → evidência:**
  - **Flood de chunks para gerar custo:** teto antes do provedor e rate limit (fatia 6) → teste AC-I5 com 0 chamadas.
  - **Reenvio do mesmo PDF:** checagem de duplicado antes da extração → teste AC-I4 com 0 chamadas.
  - **Provedor fora do ar ou lento:** retry limitado, timeouts e circuit breaker; 503/504 sem gravar → testes AC-I3 e I18.
  - **Resposta malformada:** validação de quantidade e dimensão → teste com gerador falso que devolve dimensão errada → 503, nada gravado.
  - **Vazamento da chave ou do erro do provedor:**
    - mensagens genéricas e log só com o tipo da exceção;
    - nenhum log das opções;
    - teste com stub HTTP que devolve 401 com uma sentinela no corpo e com chave sentinela: nem a resposta nem os logs capturados as contêm.
- **Segredos:** a chave vem de variável de ambiente, user-secrets ou Compose secret de arquivo, nunca do repositório. `.env.example` e `secrets/` (git-ignorada) estão documentados. Os testes usam uma chave falsa, sem valor real.
- **Risco residual:**
  - O texto dos documentos vai para o provedor (já aceito).
  - Uploads idênticos simultâneos podem pagar embeddings duas vezes antes do 409 (já aceito).
  - `GET`/`DELETE /documents` sem auth nem rate limit (coerente com D5 do PROJ-000: só 127.0.0.1). Um cliente local apaga o corpus, e o ciclo DELETE + re-upload paga os embeddings de novo; o GET não pagina. Rate limit desses endpoints e paginação ficam para a fatia 6.
  - O proxy do ambiente é ignorado no cliente de IA (`UseProxy = false`); quem precisar de proxy corporativo terá de configurá-lo explicitamente (fora do escopo).
  - `AllowAutoRedirect = false` e `UseProxy = false` são só configuração: os testes trocam o handler primário e não os exercitam.
  - O endpoint do Azure aceita qualquer host https: só o operador o define.
  - O Azure não é exercitado contra o serviço real no CI. O teste com stub HTTP valida só a URL `/openai/v1/embeddings`, o `Authorization: Bearer` e a ausência de `api-version`.
  - Um upload grande com provedor lento pode estourar os 60 s → 504 sem gravação.
  - Sem rate limit até a fatia 6: o custo de cada upload fica limitado por I17, mas o número de uploads não. O compose expõe a API só em 127.0.0.1 (D5).

## Repository write scope

`src/**`, `tests/**`, `Directory.Packages.props`, `docker-compose.yml`, `.env.example`, `.memory-bank/**`, `.tasks/FEAT-006-provedores-de-ia-e-ingest-o-ponta-a-ponta-fatia-4-do-proj-000/**`.

## Ordered tasks and tests

1. Adicionar os pacotes ao CPM (D12) e criar `AiOptions` + `AddAiProvider`, com resiliência e mapeamento de erros.
2. Fazer o `IngestAsync` completo, com o teto de chunks.
3. Endpoints de upload (201), listagem e remoção; handler 503/504.
4. Compose e `.env.example` com o secret da chave.
5. Testes (integração com Testcontainers e WebApplicationFactory; gerador falso keyed que registra os lotes e pode falhar):
   - **AC-I1:** upload → 201, `Location`, chunks gravados com vetores de 1536 dimensões;
   - **AC-I2:** 422 sem gravar (ajuste do teste existente);
   - **AC-I3:** 130 chunks → lotes de 64, 64 e 2. `Theory` de falhas, em todos os casos com 0 documentos no banco (I18):
     - `ClientResultException` → 503;
     - `TimeoutRejectedException` → 504;
     - dimensão errada → 503;
     - timeout do upload (prazo curto na configuração de teste) → 504.
   - **AC-I4:** duplicado → 409 e 0 chamadas;
   - **AC-I5:** teto baixo na configuração do teste → 400 e 0 chamadas;
   - **AC-I6:** listagem; delete 204 e depois 404;
   - **AC-I7:** `Theory` de validação de `AiOptions`, em que nenhuma mensagem ecoa a chave. Casos inválidos:
     - sem chave;
     - Azure sem endpoint;
     - Azure com `http`;
     - Azure com userinfo, query ou path;
     - provedor desconhecido;
     - lote 0 e lote 257.
   - **Configuração dos testes:** todos os `WebApplicationFactory` existentes (FEAT-002 e FEAT-003) recebem `Ai:*` falso, com chave sentinela sem valor real.
   - **AC-I8 e I7, com stub `HttpMessageHandler` atrás do cliente real:**
     - 503 e depois 200 → sucesso com 2 chamadas;
     - 503 persistente → exatamente 3 chamadas → 503 e 0 gravados (I17);
     - 401 com sentinela → 503; nem a resposta nem nenhum log capturado (todas as categorias) contém a sentinela ou a chave;
     - Azure → URL `/openai/v1/embeddings`, `Authorization: Bearer <chave sentinela>` e nenhum `api-version`.
6. Memory Bank, revisões de código e de segurança com subagentes, `review.md`, checkpoint, PR.

## Dependency / supply-chain changes

- **Novos pacotes**, todos Microsoft/OpenAI, licença MIT, versões fixadas no CPM com lock files e NuGetAudit:
  - `Microsoft.Extensions.AI.Abstractions` 10.11.1;
  - `Microsoft.Extensions.AI.OpenAI` 10.11.1, que traz `OpenAI` 2.14.0 e `System.ClientModel`;
  - `Microsoft.Extensions.Http.Resilience` 10.11.1, que traz Polly.
- **Fora:** `Azure.AI.OpenAI` (D13 a).

## Artifact review

Revisor independente (subagente, contexto novo; conferiu a documentação da Microsoft e os nuspecs): CHANGES_REQUESTED com 1 High, 6 Medium e 6 Low, todos incorporados.

- **High:** com `ApiKeyCredential`, o SDK autentica com `Authorization: Bearer`, não com o cabeçalho `api-key`. O teste foi corrigido.
- **Medium:**
  - regra de cancelamento explícita, com teste de timeout do upload → 504;
  - `NetworkTimeout` fixado;
  - evidência do teto de I17 (3 chamadas);
  - circuit breaker com parâmetros que de fato abrem;
  - `AiProviderException` sem exceção interna, via `IExceptionHandler`, com logs capturados de todas as categorias;
  - `Ai:*` falso nos testes existentes e secret documentado.
- **Low:**
  - `AiOptions` não é record;
  - validação do endpoint e redirect desligado;
  - `Microsoft.Extensions.AI` removido;
  - onde a dimensão é configurada, e o limite do `ada-002`;
  - risco de tempo registrado;
  - o falso lança os tipos reais.
- **Confirmado pelo revisor:**
  - o endpoint v1 do Azure está em GA e funciona com o SDK `OpenAI` puro;
  - as versões 10.11.1 e as dependências declaradas estão corretas;
  - `AsIEmbeddingGenerator(dimensions)` existe.

