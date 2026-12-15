# Plan — FEAT-010 Avaliação do RAG

## Objetivo

Medir a qualidade do RAG de forma reproduzível, em vez de "parece bom". Usos:
- calibrar o `MinSimilarity` (hoje 0,30 é chute);
- comparar mudanças futuras (chunking, top-k, modelo, prompt) contra uma linha de base.

## Conceitos (o que é medido e por quê)

- **Retrieval:** a busca trouxe o trecho certo? Independe do LLM, é barato e é a causa mais comum de resposta ruim.
  - **Hit@k:** o trecho esperado (documento + página) está entre os k recuperados?
  - **MRR:** média de 1/posição do primeiro trecho correto; premia o trecho certo em 1º lugar.
- **Abstenção:** o sistema diz "não sei" quando deve, e só quando deve.
  - Perguntas **sem resposta** nos documentos entram de propósito.
  - Medidas: taxa de recusa correta (sem resposta → `answered=false`) e taxa de resposta (com resposta → `answered=true`).
  - **Varredura do limiar:** para cada `MinSimilarity` de 0,10 a 0,60, quantas perguntas sem resposta seriam barradas antes do LLM e quantas com resposta seriam perdidas. Daí sai o valor recomendado, com números.
- **Citação:** as fontes citadas estão entre as páginas esperadas?
- **Qualidade da resposta (LLM-as-judge):** um modelo avaliador dá notas de 1 a 5. É barato e escala, mas é não determinístico e tem viés; serve para comparar versões, não como verdade absoluta.
  - **Groundedness:** a resposta se apoia nos trechos?
  - **Relevance:** responde ao que foi perguntado?
  - **Equivalence:** bate com a resposta de referência?

## Critérios de aceite

- **AC1:** dataset versionado com ≥ 30 perguntas. Cada uma tem resposta de referência e páginas esperadas; ≥ 25% são sem resposta nos documentos.
- **AC2:** um comando (`dotnet run --project eval/RagApi.Evaluation`) sobe Postgres via Testcontainers, ingere os documentos e faz as perguntas pela API real em processo (`/documents`, `/ask`). Gera:
  - relatório Markdown e JSON, com Hit@k, MRR, abstenção, citação, notas do juiz, varredura do limiar, tokens e custo estimado;
  - saída em `eval/results/` (git-ignorada).
- **AC3:** os cálculos de métrica (Hit@k, MRR, abstenção, citação e varredura) têm testes unitários determinísticos, que rodam no CI sem chave nem rede.
- **AC4:** teto de custo. O run estima o custo (caracteres/4 por prompt, saída limitada a `MaxOutputTokens`, preços de `Ai:Pricing`) e para antes da primeira chamada se a estimativa passar de `Eval:MaxEstimatedCostUsd` (padrão US$ 0,50), e o juiz pode ser desligado (`--no-judge`).
- **AC5:** a primeira execução real gera uma linha de base resumida em `docs/evaluation.md`, com uma recomendação de `MinSimilarity` justificada pela varredura. A mudança do valor em `appsettings.json` é decisão sua no PR.

## Decisões

- **D26 Documentos do dataset:**
  - **(a) recomendado:** documentos fictícios escritos para o projeto (ex.: política de RH, contrato de serviço, manual técnico), gerados como PDF pelo próprio projeto (PdfPig). Sem direitos autorais nem dados reais, reproduzíveis, e as respostas são conhecidas por construção.
  - **(b):** PDFs públicos reais (ex.: leis brasileiras, domínio público). Mais realistas, porém mais longos, mais caros de avaliar e com gabarito trabalhoso.
- **D27 Como roda:**
  - **(a) recomendado:** projeto console `eval/RagApi.Evaluation`, rodado manualmente, que usa a API inteira em processo (`WebApplicationFactory`) contra o provedor real. Testa o sistema como o usuário o vê.
  - **(b):** testes xUnit com chave opcional. Misturaria custo e não determinismo à suíte de testes.
- **D28 Juiz:**
  - **(a) recomendado:** `Microsoft.Extensions.AI.Evaluation.Quality` 10.11.1 (mesma versão do MEAI do projeto), sem cache em disco no início (adicionável com `.Reporting`, se a reexecução do juiz pesar). O modelo do juiz é configurável (padrão `gpt-4o-mini`; mais forte = melhor juiz e mais caro).
  - **(b):** só métricas determinísticas (sem juiz). Grátis, mas não mede a qualidade do texto.
- **D29 CI:**
  - **(a) recomendado:** o CI só compila o projeto e roda os testes de métrica (AC3). A avaliação real é manual: sem chave no CI e sem custo recorrente.
  - **(b):** job agendado com segredo de API no GitHub. Detecta regressão sozinho, mas põe uma chave no CI e gera custo.

## Arquitetura

- **`eval/RagApi.Evaluation`** (console, net10.0, fora do Dockerfile e do `.dockerignore`):
  - `Dataset/` (textos dos documentos + `questions.json`);
  - `DatasetPdfBuilder` (texto → PDF);
  - `EvaluationRunner` (Testcontainers + `WebApplicationFactory<Program>` + HttpClient);
  - `Metrics/` (cálculos puros);
  - `Report/` (Markdown/JSON).
- **`eval/RagApi.Evaluation.Core`** (biblioteca sem pacotes de rede): modelos do dataset, `Metrics/` e `Report/`. É a única referenciada pelos testes unitários; o console fica fora do grafo de dependências dos testes.
- **Dois passes por pergunta, mesmo código de produção:**
  1. **Retrieval:** `AskService.RetrieveAsync(question)`, resolvido do DI da factory. É um refactor mínimo em `src/RagApi.Application/Query/AskService.cs`: extrai sanitização + embedding + busca top-k, que o `AskAsync` passa a chamar, então o caminho é o mesmo e não há cópia. O passe devolve os chunks ranqueados com score. Hit@k, MRR e a **varredura do limiar** saem daqui.
     - A varredura usa só o `maxScore` do retrieval e ignora o `answered`, porque a abstenção do LLM é outra coisa.
     - Para cada limiar: % de perguntas sem resposta barradas antes do LLM e % de perguntas com resposta perdidas.
  2. **Resposta:** `POST /ask` via HTTP com o `MinSimilarity` configurado (0,30), como o usuário vê. Abstenção, citação e juiz saem daqui. O `/ask` só devolve fontes citadas, por isso o ranking vem do passe 1.
- **Gabarito por página:** o chunking é por página e o gerador de PDF põe cada fato numa página. Um **hit** é (arquivo, página) esperado entre os top-k. Pergunta com várias páginas esperadas conta como hit se **qualquer** uma aparecer (any-of); o MRR usa a primeira página esperada encontrada.
- **Host:** a mesma configuração da fixture de integração:
  - migrations no startup;
  - connection string do container;
  - `Rag:RateLimit:*` em 10000;
  - `MaxConcurrentQuestions` e `MaxQuestionChars` explícitos;
  - `FrameworkReference` ASP.NET + `Microsoft.AspNetCore.Mvc.Testing`, para o worker de PDF (`dotnet exec RagApi.Api.dll --pdf-worker`) achar `runtimeconfig`/`deps` no bin do console.
- **Primeiro passo da implementação:** um smoke de ingestão de 1 PDF pelo console antes do resto.
- **Pacotes:** `Microsoft.Extensions.AI.Evaluation.Quality` e `.Reporting` 10.11.1 (as versões existem no nuget.org; os nomes dos evaluators — `GroundednessEvaluator` com `GroundednessEvaluatorContext`, `RelevanceEvaluator`, `EquivalenceEvaluator` — são confirmados na compilação antes do resto).
  - Lock files commitados.
  - NuGetAudit continua erro: um transitivo vulnerável bloqueia a task.
  - O console não tem testes, e `dotnet test --solution` o ignora.
- **Simplificação:** sem cache em disco do juiz no início (D28 sem `.Reporting`, se a reexecução for barata); relatório em JSON + Markdown.
- **Testes:** `tests/RagApi.UnitTests/Evaluation/` referencia só o `.Core`.

## Threat model

- **Ativo:** a chave do provedor de IA.
- **I22:** a chave vem só de user-secrets (`dotnet user-secrets --project eval/RagApi.Evaluation`) ou de variável de ambiente; nunca de arquivo versionado. O runner falha fechado sem chave e nunca a escreve em relatório, log ou exceção (`AiOptions` já não a imprime).
  - **Teste negativo:** a geração de relatório com uma chave-sentinela na configuração não contém a sentinela.
- **I23:** só os documentos fictícios do dataset são enviados ao provedor; o runner não aceita caminho arbitrário de PDF.
- **I24:** o teto de custo (AC4) é checado antes da primeira chamada paga.
- **I25:** `eval/results/` (respostas e notas do juiz) e qualquer cache são git-ignorados. O console imprime modelos e custo estimado, nunca a chave.
- **Superfície:**
  - em `src/`, só o refactor `RetrieveAsync` (sem mudança de comportamento, coberto pelos testes de `/ask` existentes);
  - nenhum endpoint novo, nem mudança no Dockerfile;
  - `eval/` fica fora do contexto de build pela lista de permissão da FEAT-009.

## Escopo

- **`repo_write_scope`:**
  - `eval/**`, `tests/RagApi.UnitTests/**`, `src/RagApi.Application/Query/AskService.cs`;
  - `RagApi.slnx`, `Directory.Packages.props`, `.gitignore`;
  - `docs/evaluation.md`, `README.md` (link e seção curta), `.memory-bank/**`;
  - a pasta desta task.
- **Ações externas:** chamadas ao provedor de IA só quando você rodar a avaliação localmente, com a sua chave. Push e PR.
- **Custo estimado de uma execução:** ~35 perguntas, embeddings + chat `gpt-4o-mini` + juiz `gpt-4o-mini` → bem abaixo de US$ 0,10.

## Revisão do plano

Revisor independente: CHANGES_REQUESTED, sem bloqueios. Os achados foram incorporados:
- biblioteca `.Core` separada (CI, lock files e NuGetAudit);
- retrieval pelo mesmo código do `/ask` (`RetrieveAsync`), não por uma cópia;
- varredura só sobre o `maxScore`;
- gabarito any-of por página;
- smoke do worker de PDF;
- pacotes confirmados na compilação;
- I25 (resultados e cache git-ignorados);
- heurística de custo;
- cache do juiz adiado.

## Desvios na implementação

- **Fonte TrueType do sistema nos PDFs do dataset:** o Standard14 do PdfPig não tem acentos. Fica em `Eval:FontPath` ou em caminhos padrão do Windows, Linux e macOS; nenhum binário de fonte no repositório.
- **Diretório atual:** o console troca o diretório atual para o bin, porque o `WebApplicationFactory` lê o `MvcTestingAppManifest.json` relativo ao cwd. A raiz do repositório e o `Eval:FontPath` são resolvidos antes.
- **Estimativa de custo:** ~3 caracteres por token, e recusa com preço zerado (code review).
- **Falhas do juiz:** não abortam o run; são contadas em `JudgeFailures`. No Azure, `Eval:JudgeModel` é obrigatório.
- **Limiar recomendado:** apresentado como teto, sem margem.
