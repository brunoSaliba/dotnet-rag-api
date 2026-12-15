# Review

## Result

`APPROVED`. Todos os achados das duas revisões foram corrigidos ou registrados como risco residual. Nenhum Critical, High ou Medium ficou aberto.

## Code review

Revisor independente (subagente novo), diff `4c78b4e..954adcf`, com uma probe no MEAI 10.11.1 + SDK 2.14.0. Veredito inicial: CHANGES_REQUESTED (2 Medium, 5 Low, 2 Info).

A probe confirmou três pontos:
- `strict:true` chega ao `response_format`;
- a recusa vira `ErrorContent`;
- `max_completion_tokens` e `temperature` são enviados.

| Severidade | Achado | Ação |
|---|---|---|
| Medium | Pergunta só com caracteres de controle chegava vazia ao provedor (503 enganoso). | Corrigido: 400 se vazia após o sanitize, com guarda também no `AskService`. Caso `control-only`. |
| Medium | `/ask` sem limite de corpo (30 MB do Kestrel). | Corrigido: corpo lido à mão, `Content-Length` > 32 KB → 413, além do `RequestSizeLimit`. Caso `huge-body`. |
| Low | O caso `refusal` não exercitava o ramo de `ErrorContent`. | Corrigido: conteúdo válido junto com a recusa. |
| Low | 32 eixos de tema no stub, com risco de colisão. | Corrigido: 512 eixos. |
| Low | `ChatStub` registrava pelo nome errado (coincidência de valor). | Corrigido: usa `ChatHttpClientName`. |
| Low | O compose não repassava `Ai__ChatTemperature`. | Corrigido: `AI_CHAT_TEMPERATURE` no compose e no `.env.example`. |
| Low | `InvalidOperationException` vira 503. | Residual registrado no plan.md. |
| Info | Teste do 429 dependia do timeout do chat. | Timeouts de 120 s nesse teste. |
| Info | AC-Q5 sem caso de falha do embedding. | Caso `embedding-error` → 503. |

## Verification against acceptance criteria

Suíte completa verde depois das correções: 90 testes unitários e 101 de integração.

- **AC-Q1/AC-Q7:** `AskTests.Question_about_a_document_is_answered_with_the_right_source` (fonte, página, trecho e score; strict, enum, sem tools, sem nome de arquivo, temperature, max tokens).
- **AC-Q2:** `Invalid_question_is_rejected_without_calling_ai` (ausente, vazia, só espaços, só controles, longa demais, não JSON → 400; corpo enorme → 413; 0 chamadas).
- **AC-Q3:** `Unrelated_question_is_not_answered_and_chat_is_not_called` (1 embedding, 0 chats).
- **AC-Q4:** `Unusable_model_output_is_not_answered_and_never_exposed` (8 casos), `AnswerValidatorTests`.
- **AC-Q5:** `Chat_failures_map_to_503_or_504` (chat 500, outro 400, timeout, falha do embedding).
- **AC-Q6:** `AiOptions` e `RetrievalOptions` com `ValidateOnStart`; startup verde em todos os testes.
- **D19:** `Concurrent_questions_beyond_the_limit_get_429`.
- **I3:** `PromptBuilderTests` (7 variantes de delimitador forjado, nonce, nome de arquivo ausente).
- **I7:** `Question_document_and_provider_error_never_reach_logs_or_responses`.

## Scope check

Arquivos alterados todos dentro de `repo_write_scope`: sim.

## Security review

Revisor independente (subagente novo), revisão estática do diff `4c78b4e..954adcf`. Veredito: CHANGES_REQUESTED (1 Medium, 3 Low). Não encontrou como quebrar I3, I4, I5, I7 nem I20.

**Invariantes verificados:**
- **I3:** NFKC antes da remoção de Cf e da troca de `<>`, então nenhuma tag é reconstruída; nonce de 48 bits por requisição, nunca devolvido; mensagem de sistema constante; sem tools; nome de arquivo fora do prompt.
- **I4/I20:** schema strict com enum, filtro por rótulo e deduplicação; `answer` limitado a 8000 caracteres e excerpt a 300.
- **I5:** score NaN não passa no `>=`; corpus vazio dá 0 trechos, então o chat não é chamado.
- **I7:** logs só com contagens, tipos e status; o corpo do content filter é parseado e nunca logado; `ThrowOnBadRequest = false` loga só no nível Debug e sem o valor.
- **Refactor do limiter:** a policy do upload ficou idêntica.

**Achados e o que foi feito:**
1. **Medium, sem limite de corpo no `/ask`:** corrigido com teto de 32 KB → 413 antes de ler.
2. **Low, pergunta só com controles:** corrigida (ver o code review).
3. **Low, um cliente anônimo ocupa os 4 slots:** residual até a fatia 6; aceitável só sob D5.
4. **Low, retry do chat pode dobrar o custo:** residual registrado.

**Evidência de testes negativos:**
- `PromptBuilderTests.Forged_delimiters_in_data_cannot_form_a_tag`;
- `AnswerValidatorTests.Anything_outside_the_contract_is_not_answered`;
- `Invalid_question_is_rejected_without_calling_ai`;
- `Unrelated_question_is_not_answered_and_chat_is_not_called`;
- `Unusable_model_output_is_not_answered_and_never_exposed`;
- `Concurrent_questions_beyond_the_limit_get_429`;
- `Question_document_and_provider_error_never_reach_logs_or_responses`.

**Risco residual:** ver "Risco residual" no `plan.md`. Inclui:
- prompt injection não eliminável;
- pergunta e trechos enviados ao provedor;
- sem rate limit por IP até a fatia 6;
- custo do retry;
- `answer` que deve ser renderizado como texto puro;
- `MinSimilarity` heurístico;
- content filter do Azure só testado com stub.

A aceitação é do humano no review do PR.
