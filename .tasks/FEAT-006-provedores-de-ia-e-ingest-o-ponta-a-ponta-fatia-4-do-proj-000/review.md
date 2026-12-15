# Review

## Result

`APPROVED`. Todos os achados das duas revisões foram corrigidos ou registrados como risco residual. Nenhum Critical, High ou Medium ficou aberto.

## Code review

Revisor independente (subagente novo), diff `2ce6fc0..e056481`. Veredito inicial: CHANGES_REQUESTED (2 Medium, 6 Low).

| Severidade | Achado | Evidência | Ação |
|---|---|---|---|
| Medium | O SDK casa o vetor com o texto pela posição e ignora `data[].index`. Uma resposta fora de ordem gravaria cada chunk com o vetor de outro. | `DocumentIngestionService` (pareamento posicional) | Corrigido: `EmbeddingOrderHandler`, que fica fora da resiliência, exige `data[i].index == i`; se não, 503. Teste `out-of-order`. |
| Medium | O circuit breaker aberto (AC-I8/I17) não tinha teste. | `IngestionTests` | Corrigido: `Open_circuit_rejects_without_calling_the_provider` cobre 3 uploads, com 3, 2 e 0 chamadas. |
| Low | O teste do 422 não verificava que nada foi gravado. | `UploadDocumentTests.Pdf_without_extractable_text_returns_422` | Corrigido: o teste confere sha ausente no banco e 0 chamadas. |
| Low | O pareamento vetor↔chunk não era conferido. | `Valid_upload_returns_201...` | Corrigido: cada chunk tem o vetor determinístico do próprio texto. |
| Low | Qualquer exceção virava 503, inclusive bugs de código. | `ProviderErrorMappingEmbeddingGenerator` | Corrigido: o catch ficou restrito a falhas de provedor e transporte. Teste `invalid-json` → 503. |
| Low | O `Location` apontava para uma rota inexistente. | `DocumentsEndpoints` | Corrigido: `GET /documents/{id}`, com o teste seguindo o `Location`. |
| Low | `GET /documents` não pagina. | `DocumentsEndpoints` | Residual: vai para a fatia 6. |
| Low | `AllowAutoRedirect`/`UseProxy` não têm teste. | `AiServiceCollectionExtensions` | Residual: são só configuração, registrado no plan.md. |

Desvio do plano: a validação de quantidade e de dimensão dos vetores ficou na Application (`DocumentIngestionService.EmbedAsync`), não no wrapper. A ordem é validada no pipeline HTTP, porque o `GeneratedEmbeddings` não expõe a resposta bruta. Isso não muda o comportamento pedido: tudo vira 503 sem gravar nada.

## Verification against acceptance criteria

Suíte completa verde depois das correções: 67 testes unitários e 78 de integração.

- **AC-I1:** `IngestionTests.Valid_upload_returns_201_and_persists_chunks_with_vectors` (201, `Location` seguível, vetores de 1536 dimensões pareados).
- **AC-I2:** `UploadDocumentTests.Pdf_without_extractable_text_returns_422` (nada gravado, 0 chamadas).
- **AC-I3:** `Embeddings_are_requested_in_batches_of_the_configured_size` (lotes cheios + resto); `Provider_failures_map_to_503_or_504_and_persist_nothing` (5xx, timeout de tentativa, dimensão errada, timeout do upload, fora de ordem, JSON inválido; 0 documentos).
- **AC-I4:** `Duplicate_upload_returns_409_without_calling_the_provider`.
- **AC-I5:** `Too_many_chunks_is_rejected_before_any_embedding_call`.
- **AC-I6:** `Documents_can_be_listed_and_deleted` (lista; 204 e depois 404; chunks em cascata).
- **AC-I7:** `AiOptionsTests.Ai_options_are_validated_without_echoing_the_key` (13 casos).
- **AC-I8:** `Transient_failure_is_retried_and_persistent_failure_stops_after_three_calls`, `Open_circuit_rejects_without_calling_the_provider`, `Azure_uses_the_v1_endpoint_with_bearer_key_and_no_api_version`.

## Scope check

Arquivos alterados todos dentro de `repo_write_scope`: sim. A sugestão de pôr `secrets/` no `.dockerignore` ficou fora do escopo aprovado; foi registrada como follow-up e não implementada.

## Security review

Revisor independente (subagente novo), revisão estática do diff `2ce6fc0..e056481`. Veredito: **APPROVED**, sem Critical, High ou Medium.

**Invariantes verificados:**
- **I7, sem vazamento:**
  - `AiProviderException` tem mensagem fixa e não leva inner exception;
  - o log registra só o tipo da exceção e o status HTTP;
  - a telemetria do Polly não lê o corpo da resposta;
  - o logging do `HttpClient` redige os cabeçalhos;
  - `AiOptions` é classe, sem `ToString` que exponha a chave.
- **I17, teto de chamadas por upload:**
  - no máximo ⌈1000/64⌉ × 3 = 48 chamadas;
  - o retry do SDK está desligado;
  - o teto de chunks é checado antes de qualquer embedding;
  - o `Retry-After` fica limitado pelos timeouts.
- **I18, atomicidade:** um único `SaveChangesAsync`, com o token da requisição.
- **I19, destino fixo:**
  - redirect desligado;
  - o SDK não lê base URL de variável de ambiente;
  - nenhuma entrada da requisição muda o host.
- **Supply chain:** `dotnet list package --vulnerable --include-transitive` limpo; CI em locked mode.

**Achados (Low/Info) e o que foi feito:**
1. **`.dockerignore` sem `secrets/`:** fora do escopo; vira follow-up. O Dockerfile só copia `src/`, então a chave não entra na imagem.
2. **Proxy do ambiente desviava o tráfego:** corrigido com `UseProxy = false`.
3. **Endpoint do Azure aceita qualquer host https:** registrado como residual, porque só o operador o define.
4. **`TryWriteAsync` falso virava 500:** corrigido com fallback JSON, e o handler retorna `true`.
5. **`GET`/`DELETE` sem auth nem rate limit, e o custo de re-embedding após delete:** registrado como residual; o rate limit fica para a fatia 6.
6. **`.env.example` deixava a chave no histórico do shell:** corrigido com `read -rs`.
7. **I7 só era testado no 401:** corrigido; a `Theory` cobre 401 e 500 (o 500 passa por retry e telemetria).

**Evidência de testes negativos:**
- `Provider_error_body_and_api_key_never_reach_responses_or_logs` (401 e 500, logs em Trace);
- `Provider_failures_map_to_503_or_504_and_persist_nothing`;
- `Too_many_chunks_is_rejected_before_any_embedding_call`;
- `Open_circuit_rejects_without_calling_the_provider`;
- `Azure_uses_the_v1_endpoint_with_bearer_key_and_no_api_version`.

**Risco residual:** ver "Risco residual" no `plan.md`. Inclui o texto dos documentos enviado ao provedor, a duplicidade em corrida, o Azure não testado contra o serviço real, `GET`/`DELETE` abertos em 127.0.0.1 e o proxy ignorado. A aceitação é do humano no review do PR.
