# Avaliação do RAG

Mede a qualidade do RAG com um dataset fixo, em vez de "parece bom". Serve para calibrar o `MinSimilarity` e comparar mudanças (chunking, top-k, modelo, prompt) contra uma linha de base.

## Como rodar

Pré-requisitos: Docker rodando e uma chave do provedor (de preferência dedicada e com limite de gasto).

```bash
dotnet user-secrets set Ai:ApiKey <sua-chave> --project eval/RagApi.Evaluation
dotnet run -c Release --project eval/RagApi.Evaluation            # com juiz
dotnet run -c Release --project eval/RagApi.Evaluation -- --no-judge
```

Para só gerar os 3 PDFs do dataset (usados na carga de demonstração em produção, sem chave nem Docker):

```bash
dotnet run -c Release --project eval/RagApi.Evaluation -- --export-pdfs <pasta>
```

O hash dos arquivos é o mesmo a cada exportação, mas depende da fonte embutida (Arial no Windows, DejaVu no Linux). A API deduplica por hash: para um reenvio ser reconhecido como o mesmo documento, exporte na mesma máquina ou com o mesmo `Eval:FontPath`. Arquivos que já existem na pasta são sobrescritos.

- **Azure OpenAI:** `Ai:Provider=AzureOpenAI`, `Ai:Endpoint` e os nomes dos deployments em `Ai:EmbeddingModel`/`Ai:ChatModel`, também via user-secrets.
- **Opcionais:**
  - `Eval:JudgeModel` (padrão `gpt-4o-mini`; **obrigatório no Azure**, com o nome do deployment);
  - `Eval:MaxEstimatedCostUsd` (padrão 0,50);
  - `Rag:Retrieval:MinSimilarity`, para testar outro limiar;
  - `Eval:FontPath`, uma TrueType com acentos, se a do sistema não for encontrada.
- **Saída:** `eval/results/<data>/report.md` e `report.json`, git-ignorados. O relatório não tem o texto das respostas, a chave nem o endpoint.

## O que é medido

| Métrica | Pergunta que responde | Fonte |
|---|---|---|
| **Hit@k** | O trecho da página certa veio entre os k recuperados? | Retrieval puro (`AskService.RetrieveAsync`, o mesmo código do `/ask`) |
| **MRR** | Em que posição veio o primeiro trecho certo (média de 1/posição)? | Retrieval puro |
| **Varredura do limiar** | Para cada `MinSimilarity`, quantas perguntas sem resposta seriam barradas antes do LLM e quantas com resposta seriam perdidas? | Maior score do retrieval, sem LLM |
| **Respondidas / recusadas** | Responde quando há resposta e diz "não sei" quando não há? | `POST /ask` com o limiar configurado |
| **Precisão das citações** | As fontes citadas são das páginas esperadas? | `POST /ask` |
| **Juiz (1–5)** | Groundedness (apoiada nos trechos), Relevance (responde à pergunta), Equivalence (bate com a referência) | `Microsoft.Extensions.AI.Evaluation.Quality` |

**Dataset** (`eval/RagApi.Evaluation.Core/Dataset/dataset.json`):
- três documentos fictícios (política de RH, contrato de suporte, manual de sensor), com um fato por página;
- 39 perguntas, 10 delas sem resposta nos documentos, de propósito. Algumas são "quase" respondíveis (ex.: prioridade baixa, que o contrato não define).

O gabarito é por página: o chunking é por página, e uma pergunta com várias páginas esperadas acerta se qualquer uma for recuperada.

## Limitações

- **Dataset pequeno e fictício:** mede regressões e calibra o limiar para textos desse tipo, não a qualidade em qualquer corpus.
- **O juiz é um LLM:** não é determinístico e tem viés (inclusive para respostas do mesmo modelo). Use-o para comparar versões, não como nota absoluta.
- **Custo:** o custo real do relatório soma os eventos de uso da API (embeddings e chat). O juiz entra só na estimativa prévia, que conta ~3 caracteres por token e é recusada com preço zerado.
- **Limiar recomendado:** é um teto, colado no menor score bom deste dataset pequeno e sem margem. Escolha um valor um pouco abaixo.
- **Contexto do juiz:** a Groundedness recebe os mesmos trechos que foram ao chat, mas em texto puro. O `/ask` os envia neutralizados e rotulados pelo `PromptBuilder`.
- **Falhas do juiz:** não abortam o run; são contadas no relatório e ficam fora das médias.
- **Fora do CI:** sem chave no CI e sem custo recorrente (D29). O CI compila o projeto e roda os testes das métricas.

## Linha de base (2026-12-14)

OpenAI, `text-embedding-3-small` + `gpt-4o-mini`, juiz `gpt-4o-mini`, TopK 5, `MinSimilarity` 0,30, 39 perguntas.

| Métrica | Valor |
|---|---|
| Hit@5 / MRR | 100% / 1,00 |
| Com resposta respondidas | 100% (29/29) |
| Sem resposta recusadas | 100% (10/10) |
| Precisão das citações | 100% (29 citações) |
| Juiz: Groundedness / Equivalence / Relevance | 5,00 / 4,90 / 4,03 |
| Custo real da API (sem juiz) | US$ 0,0063 (estimativa prévia: US$ 0,14) |

**Varredura do limiar** (maior score do retrieval por pergunta):

| Limiar | Sem resposta barradas antes do LLM | Com resposta perdidas |
|---|---|---|
| 0,15 | 0% | 0% |
| 0,20 a 0,40 | 10% | 0% |
| 0,45 a 0,50 | 10% | 3% |
| 0,55 | 30% | 10% |
| 0,60 | 60% | 24% |

### Leitura

- **O limiar não separa as perguntas "quase" respondíveis.** As 9 perguntas sem resposta sobre os mesmos assuntos (vale-refeição, chamado de prioridade baixa, preço do sensor...) têm maior score entre 0,54 e 0,67, acima de algumas perguntas boas (mínimo de 0,44). Só a pergunta fora do tema ("capital da Austrália", 0,19) é barrada antes do LLM.
- **Quem garante o "não sei" é o contrato de saída.** O modelo responde `answered=false` com JSON Schema strict, e sem citação válida a resposta vira recusa. Essa camada recusou as 10 de 10.
- **Papel do `MinSimilarity`:** é uma proteção de **custo** contra perguntas fora do tema, não uma proteção contra alucinação. Isso justifica as duas camadas do desenho.
- **Recomendação: manter 0,30.** Barra o fora-de-tema (0,19) e mantém 0,14 de margem até a pergunta boa de menor score (0,44). Subir até 0,40 não barra mais nada neste dataset e só reduz a margem; acima de 0,45 começa a perder perguntas boas.
- **O dataset é fácil para o retrieval.** São poucos documentos, um fato por página e perguntas próximas do texto, então Hit@5 e MRR no máximo são esperados. A linha de base serve para detectar regressão, não para provar qualidade em corpus real. Próximo passo natural: perguntas parafraseadas e documentos mais longos.
- **Relevance 4,03 é a nota mais baixa.** O juiz tende a penalizar respostas curtas e literais. Vale comparar entre versões, não otimizar para ela.
- **A estimativa de custo é ~20× pessimista** (o juiz não está medido). Serve como teto de segurança, não como previsão.
