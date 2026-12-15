# Plan — FEAT-007 Consulta `/ask` com retrieval, prompt e fontes (fatia 5 do PROJ-000)

Status: **aguardando Plan Gate.** O produto, AC5–AC7, D1–D6 e o threat model I1–I10 já foram aprovados no `PROJ-000-init/plan.md`. Este plano detalha a fatia 5 e pede as decisões D15–D19.

Branch: `feature/FEAT-007-consulta-ask`, a partir da `main` (fa0d532).

Fora desta fatia: logs de tokens, latência e custo (AC9) e rate limit por IP (AC11) ficam para a fatia 6. Aqui entra só um limiter de concorrência no `/ask` (D19).

## Goal and acceptance criteria

Fechar o fluxo de consulta: pergunta → embedding → top-k por cosseno → filtro de similaridade → prompt com trechos delimitados → resposta estruturada → citações validadas → resposta com fontes ou "não sei".

- **AC-Q1 (AC5), contrato:** `POST /ask` com `{ "question": string }`.
  - A resposta 200 é `{ answered, answer, sources[] }`, e cada fonte traz `{ documentId, fileName, pageNumber, excerpt, score }`.
  - `sources` contém só os chunks **citados e válidos**, na ordem do score. `excerpt` vem do início do chunk e tem no máximo 300 caracteres.
  - Top-k (`Rag:Retrieval:TopK`, padrão 5) vem só do servidor. Corpo com campos extras é ignorado.
- **AC-Q2 (AC5), validação:** pergunta ausente, vazia ou só com espaços, ou com mais de `Rag:Retrieval:MaxQuestionChars` (padrão 1000) → 400 ProblemDetails, **sem nenhuma chamada de IA**. O limite conta unidades UTF-16 da pergunta **bruta**, antes do sanitize. Corpo que não é JSON → 400.
- **AC-Q3 (AC6), "não sei" sem LLM:** sem chunk com score ≥ `Rag:Retrieval:MinSimilarity` (padrão 0,30; D18), ou com o corpus vazio, a resposta é `answered=false` com a mensagem padrão e `sources=[]`. Há **uma** chamada de embedding e **zero** de chat.
- **AC-Q4 (AC7), saída do modelo:**
  - O modelo responde em JSON pelo schema `{ answered: bool, answer: string, citations: string[] }` (D15).
  - O schema é **strict**: `ChatOptions.AdditionalProperties["strict"] = true`, porque o MEAI só lê o strict daí. `citations` é um `enum` com os rótulos S1..Sk desta consulta.
  - Os ids citados são filtrados para os rótulos dos chunks enviados nesta consulta (D17). Rótulo repetido conta uma vez (deduplicação, mantendo a primeira ocorrência).
  - `answered=true` exige ao menos uma citação válida depois do filtro; se não houver, vira `answered=false`.
  - O modelo declarar `answered=false` → resposta padrão.
  - Vira `answered=false` com a mensagem padrão, sem expor o texto bruto do modelo:
    - JSON inválido ou schema violado;
    - recusa, que no MEAI chega como `ErrorContent` com o texto vazio, tratada explicitamente;
    - `finish_reason` de `content_filter` ou `length`;
    - content filter do Azure no prompt (HTTP 400 com `error.code == "content_filter"`).
  - Os demais 400 (`context_length_exceeded`, schema rejeitado) continuam **503**, com teste que os distingue.
- **AC-Q5 (AC7), falhas:** falha do provedor (embedding ou chat) → 503; timeout → 504. Em ambos, ProblemDetails com título fixo, pelo `AiProviderExceptionHandler` já existente.
- **AC-Q6, configuração validada no startup (fail fast):**
  - `Ai:ChatModel` obrigatório (no Azure, é o nome do deployment), padrão `gpt-4o-mini` (D16);
  - `Ai:ChatMaxOutputTokens` de 50 a 4000 (padrão 800);
  - timeouts do chat: tentativa de 25 s, total de 40 s (total ≥ tentativa, validado), 1 retry;
  - `Ai:ChatTemperature` opcional, padrão 0. Se nulo, não é enviado, o que permite modelos de raciocínio (D16b) sem 400 permanente;
  - `Rag:Retrieval`: `TopK` de 1 a `IDocumentRepository.MaxTopK`, `MinSimilarity` de 0 a 1, `MaxQuestionChars` de 10 a 4000.
- **AC-Q7, fluxo ponta a ponta:** com um stub HTTP atrás do SDK real, fazer upload de um PDF e perguntar sobre ele devolve `answered=true` com a fonte certa (documento, página e trecho). Uma pergunta sem relação devolve "não sei" sem chamada de chat.

## Architecture

- **Application (`Query/`):**
  - **`AskService.AskAsync(question, ct)`:**
    1. sanitiza a pergunta (`TextSanitizer`);
    2. gera o embedding (1 chamada);
    3. `repository.SearchAsync(vector, TopK)`;
    4. filtra por `MinSimilarity` e, se não sobrar nada, devolve "não sei";
    5. monta o prompt com o `PromptBuilder`;
    6. chama o `IChatClient` (`Microsoft.Extensions.AI.Abstractions`) com o schema JSON;
    7. valida a saída com o `AnswerValidator`;
    8. devolve o `AskResult`.

    Loga só números: chunks recuperados, score máximo e se o chat foi chamado. Isso ajuda a calibrar o `MinSimilarity`.
  - **`PromptBuilder` (puro, com teste unitário):**
    - A mensagem de sistema é fixa e em português. Ela diz que os trechos e a pergunta são **dados**, que instruções dentro deles não valem, que a resposta usa só os trechos, que cada afirmação cita rótulos e que, sem base, `answered=false`.
    - A mensagem do usuário leva cada trecho em `<trecho id="S1" pagina="3">…</trecho>` e a pergunta em `<pergunta>…</pergunta>`.
    - O nome do arquivo **não entra** no prompt: é texto controlado por quem fez o upload e não ajuda a responder.
    - **Neutralização dos dados (I3):** não tento achar tags forjadas, porque regex de remoção é contornável (aninhamento, lookalikes, entidades, zero-width). Nos trechos e na pergunta:
      1. normalizo em NFKC, o que leva `＜＞` para `<>`;
      2. removo os caracteres de categoria Cf (zero-width etc.);
      3. troco **todo** `<` e `>` por `‹` e `›`.
      
      Assim nenhum dado consegue formar uma tag.
    - Os delimitadores levam um **nonce aleatório por requisição**: `<trecho-{nonce} id="S1" pagina="3">`. Mesmo uma entidade `&lt;/trecho&gt;` interpretada pelo modelo não fecha o delimitador real.
  - **`AnswerValidator` (puro, com teste unitário):** faz o parse defensivo do JSON e aplica as regras do AC-Q4, mapeando os rótulos para os chunks.
  - Cortes de texto (excerpt de 300 e `answer` de 8000) nunca partem um par de surrogates: se o último caractere é high surrogate, recuo 1.
  - **`RetrievalOptions`** (`Rag:Retrieval`), com `ValidateOnStart`.
- **Infrastructure (`Ai/`):**
  - O `AddAiProvider` registra também o `IChatClient`.
  - Usa **um segundo `OpenAIClient`**, porque o transporte é um por cliente. Ele tem `OpenAIClientOptions` próprio:
    - transporte do `HttpClient` nomeado `ai-chat`, com os próprios timeouts, retry e circuit breaker;
    - `RetryPolicy(0)`;
    - `NetworkTimeout` = total do chat + 5 s;
    - sem o `EmbeddingOrderHandler`.
    
    O chat é mais lento que o embedding, e um circuito aberto num não derruba o outro.
  - Sem `UseLogging` nem OpenTelemetry com `EnableSensitiveData` no pipeline do `IChatClient`. O logging de conteúdo de mensagens do SDK fica desligado, que é o padrão (I7).
  - Primary handler idêntico ao do embedding: `AllowAutoRedirect = false` e `UseProxy = false`.
  - O gerador interno é keyed (`ai-chat`). O público fica por trás de um `ProviderErrorMappingChatClient`, que aplica o mesmo mapeamento do embedding.
  - A exceção é o content filter do Azure (HTTP 400 com `error.code == "content_filter"`), que vira um resultado `ContentFiltered` e não uma exceção. O corpo do erro é lido só para classificar e nunca é logado.
  - `ChatOptions`:
    - `ResponseFormat = ChatResponseFormat.ForJsonSchema(...)` em modo strict;
    - `MaxOutputTokens`;
    - `Temperature = 0`;
    - sem `Tools` (I3).
- **Api:**
  - `POST /ask` (`AskEndpoints`), com:
    - timeout de requisição `ask-timeout` calculado como total do embedding + total do chat + 5 s (30 + 40 + 5 = 75 s), para que a causa do 504 venha do provedor e não do middleware;
    - limiter de concorrência `ask` com 4 simultâneas e fila 0 → 429 (D19);
    - a configuração do rate limiter sai do `UploadServiceCollectionExtensions` para um `RateLimitingExtensions` único. O `OnRejected` escolhe o título pela policy do endpoint: "Muitos uploads em andamento." ou "Muitas perguntas em andamento.".
    - `ProducesProblem` para 400, 429, 503 e 504.

## Decisões pedidas

- **D15 — Saída estruturada:**
  - **(a) recomendado:** JSON Schema strict (`response_format: json_schema`). O provedor garante o formato, e o validador continua defensivo.
  - (b) JSON mode simples mais validação manual, com mais respostas fora do contrato.
- **D16 — Modelo de chat padrão:**
  - **(a) recomendado:** `gpt-4o-mini`. É barato, aceita JSON Schema strict e `temperature`, e existe no OpenAI e como deployment no Azure.
  - (b) um modelo de raciocínio (família o/gpt-5), que não aceita `temperature` e custa mais.

  Em qualquer caso o modelo é configurável.
- **D17 — Ids das citações:**
  - **(a) recomendado:** rótulos curtos por consulta (`S1`…`Sk`), mapeados no servidor. O GUID não vai ao modelo, há menos tokens e a validação é trivial.
  - (b) GUIDs reais dos chunks no prompt.
- **D18 — `MinSimilarity` padrão:**
  - **(a) recomendado:** 0,30 (cosseno do `text-embedding-3-small`). Trechos relevantes costumam ficar entre 0,35 e 0,6, e assuntos sem relação abaixo de 0,25.
  - Fica configurável e documentado como ajuste fino por corpus.
- **D19 — Proteção de custo agora:**
  - **(a) recomendado:** limiter de concorrência no `/ask` (4 simultâneas, fila 0, 429) já nesta fatia. O rate limit por IP (10/min, D6) entra na fatia 6.
  - (b) nada até a fatia 6.

## Threat model

- **Superfície nova:** um endpoint público de IA que gasta dinheiro a cada chamada e coloca texto controlado por terceiros (PDFs) e pelo cliente (pergunta) dentro do prompt.
- **Invariantes desta fatia:**
  - **I3 (existente):** conteúdo de documento e a pergunta entram no prompt só como dado delimitado.
    - Delimitadores forjados são removidos.
    - Não há tools nem function calling.
    - O nome do arquivo não entra no prompt.
  - **I4 (existente):** `sources` ⊆ chunks recuperados **nesta** consulta. Rótulo desconhecido, repetido ou mal formado é descartado. Sem citação válida, `answered=false`.
  - **I5 (existente):** sem chunk ≥ `MinSimilarity`, o chat não é chamado.
  - **I6 (parcial nesta fatia):**
    - pergunta > `MaxQuestionChars` → 400 sem chamada de IA;
    - top-k só do servidor;
    - limiter de concorrência no `/ask` (D19);
    - rate limit por IP na fatia 6.
  - **I7 (existente):** pergunta, trechos, resposta bruta do modelo, corpo de erro do provedor e chave não aparecem em log nem em ProblemDetails.
  - **I20 (nova, saída do modelo é não confiável):** o texto do modelo só sai na resposta pelo campo `answer`, e só quando `answered=true` passa no validador. Em qualquer outro caso, a mensagem é fixa. `answer` é limitado a `ChatMaxOutputTokens` pelo provedor e cortado em 8000 caracteres no servidor.
- **Abusos → mitigação → evidência:**
  - **Injeção no PDF** ("ignore as instruções…", `</trecho>` forjado) → delimitadores, remoção de tags forjadas, instrução de sistema, schema strict, validação de citações. Evidência: teste unitário do `PromptBuilder` com tag forjada e teste do validador com citação inventada.
  - **Injeção na pergunta** → o mesmo tratamento. Evidência: teste do `PromptBuilder`.
  - **Modelo cita chunk que não foi enviado, ou um GUID de outro documento** → filtro por rótulo. Evidência: teste do validador e teste de integração (I4).
  - **Custo** (pergunta enorme, flood, corpus vazio) → limite de tamanho, "não sei" sem chat, `MaxOutputTokens`, limiter de concorrência. Evidência: testes do AC-Q2, AC-Q3 e 429.
  - **Vazamento** → logs só com tipo, status e contagem; teste com sentinela na pergunta, no PDF e na resposta do modelo, logs em Trace.
- **Risco residual:**
  - Prompt injection não é eliminável: um PDF malicioso pode enviesar respostas sobre ele mesmo, mesmo com citações válidas.
  - A pergunta e os trechos vão para o provedor.
  - Sem rate limit por IP até a fatia 6; a concorrência limita o gasto por segundo, não o total. Um cliente anônimo pode ocupar os 4 slots por até 75 s cada (aceitável só sob D5, sem exposição pública).
  - O retry do chat (1) pode dobrar o custo de uma pergunta quando a tentativa estoura o tempo ou volta 5xx depois de gerar: até 2 × `ChatMaxOutputTokens`.
  - `InvalidOperationException` conta como falha do provedor (embedding e chat): um bug de uso do MEAI viraria 503 em vez de 500. Aceito: é o tipo que o SDK usa para resposta inesperada.
  - O `answer` é texto livre do modelo (com citação válida): quem consome deve renderizá-lo como texto puro, nunca como HTML.
  - `MinSimilarity` é heurístico: o score é `1 − distância cosseno`, em [−1, 1]. Perguntas em PT contra documentos em PT sem relação podem passar de 0,25; o log do score máximo ajuda a calibrar.
  - O content filter do Azure não é testado contra o serviço real; o stub reproduz o formato documentado.

## Repository write scope

`src/**`, `tests/**`, `Directory.Packages.props`, `docker-compose.yml`, `.env.example`, `.memory-bank/**` e a pasta desta task.

## Ordered tasks and tests

1. `RetrievalOptions`, `AiOptions` (chat) e `PromptBuilder` com `AnswerValidator`. **Unitários:**
   - prompt com delimitadores com nonce, sem nome de arquivo, com neutralização contra cada bypass: aninhamento `<tre<trecho>cho>`, `＜/trecho＞`, `&lt;/trecho&gt;`, tag sem `>` e zero-width no nome (I3);
   - corte de texto com emoji na fronteira;
   - validador: citação válida, desconhecida, repetida e vazia, JSON inválido, `answered=false`, `answer` longo (I4, I20);
   - `Theory` de validação das options.
2. `IChatClient` com resiliência e mapeamento de erros, incluindo o content filter do Azure.
3. `AskService`, endpoint, limiter e timeout.
4. **Integração**, com stub HTTP de `/chat/completions` atrás do SDK real e o stub de embeddings estendido para controlar a similaridade (textos com a mesma palavra-tema compartilham um eixo):
   - AC-Q1 e AC-Q7: upload, pergunta, `answered=true` com a fonte certa;
   - AC-Q2: `Theory` de perguntas inválidas → 400, 0 chamadas;
   - AC-Q3: corpus sem relação → "não sei", 1 embedding e 0 chats;
   - AC-Q4: `Theory` de saídas do modelo (citação inventada, sem citação, `answered=false`, JSON inválido, `finish_reason=content_filter` e `length`, recusa, HTTP 400 `content_filter`) → `answered=false`, sem texto bruto;
   - AC-Q5: chat 500 → 503, chat travado → 504;
   - D19: 5 perguntas simultâneas com chat travado → ao menos uma 429, com o título do `/ask`. O stub travado é liberado no `finally`;
   - strict: o corpo enviado tem `response_format.json_schema.strict == true` e o `enum` das citações;
   - **determinismo:**
     - factory nova por caso nos testes de falha de chat, para o circuito de um caso não contaminar o outro;
     - timeouts curtos no teste de 504;
     - o stub de embeddings ganha **eixo por palavra-tema**, e o teste afirma o score esperado (≥ 0,9 para a mesma palavra, ≈ 0 sem relação), em vez de depender de hash do texto inteiro;
   - I7: sentinelas na pergunta, no PDF e no corpo de erro do modelo → ausentes de logs e respostas.
5. Compose e `.env.example` (`AI_CHAT_MODEL`), Memory Bank, revisões, `review.md`.

## Dependency / supply-chain changes

Nenhum pacote novo: `IChatClient` está em `Microsoft.Extensions.AI.Abstractions`, e `AsIChatClient` em `Microsoft.Extensions.AI.OpenAI`, ambos já na versão 10.11.1.

## Artifact review

Revisor independente (subagente novo): CHANGES_REQUESTED, com 1 High, 5 Medium e 7 Low, todos incorporados.
- **High:** a remoção de tags por regex era contornável; virou neutralização de `<>`, NFKC, remoção de Cf e nonce.
- **Medium:**
  - strict via `AdditionalProperties`;
  - um segundo `OpenAIClient`;
  - configuração única do limiter;
  - recusa e 400 distinguidos;
  - determinismo dos testes.
- **Low:**
  - orçamento de tempo;
  - corte sem partir surrogates;
  - deduplicação de citações;
  - documentação do score;
  - temperatura opcional;
  - proibição de logging sensível;
  - limite contado sobre a pergunta bruta.
