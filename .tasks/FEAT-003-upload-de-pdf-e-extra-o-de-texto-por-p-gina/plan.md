# Plan — FEAT-003 Upload de PDF e extração de texto (fatia 2 do PROJ-000)

Status: **Replanejamento pendente de novo Plan Gate (2026-12-13).** O primeiro Plan Gate foi aprovado em 2026-12-13 por Bruno Saliba, com D8 (a) e D9 (a). A revisão de segurança mostrou que D9 (a) não fecha, e o humano escolheu voltar ao Planning para D9 (b): veja "Replanejamento: parse em processo isolado". Produto, arquitetura geral e threat model já aprovados em `PROJ-000-init/plan.md` (AC1, AC4, tabela de erros do upload, I1, I2, I7). Este plano detalha só a fatia 2.
Branch: `feature/FEAT-003-upload-extracao-pdf`, a partir de `main` (fatias 0 e 1 já mergeadas).

## Goal and acceptance criteria

Receber um PDF por HTTP, rejeitar tudo o que não for um PDF seguro e dentro dos limites **antes de qualquer custo de IA**, e extrair o texto por página. Chunking (fatia 3) e embeddings/gravação (fatia 4) ainda não existem.

1. `POST /documents` (multipart, exatamente 1 arquivo): PDF válido → **200** com `{ fileName, pageCount, characterCount }`, sem gravar nada. `characterCount` é contado depois da sanitização. É um contrato provisório (decisão D8): vira 201 com id e chunks na fatia 4.
2. Validação HTTP antes do parse:
   - corpo acima do limite → 413;
   - `Content-Type` que não é `multipart/form-data` → 415;
   - zero arquivos, mais de um arquivo ou arquivo vazio → 400;
   - form malformado ou acima dos limites do leitor multipart → 400 (estouro de tamanho → 413);
   - primeiros bytes diferentes de `%PDF-` → 415.
3. Validação do PDF:
   - malformado, cifrado (qualquer criptografia, mesmo com senha de usuário vazia) ou com páginas acima de `MaxPages` → 400;
   - o total de páginas é checado logo após o parse estrutural, **antes de ler o conteúdo das páginas**;
   - texto acima de `MaxExtractedChars` → 400, com a extração interrompida ao passar do limite;
   - nenhum texto extraível após a sanitização → 422.
4. Duplicado: o SHA-256 dos bytes é calculado e, se já existir documento com o mesmo hash, a resposta é 409 com o id existente (extensão `documentId` no ProblemDetails), **antes da extração**. Esta é a pré-checagem do AC4 do projeto; a corrida concorrente (23505) entra na fatia 4.
5. Texto por página, numerado a partir de 1, sanitizado:
   - removidos os caracteres de controle (categoria Unicode `Cc`, incluindo U+0000, que o Postgres recusa em `text`), exceto `\t`, `\n` e `\r`;
   - surrogates isolados viram U+FFFD (o Npgsql recusa UTF-16 inválido);
   - página só com espaços conta como vazia.
   Nome do arquivo:
   - recebe a mesma sanitização e, além disso, perde `\t`, `\n` e `\r` (evita log injection);
   - nome vazio após sanitizar → `documento.pdf`.
6. No máximo `MaxConcurrentUploads` uploads em processamento ao mesmo tempo; o excedente recebe 429 ProblemDetails imediatamente, sem fila.
7. Opções `Rag:Upload` (`MaxFileSizeMb` 10, `MaxPages` 100, `MaxExtractedChars` 2.000.000, `MaxConcurrentUploads` 2) são validadas no startup (fail fast): todas positivas e `MaxFileSizeMb ≤ 50`.
8. Erros em ProblemDetails com `title` fixo por motivo (ex.: "PDF cifrado não é suportado"). Nem conteúdo do documento nem mensagens de exceção do PdfPig aparecem na resposta ou nos logs (I7).

## Architecture

- **Application** (`Ingestion/`):
  - Porta `IPdfTextExtractor.Extract(ReadOnlyMemory<byte> pdf, PdfExtractionLimits limits)` → `ExtractedPdf(IReadOnlyList<ExtractedPage>)`, com `ExtractedPage(int PageNumber, string Text)`.
  - `PdfRejectedException(PdfRejectionReason)` com os motivos `Malformed`, `Encrypted`, `TooManyPages` e `TooMuchText`. A exceção não carrega mensagem nem inner exception do PdfPig.
  - `TextSanitizer` (estático e puro), para texto e para nome de arquivo.
  - `UploadOptions` com validação.
  - `DocumentIngestionService.PreviewAsync(fileName, bytes, ct)`: hash → `IDocumentRepository.FindIdBySha256Async` → 409 → extrair → sanitizar → 422 se vazio → resumo. Na fatia 4 o mesmo serviço ganha chunk, embeddings e gravação.
- **Infrastructure** (`Pdf/PdfPigTextExtractor`):
  - `PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = false })`. O modo estrito é a opção mais segura: o modo tolerante faz varredura de força bruta em PDFs quebrados, justamente o caminho caro com entrada maliciosa. Custo: rejeita alguns PDFs reais com defeitos leves.
  - Rejeita `IsEncrypted`. Checa `NumberOfPages` antes de acessar o conteúdo das páginas.
  - Extrai com `ContentOrderTextExtractor`, que respeita a ordem de leitura melhor que `page.Text`. Soma os caracteres e aborta ao passar de `MaxExtractedChars`.
  - Toda exceção do PdfPig vira `PdfRejectedException(Malformed)`, sem repassar a mensagem. `OutOfMemoryException` não é capturada.
  - As assinaturas da 0.1.16 são confirmadas na implementação. Se alguma não existir, ajuste equivalente registrado em "Desvios".
- **Api** (`Endpoints/DocumentsEndpoints.cs`):
  - O endpoint lê o form manualmente com `request.ReadFormAsync(formOptions, ct)` e opções explícitas. O ganho principal é controlar as exceções do leitor multipart e mapeá-las (abaixo). Também evita o binding de `IFormFile`, que exige antiforgery, desnecessário aqui: não há cookie nem sessão. O schema do OpenAPI é mantido com `.Accepts<IFormFile>("multipart/form-data")`.
  - Limites em camadas:
    - `RequestSizeLimit` no endpoint = `MaxFileSizeMb` + 64 KB de folga para o envelope multipart. O Kestrel aplica esse limite antes do buffer.
    - `FormOptions`:
      - `MultipartBodyLengthLimit` = `MaxFileSizeMb`;
      - `ValueCountLimit` = 16 (≥ 2, para que "dois arquivos" chegue à regra de 400);
      - `MultipartHeadersLengthLimit` padrão.
    - `file.Length` checado de novo.
  - Mapeamento das exceções do form:
    - `Microsoft.AspNetCore.Http.BadHttpRequestException` → o seu `StatusCode` (413 no estouro do Kestrel);
    - `InvalidDataException` do leitor multipart → 413 se o `Content-Length` passar do limite, senão 400.
    Sem esse mapeamento, as duas virariam 500.
  - Copia o arquivo para `byte[]` (no máximo 10 MB × 2 concorrentes) e checa os magic bytes.
  - O nome do arquivo vem só do `Content-Disposition`, é sanitizado e nunca é usado como caminho (I2).
  - O mapeamento `PdfRejectionReason` → ProblemDetails fica no endpoint, com textos fixos.
  - Concorrência:
    - `AddRateLimiter` com a política `ConcurrencyLimiter` "uploads" (`QueueLimit = 0`);
    - `RejectionStatusCode = 429` global e `OnRejected` escrevendo ProblemDetails;
    - o rate limit por IP fica para a fatia 6.
- **Config:** seção `Rag:Upload` em `appsettings.json` com os defaults da D6 do projeto.
- **Compose (se D9 (a)):** `mem_limit` na API. Com limite de memória no container, o GC do .NET passa a limitar o heap a ~75% desse valor.

## Threat model

- **Ativos:** disponibilidade da API (CPU/memória), texto dos PDFs (Confidential).
- **Entradas do atacante:** bytes do arquivo, nome do arquivo, cabeçalhos multipart, ritmo de envio do corpo, volume de requisições.
- **Invariantes desta fatia:**
  - **I1:** não-PDF (magic bytes), acima do tamanho ou de `MaxPages`, cifrado, malformado ou com texto acima do limite é rejeitado antes de qualquer etapa seguinte.
  - **I2:** o nome do arquivo nunca vira caminho; é só metadado, sanitizado e truncado.
  - **I7:** nenhum conteúdo de documento nem mensagem de exceção do parser em respostas ou logs.
  - **I12 (nova):** no máximo `MaxConcurrentUploads` uploads simultâneos; o excedente é rejeitado sem enfileirar.
- **Abuso → mitigação → evidência:**
  - Arquivo gigante ou multipart abusivo → três camadas de limite de tamanho, mais o mapeamento das exceções → testes 413 e 400.
  - Não-PDF disfarçado de `.pdf` → magic bytes → teste 415.
  - PDF patológico (muitas páginas, texto enorme, estrutura quebrada) → parse estrito, limite de páginas antes do conteúdo, orçamento de caracteres com aborto, concorrência 2 → testes 400 e 429.
  - PDF cifrado → rejeição com motivo próprio → teste do extrator que verifica `Encrypted`.
  - Vazamento de conteúdo → mensagens fixas, sem inner exception → teste com string sentinela e logger de captura.
  - NUL, controles, surrogates isolados, CR/LF no nome → sanitização → testes unitários.
- **Não mitigado nesta fatia, decisão D9:** bomba de descompressão.
  - O PdfPig decodifica o stream de conteúdo inteiro (`FlateDecode`) ao acessar a página, antes de existir texto. Por isso nem `MaxExtractedChars` nem o tamanho do arquivo limitam a memória: uns 10 MB comprimidos podem virar GBs.
  - O PdfPig não oferece limite de descompressão (a confirmar na implementação).
  - Recursão profunda em objetos aninhados pode causar `StackOverflowException`, que não pode ser capturada.
  - Nos dois casos, **o processo inteiro cai**, não só o endpoint de upload.
- **Segredos:** nenhum novo.
- **Risco residual e premissas:**
  - Bomba de descompressão e recursão profunda: veja D9.
  - O parse é síncrono e não cancelável (sem timeout real). Um PDF lento dentro dos limites ocupa 1 dos 2 slots.
  - O limiter cobre a requisição inteira, incluindo o recebimento do corpo. Dois clientes lentos (slowloris, mínimo padrão do Kestrel de 240 B/s) podem ocupar os 2 slots, mas só bloqueiam uploads.
  - PDF escaneado (só imagem) → 422, porque não há OCR.
  - O modo estrito rejeita alguns PDFs reais.
  - O contrato 200 é provisório até a fatia 4.
  - Sem rate limit por IP até a fatia 6.

## Decisões (aceitas pelo humano em 2026-12-13: D8 (a), D9 (a))

- **D8 — O que um upload válido devolve nesta fatia** (ainda não há chunks nem embeddings):
  - **(a) recomendada:** endpoint completo, com sucesso provisório `200 { fileName, pageCount, characterCount }`, sem gravar nada.
    - A favor: toda a validação HTTP e de PDF já fica testada ponta a ponta agora, e a fatia 4, que já é a maior, fica menor.
    - Custos: um contrato provisório, documentado; na fatia 4, os testes de sucesso mudam de 200 para 201; o 409 só é testável semeando o banco pelo repositório.
  - **(b):** só componentes (extrator, sanitizador, opções) com testes unitários e de integração do extrator; o endpoint e os testes 413/415/429 passam para a fatia 4. Sem contrato provisório, mas a fatia 4 cresce.
- **D9 — Bomba de descompressão:**
  - **(a) recomendada:** `mem_limit: 1g` na API do compose (com `docker-compose.yml` entrando no write scope) e risco residual registrado honestamente.
    - Com o limite, o heap do .NET fica em ~750 MB. O caso mais provável vira `OutOfMemoryException` gerenciada na requisição (500, processo vivo); no pior caso, o container é morto e reiniciado por `restart: unless-stopped`.
    - O host não é afetado. Teste com PDF-bomba real fica fora; a defesa é verificada só por revisão.
  - **(b):** isolar o parse num processo separado, com limite de memória e timeout próprios. Resolve de verdade, mas é bem mais complexo. Fica como evolução documentada no README.
  - **(c):** só registrar o risco, sem `mem_limit`. Não recomendada: um único upload pode consumir toda a memória do host.

## Repository write scope

`src/**`, `tests/**`, `Directory.Packages.props`, `docker-compose.yml` (só se D9 (a)), `.memory-bank/**`, `.tasks/FEAT-003-upload-de-pdf-e-extra-o-de-texto-por-p-gina/**`.

## Ordered tasks and tests

1. `PdfPig` no CPM. `Application/Ingestion`: porta, exceção, `TextSanitizer`, `UploadOptions`. Testes unitários do sanitizador (`Theory`):
   - `\0` e controles removidos; `\t\n\r` mantidos no texto;
   - surrogate isolado → U+FFFD;
   - página só com espaços conta como vazia;
   - nome com CR/LF, nome só com espaços → `documento.pdf`.
2. `Infrastructure/Pdf/PdfPigTextExtractor` + DI. Teste de integração do extrator, que verifica o motivo:
   - fixture cifrado → `Encrypted`. O fixture é gerado uma vez com ferramenta padrão (`qpdf --encrypt "" "" 128`, ou o `PdfDocumentBuilder` + criptografia, se o PdfPig suportar) e guardado em base64 no código do teste;
   - bytes quebrados → `Malformed`.
3. `DocumentIngestionService.PreviewAsync` + `DocumentsEndpoints` + rate limiter + `appsettings.json` (+ `mem_limit` se D9 (a)).
4. Testes de integração do endpoint (`WebApplicationFactory` + Postgres da coleção `api`). Os PDFs são gerados em código com o `PdfDocumentBuilder`.
   - Aceitação:
     - válido → 200 com páginas e caracteres, e `FindIdBySha256Async(hash)` continua `null` (AC1);
     - duplicado semeado pelo repositório → 409 com `documentId` (AC4);
     - página sem texto → 422 (AC3).
   - Negativos de I1 (um `Theory` onde der):
     - 413: `MaxFileSizeMb=1` via `UseSetting` e corpo de ~1,2 MB;
     - 415 por `Content-Type` e 415 por magic bytes;
     - 400 por dois arquivos ou arquivo vazio;
     - 400 malformado;
     - 400 páginas (`MaxPages=2`) e 400 texto (`MaxExtractedChars` baixo).
     - Limitação: o TestServer provavelmente não aplica o `RequestSizeLimit` (sem `IHttpMaxRequestBodySizeFeature`). O teste 413 exercita a camada multipart; a camada do Kestrel fica coberta por revisão e pelo smoke do compose (`curl` com arquivo de 11 MB → 413).
   - I12: extrator falso bloqueado em semáforo via `ConfigureTestServices` → terceira requisição concorrente recebe 429 com ProblemDetails.
   - I7: PDF malformado e PDF válido com string sentinela → sentinela ausente do corpo da resposta e do logger de captura.
5. Memory Bank (`system/architecture.md`), review (código + segurança por subagentes), checkpoint, PR.

## Dependency / supply-chain changes

- `PdfPig` 0.1.16 (Apache-2.0; sem dependências transitivas em net8+; publicado em 2026-08-22; ~51 mi downloads). Verificado na API do nuget.org: o id antigo `UglyToad.PdfPig` só tem versões antigas. Entra na Infrastructure e, nos testes de integração, para gerar PDFs.
- Versão fixada no CPM, com lock files e NuGetAudit.
- Nenhuma outra dependência: o rate limiter faz parte do ASP.NET Core.

## Artifact review

Revisor independente (subagente, contexto novo), antes do Plan Gate: CHANGES_REQUESTED (1 High, 4 Medium, 3 Low), todos incorporados:
- **High:** a bomba de descompressão não era mitigada pelo orçamento de caracteres → risco reescrito e D9.
- **Medium:** mapeamento de `BadHttpRequestException`/`InvalidDataException` e `ValueCountLimit` ≥ 2; teste 413 com limite baixo e a limitação do TestServer registrada; teste de cifrado verificando o motivo, com fixture gerado por ferramenta; surrogates isolados e sanitização do nome do arquivo.
- **Low:** slowloris no risco residual e `OnRejected` com ProblemDetails; texto do AC3 sobre `NumberOfPages`, `characterCount` após a sanitização e "nada gravado" por hash; custos da D8 e `.Accepts<IFormFile>`.

## Desvios na implementação

- **Orçamento de descompressão (reforça a D9; refeito após a revisão de segurança):**
  - A 0.1.16 expõe `ParsingOptions.FilterProvider`, e o `BoundedFilterProvider` (uma instância por `Extract`) usa esse hook para impor um orçamento de **32 MB decodificados por documento**. O orçamento soma todos os streams, inclusive o mesmo stream referenciado várias vezes, porque o PdfPig não faz cache.
  - Flate tem o tamanho medido em streaming antes de o PdfPig decodificar o stream; ASCIIHex e ASCII85 são contados depois de decodificados. Qualquer outro filtro (LZW, RunLength, filtros de imagem) é recusado ao decodificar, com o motivo `UnsupportedEncoding` → 400.
  - Estouro do orçamento → `DecompressionLimit` → 400.
  - A primeira versão, com 64 MB por stream, era contornável por repetição e por LZW (achado High da revisão).
  - Evidência: `PdfPigTextExtractorTests` (bomba, stream repetido, LZW).
- **Varredura estrutural (`PdfStructureGuard`), achado High da re-revisão de segurança, opção A escolhida pelo humano:**
  - Problema: streams sem filtro não passam pelo provider; `/Contents` cru repetido e Form XObjects aninhados geravam trabalho praticamente ilimitado a partir de poucos KB de arquivo.
  - Antes de qualquer `GetPage`, a varredura percorre a árvore de páginas e estima os bytes de conteúdo processados, no mesmo teto de 32 MB:
    - cada referência de `/Contents` conta, inclusive repetidas;
    - cada `/Nome Do` custa o form apontado, calculado recursivamente;
    - forms com mais de 3 níveis de aninhamento ou com ciclo são recusados → `DecompressionLimit`.
  - Estimativa por excesso, com falsos positivos possíveis: um "Do" dentro de string também conta, e um form repetido é cobrado a cada uso (ex.: papel timbrado em 100 páginas).
  - Evidência: `PdfPigTextExtractorTests` (stream cru repetido, fan-out 10×10×10, profundidade, ciclo, PDF com imagens).
- **Timeout de 60 s no `POST /documents`** (`WithRequestTimeout`; 504 ao estourar): contra slowloris segurando os slots de upload.
- **Nome do arquivo:** truncado em 255 caracteres sem partir surrogates, e sem as categorias Cc/Cf/Zl/Zp (RLO, zero-width, separadores de linha).
- **429 robusto:** `TryWriteAsync`, com fallback para JSON quando o `Accept` do cliente não casa; `/tmp` em tmpfs limitado a 64 MB.
- **Aceitos sem mudança:**
  - Upload chunked acima do limite recebe 400 em vez de 413.
  - O teste do sentinela só pega vazamento se algo logar o conteúdo.
  - O limite de caracteres é checado entre páginas, não dentro de uma página.
  - O timeout de 60 s exige ~170 KB/s para um arquivo de 10 MB: clientes muito lentos recebem 504.
- **Risco residual aceito pelo humano (opção 1, 2026-12-13), substituído pelo replanejamento D9 (b) abaixo:**
  - O parse continua no processo da API (D9 a).
  - Até 10 MB de conteúdo sem compressão numa página viram milhões de objetos `Letter` (estimativa: passa de 1 GB, não medido). Recursão profunda (StackOverflow) e o parse síncrono, que não pode ser cancelado, também continuam derrubando ou prendendo o processo.
  - Última camada: `mem_limit: 1g` + `restart: unless-stopped`.
  - O isolamento do parse em processo separado fica para uma fatia de hardening.
- **Fixtures:** PDF cifrado e mini bomba gerados com pypdf 5.1 (não qpdf) e guardados em base64 em `TestPdfs.cs`.
- **Surrogates isolados no xUnit:** os casos de surrogate isolado foram para um `Fact` que monta as strings em código, porque o xUnit corrompe esses valores ao serializar `InlineData`.
- **Smoke do compose:** 11 MB → 413 pelo Kestrel; PDF real → 200; página em branco → 422; `.txt` → 415; `mem_limit` 1 GiB aplicado.

## Replanejamento: parse em processo isolado (D9 b)

**Motivo.** Três rodadas de revisão de segurança mostraram que defesas dentro do processo da API não fecham a negação de serviço por PDF. O orçamento de descompressão e a varredura estrutural (`PdfStructureGuard`) fecharam cada vetor apontado, mas a cada rodada surgiu outra diferença entre a estimativa e o que o PdfPig executa (contagem de `Do`, profundidade no memo, CharProcs Type3). Recursão profunda (StackOverflow, que não pode ser capturado) e o parse síncrono, que não pode ser cancelado, continuam derrubando ou prendendo a API. O humano escolheu D9 (b) em 2026-12-13.

**O que muda (o resto do plano segue valendo):**

- **Worker:** a extração roda num processo filho, um por upload. A API fica só com HTTP, hash, 409, sanitização e mapeamento de erros.
- **Porta assíncrona:** `IPdfTextExtractor.ExtractAsync(pdf, limits, ct)`. Implementações:
  - `PdfPigTextExtractor`, a de hoje, com orçamento e varredura, usada dentro do worker;
  - `ProcessPdfTextExtractor`, que lança o worker e é a registrada na API.
- **Lançamento (D10 a):**
  - Comando: `<dotnet> exec --runtimeconfig <BaseDir>/RagApi.Api.runtimeconfig.json --depsfile <BaseDir>/RagApi.Api.deps.json <BaseDir>/RagApi.Api.dll --pdf-worker <limites>`, com caminhos absolutos de `AppContext.BaseDirectory`.
  - O muxer é achado por `RuntimeEnvironment.GetRuntimeDirectory()` (3 níveis acima + `dotnet[.exe]`). `DOTNET_HOST_PATH` fica de reserva, e `Rag:Upload:WorkerDotnetPath` é um override. Funciona no MTP, onde o processo é o apphost do teste, no IDE e no container.
  - `UseShellExecute = false`; diretório de trabalho = `BaseDir`.
  - No topo do `Program.cs`, antes do host: `if (args is ["--pdf-worker", ..]) return PdfWorker.Run(...)`.
- **Probe no startup:** a API lança `--pdf-worker --probe` uma vez e não sobe se ele falhar. Muxer ausente, runtimeconfig ou deps ausentes e ICU viram erro de deploy, e não 400 para o cliente. O startup também valida que os 3 arquivos existem.
- **Globalização:** `<InvariantGlobalization>true</InvariantGlobalization>` no `RagApi.Api.csproj`. A imagem chiseled não tem ICU e hoje depende de uma variável de ambiente da imagem, que o filho não herdaria.
- **Ambiente do filho:** o ambiente herdado é apagado. A allowlist é fixa:
  - `DOTNET_GCHeapHardLimit` em **hexadecimal** (`0x...`, formatado com `:X`; o runtime lê hex, e decimal viraria ~10 GB sem erro);
  - `DOTNET_gcServer=0`;
  - `DOTNET_EnableDiagnostics=0`;
  - no Windows de dev, `SystemRoot` e `windir`.
  
  Nada de connection string ou segredo.
- **Protocolo:**
  - **stdin:** o PDF. O filho lê no máximo `MaxFileSizeBytes + 1` e rejeita acima disso, sem confiar no pai.
  - **stdout:** JSON com discriminador, `{"kind":"pages",...}` ou `{"kind":"rejected","reason":...}`, escrito em UTF-8 com `UnsafeRelaxedJsonEscaping` e com flush antes de sair.
  - **stderr:** drenado com `CopyToAsync(Stream.Null)` sobre o stream cru, nunca logado (I7).
  - As três operações rodam em paralelo, para evitar deadlock de pipe.
  - Exit code 0 exige `pages`; exit code 3 exige `rejected`. Qualquer incoerência → `ProcessingLimit`.
- **O pai trata a saída do filho como não confiável:**
  - teto de bytes lidos: `MaxExtractedChars × 6 + MaxPages × 64 + 64 KB`; acima → mata o filho;
  - revalida páginas ≤ `MaxPages`, numeração 1..n e total ≤ `MaxExtractedChars`;
  - o motivo precisa estar numa allowlist que exclui `ProcessingLimit`.
- **Limites do filho** (`Rag:Upload`, validados no startup):
  - `ParseTimeoutSeconds` = 20, contados a partir de `Process.Start` e cobrindo também a escrita no stdin;
  - `WorkerHeapLimitMb` = 192.
- **Encerramento:** no timeout, no cancelamento da requisição ou em erro de pipe (`IOException`/EPIPE ao escrever num filho morto → `ProcessingLimit`, nunca 500):
  - `Kill(entireProcessTree: true)`, tolerando `InvalidOperationException` se o filho já saiu;
  - depois, no `finally`, `WaitForExitAsync` com prazo curto, antes de soltar o slot do limiter. Isso colhe o processo e garante que a memória dele já voltou.
  - Watchdog no filho: `Environment.FailFast` em timeout + 5 s, para não sobrar órfão se o pai morrer (dev fora do container).
  - O filho escreve `1000` em `/proc/self/oom_score_adj` (Linux), para que um OOM do cgroup mate o filho e não a API.
- **Observabilidade:** exit code e sinal do filho logados em Warning, sem stderr e sem conteúdo.
- **Compose:**
  - `mem_limit: 1g` continua;
  - `DOTNET_GCHeapHardLimit=0x14000000` (320 MB) na API;
  - `cpus: "2"`;
  - `init: true`, para colher órfãos.
  
  Conta de memória: API 320 + 2 filhos × (192 de heap + ~60 de runtime e nativo) + tmpfs 64 ≈ 890 MB. O limite de heap cobre só o GC; stacks, JIT e memória nativa ficam fora, mas cabem na folga.
- **Camadas mantidas:** o orçamento de descompressão e o `PdfStructureGuard` continuam dentro do worker, como primeira camada barata com motivos específicos. As falhas de paridade conhecidas deixam de derrubar a API: viram timeout ou limite do filho.

**Decisão D10: como empacotar o worker.**
- **(a) recomendada: o mesmo binário da API, no modo `--pdf-worker`, lançado como descrito acima.**
  - É o padrão "mesmo executável, papel diferente", como os processos de renderização dos navegadores.
  - Não muda o Dockerfile nem a solução: só `src/**` e `docker-compose.yml`, que já estão no scope.
- **(b): um projeto console separado `RagApi.PdfWorker`.**
  - A favor: a API deixa de referenciar o PdfPig, um isolamento de dependência mais limpo.
  - Custo: o Dockerfile passa a publicar dois apps, e `Dockerfile` e `RagApi.slnx` entram no scope. O scope está congelado pelo Plan Gate anterior, e agente não mexe em metadados de aprovação, então você precisaria resetar o gate.

**Threat model, adições:**
- **I13 (nova):** o parse do PDF nunca roda no processo da API. O filho:
  - tem tempo de parede, heap e CPU limitados (Workstation GC, `cpus` no container);
  - não recebe nenhuma variável do pai fora da allowlist;
  - tem stdin e stdout limitados e stderr descartado;
  - é morto e colhido ao fim do timeout ou quando a requisição é cancelada.

  Um filho que trava, quebra, estoura ou devolve saída inválida resulta em 400 `ProcessingLimit`, e a API continua respondendo.
- **I14 (nova):** a saída do filho é não confiável. O pai revalida forma, limites e motivo antes de usá-la.
- **Risco residual novo:**
  - O filho roda com o mesmo uid e no mesmo container (rootfs só leitura, sem capabilities). Um RCE no PdfPig, improvável em código gerenciado, poderia ler `/run/secrets` e, como o filho também tem rede até `db:5432`, acessar o banco. A mitigação real seria um sandbox ou um container separado sem rede, fora do escopo da fatia.
  - Um atacante consegue segurar os 2 slots por 20 s em ciclo, até o rate limit por IP chegar na fatia 6.
- **Risco aceito antes e agora contido:** a amplificação de letras e a recursão profunda continuam possíveis, mas derrubam só o filho.

**Write scope:** sem mudança com D10 (a). O worker falso de teste fica em `tests/RagApi.FakePdfWorker/`, referenciado pelo projeto de integração (`ReferenceOutputAssembly=false`), sem entrar na solução. Com D10 (b), mais `Dockerfile` e `RagApi.slnx`.

**Tarefas e testes adicionais:**
1. Porta assíncrona, `ProcessPdfTextExtractor`, entry point `--pdf-worker` (com `--probe`), opções novas validadas, motivo novo `ProcessingLimit`, `InvariantGlobalization`.
2. Unitários:
   - builder do `ProcessStartInfo`: uma variável sentinela no pai não chega ao filho, a allowlist é exata e o heap sai em hex (`192` → `0xC000000`);
   - validação da saída: tamanho acima do teto, JSON inválido, exit code 0 sem páginas, exit code 3 com motivo fora da allowlist, páginas fora de ordem ou acima dos limites → `ProcessingLimit`.
3. Integração com o worker falso, determinística, apontando para `tests/RagApi.FakePdfWorker` via o override do comando. Casos: crash, hang, stdout acima do teto, stderr sem `\n` e de vários MB, exit 0 com lixo, exit 3 com motivo forjado. Cada caso verifica:
   - 400 `ProcessingLimit`;
   - o PID do filho não existe mais;
   - `/health/live` responde 200.
   
   Mais dois casos:
   - cancelamento da requisição mata o filho;
   - o limite de heap é efetivo: o filho falso aloca além do limite e morre.
4. Integração com o worker real:
   - aceitação, I1, I7 (sentinela) e I12 (429) continuam valendo;
   - um teste de smoke com PDF real de auto-chamada via comentário. Antes, ele verifica que esse PDF passa no `PdfStructureGuard`; se o PdfPig ou a varredura mudarem, o teste falha avisando, em vez de perder o sentido.
5. Smoke do compose:
   - o probe passa;
   - PDF válido → 200;
   - o PDF de auto-chamada → 400;
   - `RestartCount` = 0.
6. Revisões de código e de segurança (re-checagem dos achados anteriores mais I13/I14), `review.md`, Memory Bank, checkpoint, PR.

**Artifact review do replanejamento:** um revisor novo (subagente) devolveu CHANGES_REQUESTED (3 High, 6 Medium, 4 Low), todos incorporados acima:
- **High:** ICU e `InvariantGlobalization`; heap em hex; resolução do muxer e do `dotnet exec` no MTP.
- **Medium:**
  - stderr drenado sem buffer de linhas e EPIPE tratado;
  - teto da saída e I14;
  - reap antes de soltar o slot;
  - conta de memória (heap da API, tmpfs, `oom_score_adj`);
  - CPU (`gcServer=0`, `cpus`);
  - testes determinísticos com worker falso;
  - probe no startup.
- **Low:** discriminador no JSON; watchdog e `init: true`; o filho limita o stdin; rede até o banco no risco residual.

## Desvios na implementação do replanejamento

- **Prioridade e OOM aplicados pelo pai:** logo após o start, enquanto o filho espera o stdin, o pai faz duas coisas: `PriorityClass = BelowNormal` (nice 10 no thread principal, onde roda o parse) e escreve `1000` em `/proc/<pid>/oom_score_adj`. Uma falha vira Warning no log. O filho também tenta escrever o `oom_score_adj`. No smoke, nenhum Warning apareceu com `cap_drop: ALL`, e o teste de cancelamento confere `oom_score_adj == 1000` no Linux (CI).
- **Conta de memória refeita (revisão de segurança):**
  - heap da API em `0x10000000` (256 MB);
  - `256 + 192` (runtime, nativo e tmpfs) `+ 2 × (192 + 64)` = 960 MB, dentro de 1 GiB;
  - no startup, junto com o probe, a API não sobe se `heap da API + 192 MB + uploads × (heap do worker + 64 MB)` passar do `memory.max` do cgroup. Sem cgroup com limite (dev), a checagem é pulada.
- **`pids_limit: 256` no compose**, contra fork bomb depois de um RCE no worker.
- **Start do processo dentro do try:** `Win32Exception`/`IOException` no fork viram `ProcessingLimit` (falha `Start`), não 500. O probe continua derrubando o startup.
- **Limpeza que não lança:** depois de decidido o resultado, `Kill` (inclusive `AggregateException`) e os pipes engolem qualquer exceção, para não pular o reap.
- **Zero páginas:** o worker devolve `Malformed`, e o pai recusa `pages: []` como `ProcessingLimit`. Assim o worker não escolhe o 422, que é decidido só pela API.
- **Testes:**
  - O worker falso é um `ProjectReference` comum, não `ReferenceOutputAssembly=false`: é o jeito simples de a dll e o runtimeconfig dele irem para a pasta bin dos testes.
  - Os testes do protocolo, do ambiente e da conta de memória ficam no projeto de integração, porque usam `InternalsVisibleTo` da Infrastructure e o gerador de PDFs. Não sobem container.
  - O worker falso escreve o PID de forma atômica e só fora do probe (achado High da revisão de código: o teste de cancelamento lia o PID do probe).
  - O teste com o worker real aceita qualquer `PDF worker failed:` (estouro de pilha ou timeout num runner lento).
- **Contenção de StackOverflow demonstrada:** com uma cadeia de 20.000 forms com comentário, que passa pela varredura, o filho morre (exit 134 no container, `0xC00000FD` no Windows) e a API responde 400 e segue viva. A auto-chamada direta é detectada pelo PdfPig (`Malformed`).
- **Risco residual (revisão de segurança):**
  - Um RCE no worker equivale a comprometer a API: mesmo uid, então pode dar `kill` no pai, ler `/proc/<ppid>/environ` e, com `ptrace_scope=0` no host, a memória da API.
  - A cota de CPU é do container inteiro: o nice só dá preferência à API.
  - Se o reap passar de 5 s (filho em estado D), o slot é liberado antes de a memória voltar.
  - O teto de heap da API está só no compose: outros alvos de deploy precisam de `DOTNET_GCHeapHardLimit`, mas a checagem do startup recusa subir num container com limite de memória se a conta não fechar.

