# dotnet-rag-api

API de **RAG (Retrieval-Augmented Generation)** em .NET 10. Você envia PDFs e faz perguntas sobre eles. A resposta vem **com as fontes** (documento, página e trecho) ou com um "não sei" explícito quando os documentos não sustentam uma resposta.

Projeto de portfólio para vagas de backend .NET sênior. O foco é mostrar decisões de engenharia defensáveis: segurança desde o desenho, resiliência com o provedor de IA, custo sob controle, testes que exercitam o caminho real e CI com análise de segurança.

> **English summary** at the end of this file.

## Resultados

[![CI](https://github.com/brunoSaliba/dotnet-rag-api/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/brunoSaliba/dotnet-rag-api/actions/workflows/ci.yml)

Provas de que funciona, com números reais:

| O quê | Resultado | Onde ver |
|---|---|---|
| Testes automatizados (unitários + integração com Postgres real) | **258 de 258 passando** no CI da `main` | badge acima |
| Retrieval (Hit@5 / MRR, 39 perguntas) | **100% / 1,00** | [avaliação](docs/evaluation.md) |
| Responde quando há resposta | **100%** (29 de 29) | idem |
| Diz "não sei" quando não há | **100%** (10 de 10), sem inventar | idem |
| Citações corretas (documento e página) | **100%** (29 citações) | idem |
| LLM-juiz (1–5): fidelidade aos trechos / equivalência / relevância | **5,00 / 4,90 / 4,03** | idem |
| Custo de uma avaliação completa | **US$ 0,0063** | idem |
| Em produção (`https://rag.bneli.tech`) | no ar com HTTPS, HSTS, chave de API obrigatória (401 sem chave) e rate limit (429 após 120 req/min por IP, que ignora `X-Forwarded-For` forjado) | [health check](https://rag.bneli.tech/health/ready) (público) e [Demonstração](#demonstração) |

Avaliação de 2026-12-14 com `text-embedding-3-small` e `gpt-4o-mini`; verificação de produção na mesma data.

> **Leia os 100% com cuidado:** o dataset da avaliação é pequeno (39 perguntas) e fictício. Os números servem para detectar regressão e calibrar o limiar, não provam qualidade em um corpus real. Veja a [leitura da avaliação](docs/evaluation.md#leitura) e as [limitações](docs/evaluation.md#limitações).

## Demonstração

A API está no ar em `https://rag.bneli.tech`, com um corpus de demonstração: os 3 documentos fictícios do dataset de avaliação (política de RH da "Aurora", contrato de suporte "Nimbus" e manual do sensor "Hidra"). Não há chave pública: as saídas abaixo foram capturadas em produção em 2026-12-14.

> **É uma API, sem interface web.** Abrir `https://rag.bneli.tech/` no navegador retorna `401` (JSON "Chave de API ausente"), e isso é proposital: tudo exige chave, para que ninguém gaste os créditos do provedor de IA. Para conferir que está no ar, o único endereço público é o health check: [`https://rag.bneli.tech/health/ready`](https://rag.bneli.tech/health/ready), que responde `Healthy`.

Pergunta com resposta nos documentos, com a fonte (documento, página e trecho):

```http
POST /ask
{"question":"Quantos dias de férias o colaborador da Aurora tem por ano?"}
```

```json
{
  "answered": true,
  "answer": "O colaborador da Aurora tem direito a 30 dias corridos de férias a cada período aquisitivo de 12 meses.",
  "sources": [
    {
      "documentId": "01a276dc-63b6-7f61-bc08-94132958d4ab",
      "fileName": "politica-rh-aurora.pdf",
      "pageNumber": 1,
      "excerpt": "Política de Férias da Aurora Tecnologia. Todo colaborador tem direito a 30 dias corridos\nde férias a cada período aquisitivo de 12 meses. As férias podem ser divididas em até\ntrês períodos, desde que um deles tenha no mínimo 14 dias corridos e os demais no mínimo\n5 dias cada. O pedido de férias deve",
      "score": 0.7978216002670381
    }
  ]
}
```

Pergunta sem resposta nos documentos: a API diz que não sabe, sem inventar.

```http
POST /ask
{"question":"Qual o valor do vale-refeição mensal da Aurora?"}
```

```json
{"answered":false,"answer":"Não encontrei nos documentos informação suficiente para responder.","sources":[]}
```

Para reproduzir localmente, gere os mesmos PDFs com `dotnet run --project eval/RagApi.Evaluation -- --export-pdfs <pasta>` (veja [docs/evaluation.md](docs/evaluation.md)).

## Como funciona

```mermaid
flowchart LR
    subgraph Ingestão ["POST /documents"]
        U[PDF] --> V["Validação<br/>tamanho, %PDF-, SHA-256"]
        V -->|duplicado| D409[409]
        V --> W["Extração em processo isolado<br/>PdfPig + limites"]
        W --> S[Sanitização]
        S --> C["Chunking<br/>500 tokens, overlap 75"]
        C --> E1["Embeddings em lote"]
        E1 --> DB[("Postgres + pgvector<br/>HNSW cosseno")]
    end

    subgraph Consulta ["POST /ask"]
        Q[Pergunta] --> E2[Embedding]
        E2 --> K["Top-k por cosseno"]
        DB --> K
        K --> F{"score ≥ 0,30?"}
        F -->|não| NS["'não sei'<br/>sem chamar o chat"]
        F -->|sim| P["Prompt com trechos<br/>delimitados por nonce"]
        P --> LLM["Chat com JSON Schema strict"]
        LLM --> AV["Validação das citações"]
        AV --> R["Resposta + fontes"]
    end
```

1. **Ingestão:** o PDF é validado antes de qualquer custo de IA.
   - O texto é extraído página a página, num **processo filho isolado**, com limites de memória e de tempo.
   - Em seguida é sanitizado e dividido em chunks por tokens (`cl100k_base`, o mesmo tokenizer do modelo de embedding).
   - Os chunks viram embeddings e são gravados numa única transação.
2. **Consulta:** a pergunta vira um embedding e os 5 chunks mais próximos são buscados.
   - Se nenhum passa do limiar de similaridade, a API responde "não sei" **sem pagar o chat**.
   - Senão, o modelo responde em JSON com citações (`S1..Sk`), e só citações de trechos realmente enviados viram fontes.

## Endpoints

| Método | Rota | Descrição |
|---|---|---|
| `POST` | `/documents` | Upload de 1 PDF (multipart, campo `file`). `201` com `id`, `fileName`, `pageCount`, `chunkCount`, `createdAt`. |
| `GET` | `/documents` | Lista os documentos (mais novo primeiro). |
| `GET` | `/documents/{id}` | Detalhe de um documento. `404` se não existir. |
| `DELETE` | `/documents/{id}` | Remove o documento e os chunks. `204` ou `404`. |
| `POST` | `/ask` | `{ "question": "..." }` → `{ answered, answer, sources[] }`. |
| `GET` | `/health/live` | Liveness, sem dependências. |
| `GET` | `/health/ready` | Readiness: checa o Postgres. |

**Autenticação:** todo endpoint, exceto os health checks, exige uma chave de API no header `X-API-Key`. Os escopos são:
- `read`: listar e ler documentos e perguntar;
- `write`: enviar e apagar documentos.

Uma chave pode ter os dois. Endpoint novo nasce fechado: abrir um exige `AllowAnonymous` explícito, e um teste garante que só os health checks são anônimos.

Todos os erros saem em **ProblemDetails** (RFC 9457) com títulos fixos, sem detalhes internos.

| Situação | Status |
|---|---|
| Pergunta vazia, longa demais ou corpo inválido; PDF vazio, cifrado, com páginas ou texto demais, ou compressão não suportada | 400 |
| PDF já enviado (mesmo SHA-256) | 409 |
| Sem chave, chave vazia, repetida ou desconhecida (mesma resposta, com `WWW-Authenticate: ApiKey`) | 401 |
| Chave sem o escopo do endpoint | 403 |
| Arquivo ou corpo acima do limite | 413 |
| Não é PDF, ou não é multipart | 415 |
| PDF sem texto extraível (ex.: escaneado) | 422 |
| Limite por cliente ou de concorrência atingido (com `Retry-After` no limite por cliente) | 429 |
| Provedor de IA indisponível / sem resposta no prazo | 503 / 504 |

### Exemplos

```bash
export RAG_API_KEY=<sua chave de API>   # gerada como em "Chave de API", abaixo

curl -H "X-API-Key: $RAG_API_KEY" -F "file=@contrato.pdf;type=application/pdf" http://localhost:8080/documents

curl -H "X-API-Key: $RAG_API_KEY" -H "Content-Type: application/json" \
     -d '{"question":"Qual é o prazo de rescisão?"}' \
     http://localhost:8080/ask
```

```json
{
  "answered": true,
  "answer": "O prazo de rescisão é de 30 dias, com aviso por escrito.",
  "sources": [
    {
      "documentId": "6f1c…",
      "fileName": "contrato.pdf",
      "pageNumber": 3,
      "excerpt": "A rescisão poderá ser solicitada por qualquer das partes com 30 dias…",
      "score": 0.82
    }
  ]
}
```

Sem base nos documentos: `{"answered": false, "answer": "Não encontrei nos documentos informação suficiente para responder.", "sources": []}`.

## Como rodar

**Pré-requisitos:**
- Docker com Compose;
- uma chave da OpenAI ou do Azure OpenAI (de preferência dedicada e com limite de gasto);
- para desenvolver e testar fora do Docker, o SDK do .NET 10 (versão em `global.json`).

```bash
cp .env.example .env            # ajuste se quiser; nada secreto vai aqui
mkdir -p secrets
openssl rand -hex 24 | tr -d '\r\n' > secrets/db_admin_password
openssl rand -hex 24 | tr -d '\r\n' > secrets/db_app_password
read -rs K && printf '%s' "$K" | tr -d '\r\n' > secrets/ai_api_key && unset K   # cole a chave e Enter
# Gere a chave de API (abaixo) e ponha o hash em API_KEY_HASH no .env
docker compose up -d --build
curl http://localhost:8080/health/ready
```

- **Segredos:** os segredos ficam em `./secrets/` (fora do Git) e entram como **Compose secrets**. Nunca vão para variáveis de ambiente, para a imagem nem para o repositório. Sem a chave de IA, a API não sobe.
- **Linux:** os containers rodam com outros UIDs e precisam ler esses arquivos. Veja o `.env.example`.
- **Azure OpenAI:** use `AI_PROVIDER=AzureOpenAI` e `AI_ENDPOINT=https://<recurso>.openai.azure.com`. Os modelos são os nomes dos deployments. O embedding precisa ser `text-embedding-3-*` (1536 dimensões), e o chat precisa aceitar JSON Schema strict (ex.: `gpt-4o-mini`).
- **Desenvolvimento local sem Docker:** use `dotnet user-secrets` para `Ai:ApiKey`, `Database:Password` e a chave de API (abaixo).

### Chave de API

A API guarda só o **SHA-256** da chave; o valor fica com o cliente. Gere uma chave (256 bits aleatórios) e o hash:

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); $k = 'rag_' + ([Convert]::ToBase64String($b).TrimEnd('=').Replace('+','-').Replace('/','_')); $h = -join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($k)) | ForEach-Object { $_.ToString('x2') }); "Chave (cliente): $k"; "Hash (config):  $h"
```

```bash
k="rag_$(openssl rand -base64 32 | tr '+/' '-_' | tr -d '=\r\n')"; echo "Chave (cliente): $k"; echo "Hash (config):  $(printf %s "$k" | openssl dgst -sha256 -r | cut -d' ' -f1)"
```

- **Docker:** `API_KEY_HASH=<hash>` no `.env`. O Compose cria a chave `default` com `read` e `write` e recusa subir sem o hash.
- **Sem Docker:** guarde a configuração no user-secrets:

  ```bash
  dotnet user-secrets set Auth:ApiKeys:0:Id dev --project src/RagApi.Api
  dotnet user-secrets set Auth:ApiKeys:0:Hash <hash> --project src/RagApi.Api
  dotnet user-secrets set Auth:ApiKeys:0:Scopes:0 read --project src/RagApi.Api
  dotnet user-secrets set Auth:ApiKeys:0:Scopes:1 write --project src/RagApi.Api
  ```
- **Mais chaves:** `Auth:ApiKeys:1:*`, `Auth:ApiKeys:2:*` e assim por diante (no Compose, via `docker-compose.override.yml`).
- **Revogar:** tire a entrada da configuração e reinicie.
- **Validação no startup:** sem chave, com hash malformado, com id ou hash repetido, ou com escopo desconhecido, a API não sobe.

### Deploy (produção)

A API roda na VPS atrás do NGINX do host, com TLS do Let's Encrypt:
- **Imagem:** a do GHCR, fixada por digest (só a publicada pelo pipeline, depois do CI e do Trivy).
- **Portas:** API só no loopback; Postgres sem porta no host.
- **Isolamento:** projeto Compose com nome próprio e rotação de log.
- **Deploy:** sem pipeline de deploy (nenhuma chave SSH no GitHub). O passo a passo, com rollback por digest e gestão de chaves, está em [docs/deploy.md](docs/deploy.md); o compose de produção, em `deploy/docker-compose.yml`.

### Testes

```bash
dotnet test --solution RagApi.slnx
```

- **Unitários:** chunking, prompt, validação da saída do modelo, opções e preços.
- **Integração:** **Testcontainers** sobem um Postgres com pgvector real; o Docker precisa estar rodando.
- **Provedor de IA:** substituído por **stubs HTTP atrás do SDK real**. O caminho real de serialização, resiliência e mapeamento de erros é exercitado, e nenhum teste sai para a rede nem gasta tokens.

### Avaliação da qualidade

```bash
dotnet user-secrets set Ai:ApiKey <sua-chave> --project eval/RagApi.Evaluation
dotnet run -c Release --project eval/RagApi.Evaluation
```

Ingere três documentos fictícios e faz 39 perguntas (10 sem resposta nos documentos) contra o provedor real. O relatório traz:
- Hit@k e MRR do retrieval;
- taxa de "não sei" correto e precisão das citações;
- notas de um LLM-juiz;
- uma varredura do `MinSimilarity` que recomenda o limiar com números.

Custa centavos, com teto checado antes da primeira chamada, e roda fora do CI. Detalhes em [`docs/evaluation.md`](docs/evaluation.md).

## Configuração

Os padrões ficam em `src/RagApi.Api/appsettings.json`, e tudo é validado no startup (a API não sobe com configuração inválida). Os principais:

| Chave | Padrão | Para quê |
|---|---|---|
| `Rag:Upload:MaxFileSizeMb` / `MaxPages` | 10 / 100 | Limites do PDF |
| `Rag:Upload:MaxConcurrentUploads` | 2 | Uploads simultâneos (cada um ocupa um processo de parse) |
| `Rag:Chunking:ChunkTokens` / `OverlapTokens` | 500 / 75 | Tamanho e sobreposição dos chunks |
| `Rag:Retrieval:TopK` / `MinSimilarity` | 5 / 0,30 | Trechos recuperados e limiar do "não sei" |
| `Rag:Retrieval:MaxQuestionChars` / `MaxConcurrentQuestions` | 1000 / 4 | Tamanho da pergunta e perguntas simultâneas |
| `Rag:RateLimit:AskPerMinute` / `UploadsPerMinute` / `RequestsPerMinute` | 10 / 5 / 120 | Limites por cliente (chave de API; IP para requisições sem chave válida) |
| `Auth:ApiKeys:N:Id` / `Hash` / `Scopes` | — (obrigatório) | Chaves aceitas: id, SHA-256 em hex e escopos (`read`, `write`) |
| `Ai:Provider`, `Ai:EmbeddingModel`, `Ai:ChatModel` | OpenAI, `text-embedding-3-small`, `gpt-4o-mini` | Provedor e modelos |
| `Ai:Pricing:*` | preços públicos (US$/1M tokens) | Custo **estimado** nos logs |
| `Network:KnownProxies` / `KnownNetworks` | vazio | Proxies cujo `X-Forwarded-For` vale |

Atrás de um reverse proxy (ex.: NGINX no host), defina `TRUSTED_PROXY=172.30.80.1`, o gateway da rede fixa do compose. Sem isso, todos os clientes dividem o mesmo limite por IP.

## Decisões e trade-offs

| Decisão | Escolha | Por quê / custo |
|---|---|---|
| Abstração de IA | **Microsoft.Extensions.AI** em vez de Semantic Kernel | Interfaces pequenas (`IChatClient`, `IEmbeddingGenerator`), fáceis de decorar e testar; o RAG aqui não precisa de planners nem de plugins. |
| Vetores | **EF Core + pgvector**, índice **HNSW** (cosseno) | Um banco só para metadados e vetores, transação única na ingestão. HNSW dá boa recuperação sem treino; o custo é memória e escrita mais lenta. |
| Ingestão | **Síncrona** (201 com o resultado) | Simples de usar e de testar. Limitada por timeout de 60 s, 2 uploads simultâneos e teto de chunks; documentos muito grandes pediriam fila + `202`. |
| Chunking | **Por tokens** (500, overlap 75), sem atravessar páginas | Casa com o limite do modelo de embedding e preserva a página para citar. O overlap evita cortar uma ideia ao meio, ao custo de ~15% de tokens a mais. |
| Parse de PDF | **Processo filho isolado** com limites de heap, tempo e prioridade | PDF é entrada hostil; um PDF malicioso derruba só o filho, não a API. O custo é iniciar um processo por upload. |
| "Não sei" | **Limiar de similaridade antes do LLM** (0,30) | Pergunta sem relação não paga o chat e não convida a alucinação. O valor é calibrado pela varredura da [avaliação](docs/evaluation.md). |
| Avaliação | **Dataset fictício + métricas determinísticas + LLM-as-judge**, fora do CI | Retrieval (Hit@k, MRR) e abstenção medidos sem depender do juiz; o juiz complementa a qualidade do texto. Sem chave no CI e sem custo recorrente; o CI testa as métricas. |
| Saída do modelo | **JSON Schema strict** com citações em `enum` (`S1..Sk`) | O modelo não consegue citar um trecho que não recebeu; saída fora do contrato vira "não sei", nunca texto bruto. |
| Prompt injection | Trechos e pergunta **delimitados por nonce** e neutralizados (NFKC, sem caracteres invisíveis, `<>` trocados) | Reduz a chance de o conteúdo do PDF se passar por instrução. Não elimina o risco (ver Limitações). |
| Resiliência | `Microsoft.Extensions.Http.Resilience` (timeout por tentativa, retry com jitter, circuit breaker), retries do SDK desligados | Um só nível de retry, com teto de custo previsível. Embedding e chat têm clientes e circuitos separados. |
| Autenticação | **API key** no header `X-API-Key`, guardada como **SHA-256** na configuração, com escopos `read` e `write`, fechada por padrão | O mais simples para poucos clientes conhecidos, sem endpoint de admin nem banco. Hash rápido basta porque a chave tem 256 bits aleatórios, e um hash lento (bcrypt) só abriria espaço para DoS. Revogar exige reiniciar; OAuth/JWT faria sentido com usuários finais. |
| Rate limit | **Token bucket por chave** (por IP sem chave válida) e **concorrência global** nos endpoints de IA | A chave contém um cliente mesmo atrás de NAT; o IP freia força bruta de chaves; a concorrência contém o gasto total por segundo. IPv6 é agrupado por /64. |
| Observabilidade | **Logs estruturados** (JSON) por chamada de IA: tokens, latência, custo estimado e resultado | Responde "quanto custou e quanto demorou" sem dependência nova. OpenTelemetry fica para quando houver um backend de métricas. |

## Segurança

O projeto tem um threat model com invariantes explícitas, cada uma coberta por testes negativos:
- **Autenticação:**
  - API key obrigatória em todo endpoint, exceto os health checks; endpoint novo nasce fechado;
  - só o SHA-256 fica na configuração, comparado sem saída antecipada;
  - a chave nunca vai para log (o id dela vai, para correlação);
  - a API não sobe sem chave válida configurada.
- **Upload:** validado em camadas antes de qualquer custo: tamanho, assinatura, duplicado e limites de páginas, texto, compressão e estrutura do PDF. O parse roda num processo isolado e sem segredos no ambiente.
- **Segredos:** nada no repositório; Compose secrets em arquivo. Nenhum log contém pergunta, trecho, resposta, corpo de erro do provedor nem chave. Os testes procuram sentinelas nos logs capturados em nível Trace.
- **Prompt injection:** delimitação com nonce, neutralização dos dados, nome do arquivo fora do prompt, sem tools e saída validada.
- **Custo e abuso:** limites por chave (e por IP sem chave) e de concorrência, tamanho máximo da pergunta e do corpo, "não sei" sem LLM, teto de chunks por documento e de tokens de saída.
- **IP do cliente:** `X-Forwarded-For` só vale de proxies declarados. O atalho `ASPNETCORE_FORWARDEDHEADERS_ENABLED` é recusado no startup.
- **Container e banco:**
  - imagem chiseled não-root, rootfs read-only, sem capabilities, com limites de memória, CPU e PIDs;
  - porta só em `127.0.0.1` e Postgres sem porta no host;
  - a aplicação usa um role sem superuser.
- **Acesso a dados:** só EF Core / SQL parametrizado.
- **CI:**
  - build e testes, NuGetAudit como erro;
  - Trivy na imagem, gitleaks no histórico, CodeQL (`security-extended`) e dependency review;
  - Actions fixadas por SHA e Dependabot;
  - publicação no GHCR só depois do CI verde na `main`.

## Limitações conhecidas

- **Autorização grossa:** toda chave vê o corpus inteiro (não há multi-tenant), e uma chave `write` vazada pode apagar ou envenenar tudo.
- **Gestão de chaves:** não há expiração nem revogação a quente (revogar exige reiniciar).
- **TLS:** a chave trafega em claro sem TLS; fora de localhost, a API precisa ficar atrás de HTTPS. Em produção, o NGINX termina o TLS, com HSTS, e não loga o header `X-API-Key`.
- **Deploy manual e sem backup:** cada deploy é feito pelo operador na VPS (troca de digest), e o volume do Postgres não tem backup automático. O role da aplicação é dono do schema (migrações no startup), então tem DDL.
- **Prompt injection não é eliminável:** um documento malicioso pode enviesar respostas sobre ele mesmo. O texto da resposta deve ser exibido como texto puro, nunca como HTML.
- **Dados enviados ao provedor:** o texto dos PDFs e as perguntas vão para o provedor de IA.
- **Rate limit:** sem chave válida, o limite por IP é contornável com muitos IPs. Os limites vivem em memória, por instância.
- **Custo:** o custo nos logs é uma **estimativa** pelos preços da configuração.
- **PDFs:** escaneados (sem camada de texto) não são suportados (sem OCR); compressões além de Flate/ASCIIHex/ASCII85 são recusadas.
- **Azure OpenAI:** é suportado por configuração, mas o CI exercita só o contrato da OpenAI (via stubs).

## Estrutura

```text
src/RagApi.Api             HTTP: endpoints, validação, ProblemDetails, rate limit, health, DI
src/RagApi.Application     Domínio e casos de uso: ingestão, chunking, consulta, prompt, validação da resposta
src/RagApi.Infrastructure  EF Core + pgvector, PdfPig (worker isolado), clientes de IA com resiliência e logs de uso
tests/                     Unitários, integração (Testcontainers) e um worker de PDF falso para testes de falha
```

## Como este repositório foi construído

O desenvolvimento seguiu um protocolo de engenharia assistida por IA, em fatias pequenas, cada uma com uma task, um PR e as etapas:
- plano com critérios de aceite e threat model;
- revisão independente do plano;
- aprovação humana antes do código;
- testes por critério;
- code review e security review independentes;
- merge humano.

Os artefatos de cada fatia ficam em `.tasks/`, e o conhecimento durável, em `.memory-bank/`. O protocolo está descrito em [`docs/ai-protocol.md`](docs/ai-protocol.md).

---

## Licença

[MIT](LICENSE).

## English summary

**dotnet-rag-api** is a .NET 10 RAG API. Upload PDFs, then ask questions and get answers **with sources** (document, page, excerpt), or an explicit "I don't know" when the documents don't support an answer. A live demo runs at `https://rag.bneli.tech` with a fictional demo corpus; there is no public key, so the **Demonstração** section shows real production responses.

- **Stack:** ASP.NET Core Minimal APIs, Microsoft.Extensions.AI (OpenAI / Azure OpenAI), EF Core + PostgreSQL/pgvector (HNSW, cosine), PdfPig, xUnit v3 + Testcontainers, Docker Compose, GitHub Actions (build/test, CodeQL, Trivy, gitleaks, GHCR publish).
- **Ingestion:** PDFs are validated before any AI cost and parsed in an **isolated child process** with memory and time limits. The text is split into token-based chunks (500 tokens, 75 overlap) and embedded in batches, then stored in a single transaction.
- **Query:**
  - The API embeds the question and retrieves the top-5 chunks.
  - Below a similarity threshold it answers "I don't know" **without calling the chat model**.
  - Otherwise the chunks are wrapped in nonce-delimited, neutralized tags. The model must answer with a **strict JSON Schema** whose citations are an enum of the chunk labels actually sent, so it cannot cite anything else.
- **Security:**
  - threat model with invariants backed by negative tests;
  - API key authentication (`X-API-Key`) with `read`/`write` scopes, closed by default; only SHA-256 hashes in configuration, never logged;
  - no secrets in the repository (Compose file secrets);
  - no user, document or model content in logs;
  - per-key token-bucket rate limits (per IP without a valid key) plus global concurrency limits;
  - trusted-proxy-only `X-Forwarded-For`;
  - hardened non-root container.
- **Observability:** one structured (JSON) log event per AI call, with tokens, latency, estimated cost and outcome, correlated by request id.
- **Run it:** create the files in `./secrets/` as shown above, then `docker compose up -d --build`. Production: a VPS behind host NGINX (TLS + HSTS), image pinned by GHCR digest, loopback-only ports, manual pull-based deploy; see `docs/deploy.md`. Tests: `dotnet test --solution RagApi.slnx` (Docker required for integration tests).
- **Limitations:**
  - every key sees the whole corpus (no multi-tenancy), and revoking a key needs a restart;
  - TLS must be terminated in front of it (e.g. NGINX);
  - prompt injection can be reduced, not eliminated;
  - document text is sent to the AI provider;
  - the cost is an estimate;
  - no OCR for scanned PDFs.
- **Evaluation:** 100% retrieval, abstention and citation scores on a small (39 questions), fictional dataset. They catch regressions; they do not prove quality on a real corpus (see `docs/evaluation.md`).
- **License:** [MIT](LICENSE).
