# Plan — FEAT-004 Chunker por tokens com sobreposição (fatia 3 do PROJ-000)

Status: **aguardando Plan Gate.** O produto, a arquitetura geral e o threat model já foram aprovados em `PROJ-000-init/plan.md` (AC2, `Rag:Chunking`, D6: 500/75). Este plano detalha só a fatia 3.
Branch: `feature/FEAT-004-chunker-por-tokens`, a partir de `main` (fatias 0 a 2 já mergeadas).

## Goal and acceptance criteria

Transformar o texto sanitizado de cada página em chunks de tamanho controlado em tokens, a unidade que o modelo de embedding cobra e limita. A sobreposição entre chunks vizinhos evita que uma frase cortada na fronteira suma da busca. Nesta fatia o chunker é só um componente: a fatia 4 o liga à ingestão, aos embeddings e à gravação.

- **AC-C1:**
  - Cada chunk vem de uma janela de no máximo `ChunkTokens` tokens. O `TokenCount` (recontagem real) fica ≤ `ChunkTokens + 6`: quando um caractere vira vários tokens de byte, a janela pode começar ou terminar no meio dele, e o recorte pega o caractere inteiro (até 3 bytes extras em cada borda; medido na code review).
  - Dois chunks vizinhos da mesma página compartilham os `OverlapTokens` tokens da janela; em caracteres, um caractere inteiro pode se repetir.
  - Um chunk nunca atravessa páginas.
- **AC-C2:** cada chunk guarda a página (1..n), o índice sequencial no documento (0..m-1, sem lacunas), o conteúdo e o `TokenCount`, que é a recontagem real do conteúdo.
- **AC-C3:** uma página vazia ou só com espaços não gera chunk. Uma página menor que `ChunkTokens` gera exatamente 1 chunk. **Uma janela cujo conteúdo é só espaço em branco é descartada**, e o `ChunkIndex` continua contínuo; sem isso, `Chunk.Create` recusaria o chunk e a fatia 4 pagaria embedding de lixo. Documento sem nenhum chunk → lista vazia (o 422 é da fatia 4).
- **AC-C4:** `Rag:Chunking` é validado no startup: `100 ≤ ChunkTokens ≤ 8000` e `0 ≤ OverlapTokens ≤ ChunkTokens / 2`. Configuração inválida impede a API de subir.
  - O piso de 100 vem da security review: com `ChunkTokens` = 1, 5 milhões de caracteres CJK viram ~11,7 milhões de chunks (871 MB vivos), o que derruba a API por OOM.
  - Com overlap = chunk − 1, o passo seria 1 token e o custo viraria tokens × `ChunkTokens`: medido, 8000/7999 não terminou em 300 s.
  - O teto de 8000 deixa margem até o limite de 8191 do modelo de embedding, porque a recontagem de um trecho pode passar alguns tokens da janela (medido: 501 para janela de 500).
- **AC-C5 (I15):** o chunking custa tempo e memória lineares no tamanho do texto, inclusive com texto patológico. Vale para o maior texto do padrão (`MaxExtractedChars` = 2.000.000), seja uma palavra única, CJK, emoji ou espaços. Ele é cancelável: recebe um `CancellationToken` e o checa a cada segmento, respeitando o timeout de 60 s e o cliente que aborta.
- **AC-C6:** `UploadOptions.MaxExtractedChars` passa a ter teto de 5.000.000 (hoje, 50.000.000). Assim o pior caso de chunking fica em ~4 s (linear: ~1,5 s por 2 milhões de caracteres).

## Architecture

- **Application** (`Ingestion/`):
  - `ChunkingOptions` (`Rag:Chunking`, DataAnnotations mais `IValidatableObject` para a regra overlap < chunk);
  - `TextChunk(int PageNumber, int ChunkIndex, string Content, int TokenCount)`;
  - `TokenChunker`, com o método `Chunk(IReadOnlyList<ExtractedPage> pages, CancellationToken ct)`. Recebe o texto já sanitizado e devolve a lista de chunks.
- **Algoritmo, por página:**
  1. Quebra o texto em segmentos de até 4096 caracteres. O corte é feito no último espaço, `\n`, `\r` ou `\t` do segmento; sem nenhum, é um corte duro. Nunca separa um par surrogate. Checa o `CancellationToken` a cada segmento.
  2. Tokeniza cada segmento com `EncodeToTokens`, que dá os offsets de cada token.
  3. Junta os tokens numa janela deslizante, guardando só os offsets.
  4. A cada `ChunkTokens` tokens, emite o trecho do texto original entre o início do primeiro e o fim do último token da janela (os offsets são monotônicos). Depois avança `ChunkTokens − OverlapTokens` tokens.
  5. Fim da página: emite o resto se ele tiver mais tokens que `OverlapTokens` (quando a página já emitiu algum chunk) ou mais de 0 (quando ainda não emitiu). Página sem tokens não emite nada.
  6. Uma janela só de espaço em branco não vira chunk (AC-C3).
- **Por que segmentar** (medido com `Microsoft.ML.Tokenizers` 3.0.0, `cl100k_base`):
  - Tokenizar a página inteira de uma vez é linear: 2 milhões de caracteres levam ~1,2 s. Mas `EncodeToTokens` sobre o texto todo cria uma string por token, cerca de 4 milhões de objetos no caso CJK, o que pesa no heap de 256 MB da API.
  - Janelar com `GetIndexByTokenCount` sobre o resto do texto, a cada passo, é quadrático: passou de 10 minutos e foi abortado.
  - Por segmentos, os casos patológicos de 2 milhões de caracteres ficaram entre 0,3 e 0,8 s sem a recontagem, e até 1,56 s com ela (espaços), sem bordas partindo surrogates. A alocação transitória total chegou a ~490 MB no caso CJK, toda em gen0; é volume alocado, não pico.
  - Custo: a tokenização nas fronteiras de segmento pode diferir um pouco da do texto inteiro. É irrelevante para a busca.
- **Conteúdo pelos offsets, não por `Decode`:** um token pode ser só parte dos bytes de um caractere (CJK, emoji). Decodificar uma janela que começa no meio de um caractere gera U+FFFD; os offsets sempre caem em caracteres inteiros.
- **DI:** `TokenChunker` singleton, com o `Tokenizer` de `TiktokenTokenizer.CreateForEncoding("cl100k_base")`, registrado pela API.

**Decisão D11: qual tokenizer.**
- **(a) recomendada:** `cl100k_base` fixo, o encoding dos modelos `text-embedding-3-*` (o `EmbeddingSpec` usa 1536 dimensões, o padrão do `text-embedding-3-small`). Se o modelo mudar, o tokenizer muda junto, numa fatia própria.
- **(b):** escolher o tokenizer pelo nome do modelo configurado (`CreateForModel`). É mais flexível, mas acopla esta fatia à configuração de IA, que só chega na fatia 4.

## Threat model

- **Ativos:** disponibilidade da API (CPU e memória do processo da API, onde o chunking roda).
- **Entradas do atacante:** o texto extraído do PDF, já limitado pela fatia 2 (`MaxExtractedChars`, revalidado pelo pai, I14) e sanitizado. Também `Rag:Chunking`, que é configuração do operador.
- **Invariantes:**
  - **I15 (nova):** o chunking tem custo linear no tamanho do texto e alocação transitória limitada por segmento, sem caminho quadrático e sem um objeto por token do documento inteiro.
  - **I16 (nova):** chunks nunca partem um par surrogate e nunca contêm texto fora da página de origem.
- **Abuso → mitigação → evidência:**
  - Página de 2 milhões de caracteres sem espaço, CJK, emoji ou só espaços → segmentação mais janela por offsets → duas evidências:
    - um `Theory` de I15 com os 4 casos de 2 milhões de caracteres, cada um abaixo de um teto de 20 s (margem para o paralelismo do xUnit no CI; medido localmente: até 1,6 s);
    - um decorator de `Tokenizer` no teste que confirma que nenhuma chamada de `EncodeToTokens` recebe mais de 4096 caracteres. É a parte de memória do I15: nenhum objeto por token do documento inteiro.
  - Configuração cara (overlap perto do tamanho do chunk) → `OverlapTokens ≤ ChunkTokens / 2` → teste AC-C4.
  - Configuração que estoura o limite do modelo → validação no startup → teste AC-C4.
  - Chunk com surrogate partido → offsets em caracteres inteiros → teste de I16 com emoji e CJK nas fronteiras.
- **Segredos:** nenhum.
- **Risco residual e premissas:**
  - O chunking roda síncrono no processo da API. Medido pela security review no teto de 5 milhões de caracteres: até ~4,8 s de CPU por upload (CJK, 500/75) e ~5,7 s com overlap 250. São no máximo 2 em paralelo (limite de uploads), dentro do timeout de 60 s, com heap vivo ≤ 46 MB. O teste de I15 usa 2 milhões de caracteres (até ~1,9 s) para manter o CI rápido; o custo é linear até o teto.
  - **Custo de embeddings (critério obrigatório da fatia 4, registrado também no Memory Bank):** texto CJK de 2 milhões de caracteres gera cerca de 9.400 chunks de 500 tokens, ~4,7 milhões de tokens por documento. A fatia 4 precisa de um teto de chunks ou de tokens por documento, checado antes de chamar o provedor.

## Repository write scope

`src/**`, `tests/**` (os lock files dos projetos que herdam o pacote mudam), `Directory.Packages.props`, `.memory-bank/**`, `.tasks/FEAT-004-chunker-por-tokens-com-sobreposi-o-fatia-3-do-proj-000/**`.

## Ordered tasks and tests

1. `Microsoft.ML.Tokenizers` e `Microsoft.ML.Tokenizers.Data.Cl100kBase` 3.0.0 no CPM, referenciados pela Application.
2. `ChunkingOptions`, `TextChunk` e `TokenChunker` na Application. Seção `Rag:Chunking` em `appsettings.json` (500/75). Registro com `ValidateOnStart` na API.
3. Testes unitários (`tests/RagApi.UnitTests/Ingestion/`), um por critério, mais os negativos das invariantes:
   - **AC-C1:** texto de várias páginas → `TokenCount ≤ ChunkTokens + 6`; o fim de um chunk reaparece no início do seguinte (sobreposição); nenhum conteúdo atravessa páginas.
   - **AC-C2:** páginas 1..n e índices 0..m-1 contínuos; `TokenCount` = `CountTokens(Content)`.
   - **AC-C3:** `Theory` com página vazia, só espaços e uma frase curta → 0, 0 e 1 chunk; `"a" + 20.000 espaços + "b"` → nenhum chunk só de espaço em branco, índices contínuos.
   - **AC-C4:** `Theory` de validação com overlap = chunk, 8000/7999, 500/251, chunk = 0, chunk = 8001 e overlap negativo → inválido; 500/75 e 8000/4000 → válido.
   - **AC-C5:** token já cancelado → `OperationCanceledException`.
   - **AC-C6:** `UploadOptions` com `MaxExtractedChars` = 5.000.001 → inválido.
   - **I15:** `Theory` com 4 textos patológicos de 2.000.000 caracteres → termina abaixo de 20 s e cobre o texto inteiro (o último chunk termina no fim do texto não vazio). O decorator confirma que nenhuma chamada passa de 4096 caracteres.
   - **I16:** emoji e CJK repetidos, com janela pequena → nenhum chunk começa com low surrogate nem termina com high surrogate.
4. Memory Bank (`system/architecture.md`), incluindo o teto de chunks/tokens por documento como critério pendente da fatia 4. Revisões de código e de segurança por subagentes, `review.md`, checkpoint, PR.

## Dependency / supply-chain changes

- `Microsoft.ML.Tokenizers` 3.0.0 e `Microsoft.ML.Tokenizers.Data.Cl100kBase` 3.0.0:
  - Microsoft (dotnet/machinelearning), MIT;
  - sem dependências transitivas em net8+;
  - estável publicada em 2026-11-11;
  - já prevista no PROJ-000.
- Versões fixadas no CPM, com lock files e NuGetAudit.
- O pacote de dados embute o vocabulário `cl100k_base`, sem download em runtime.

## Artifact review

Revisor independente (subagente, contexto novo, com sonda própria do algoritmo): CHANGES_REQUESTED (1 High, 3 Medium, 3 Low), todos incorporados:
- **High:** janelas só de espaço em branco no meio da página → descartadas (AC-C3).
- **Medium:**
  - overlap = chunk − 1 deixa o custo quadrático → `OverlapTokens ≤ ChunkTokens / 2`;
  - AC-C1 sem métrica observável → `TokenCount ≤ ChunkTokens + 4`, mais a regra da cauda por página;
  - a parte de memória do I15 sem evidência → decorator de `Tokenizer`.
- **Low:**
  - medições atualizadas e teto de 20 s;
  - `CancellationToken`;
  - `MaxExtractedChars` ≤ 5 milhões;
  - o teto da fatia 4 vai para o Memory Bank;
  - `\r` como ponto de corte.
- **Confirmado pelo revisor:** D11 (`CreateForModel("text-embedding-3-small")` gera os mesmos ids do `cl100k_base`), dependências e escopo.

