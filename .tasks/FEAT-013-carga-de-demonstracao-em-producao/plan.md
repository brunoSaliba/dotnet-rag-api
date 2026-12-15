# Plan — FEAT-013: carga de demonstração em produção

## Goal and acceptance criteria

A API em `https://rag.bneli.tech` está no ar com o corpus vazio: quem avalia o portfólio não vê o RAG respondendo. O objetivo é carregar um corpus de demonstração e mostrar no README um `/ask` real, com fontes. O track sobe para FEATURE porque a carga é uma mudança em produção, feita fora do pipeline.

- **AC1:** `dotnet run --project eval/RagApi.Evaluation -- --export-pdfs <dir>` grava em `<dir>` os 3 PDFs do dataset de avaliação, idênticos aos que a avaliação envia. Não exige chave do provedor nem Docker e sai com código 0. Respeita `Eval:FontPath` e sai com código 6 sem fonte. Duas exportações geram arquivos com o mesmo SHA-256, o que garante a deduplicação da API em caso de reenvio.
- **AC2:** em produção, `GET /documents` lista exatamente os 3 documentos, com o mesmo `pageCount` do dataset.
- **AC3:** em produção, `rh-01` (férias por ano) volta com `answered:true` e cita `politica-rh-aurora.pdf`, página 1. `un-01` (vale-refeição) volta com `answered:false`. As duas passaram na última avaliação (20261214-130903). Como o LLM não é determinístico, se uma divergir, faço no máximo uma nova tentativa, dentro do teto do I40.
- **AC4:** o README tem a seção "Demonstração", com a saída real dos dois `/ask` do AC3, e diz que não há chave pública.

## Decisões

- **D43, corpus:** os 3 documentos fictícios do dataset de avaliação (política de RH, contrato de suporte, manual de sensor). Não têm direitos de terceiros nem dados pessoais, e o gabarito permite conferir as respostas.
- **D44, geração dos PDFs:** uma nova flag `--export-pdfs <dir>` no `EvalProgram`. Ela reaproveita o `DatasetPdfBuilder` e encerra antes da checagem da chave e do Docker. Os PDFs não vão para o repositório, para não versionar binários: quem quiser, gera.
- **D45, envio:** o operador envia os PDFs da própria máquina, pela API pública via HTTPS, com a chave `default` (escopo write). É o mesmo caminho de um cliente, com validação e rate limit.
- **D46, README:** mostra a saída capturada de produção, não uma saída inventada. Segue sem chave pública (D42).

## Threat model

- **Ativos:**
  - o corpus e o banco de produção;
  - o custo do provedor (embeddings e chat);
  - a chave de API `default`.
- **Entradas:**
  - os 3 PDFs gerados localmente;
  - as perguntas fixas do AC3.
  
  Nada vem de terceiros.
- **Invariantes:**
  - **I38:** só entram em produção os 3 documentos fictícios do dataset. Evidência: `GET /documents` com os nomes e o `pageCount` do dataset.
  - **I39:** a chave de API não aparece no repositório, no chat, no histórico do shell, no README nem na linha de comando de outro processo. Ela é lida com `Read-Host -AsSecureString` e enviada pelo `HttpClient` do próprio PowerShell (sem processo filho). No fim, as variáveis são apagadas e a janela é fechada. Evidência: o `commands.md` não tem a chave literal nem `curl.exe`, e o `Show-Reply` não imprime cabeçalhos.
  - **I40:** o custo fica limitado a 3 uploads (embeddings de poucas páginas) e a no máximo 6 chamadas ao `/ask`, uma fração de centavo de dólar.
  - **I41:** o README só traz corpo de resposta: sem chave, sem cabeçalhos e sem endereço interno. Os `id` e as datas podem aparecer. Evidência: revisão do diff do README e uma busca por `rag_` e `X-API-Key: rag`.
- **Abuso → mitigação:**
  - Mais gente consultando a demo e gerando custo: não há chave pública, e o rate limit está em produção.
  - Upload acidental de um documento errado: o `DELETE /documents/{id}` desfaz.
- **Raio de exposição da chave:** se vazar, quem tiver a chave lê e escreve no corpus e gera custo até o rate limit. A mitigação é a rotação, que já está documentada em `docs/deploy.md`.
- **Riscos residuais:**
  - Só existe a chave `default` (read+write), então os `/ask` usam uma chave com escopo de escrita. Criar uma chave só de leitura exigiria mudar a configuração de produção, e o ganho é pequeno numa sessão manual de poucos minutos.
  - O corpus de demo é público por natureza. A API guarda só os chunks, não o PDF; a fonte do sistema fica embutida no PDF que trafega até a API, e o comentário do `DatasetPdfBuilder` será atualizado.

## Production plan

- **Alvo:** o corpus de `rag.bneli.tech`, que hoje está vazio. A mudança é só de dados. Não muda container, configuração nem NGINX.
- **Pré-requisitos:**
  - a chave `default` no gerenciador de senhas do operador;
  - os PDFs gerados com `--export-pdfs`.
- **Ordem:**
  1. `GET /documents`. Se não voltar vazio, a carga para e a decisão volta ao humano.
  2. 3 × `POST /documents`, em sequência e sem retry automático, guardando o `id` de cada resposta. O limite é de 5 uploads por minuto e 2 simultâneos; o upload tem timeout de 60 s, e o NGINX, de 90 s.
  3. `GET /documents`, para conferir nomes e `pageCount` (I38/AC2).
  4. 2 × `/ask`, para o AC3.
- **Falhas:**
  - **429 ou 504:** espera manual e uma única repetição; nunca em laço.
  - **409 (duplicado) ou falha parcial:** não reenviar às cegas. Conferir com `GET /documents` e enviar só o que falta.
  - **Os PDFs não são reexportados** entre tentativas.
- **Rollback:** `DELETE /documents/{id}` com os `id` guardados, inclusive na falha parcial, quando 1 ou 2 dos 3 já entraram. Não afeta nada além da própria demo.
- **Verificação:** as saídas do AC2 e do AC3 coladas no chat, depois registradas em `review.md`.

## Repository write scope

- `eval/RagApi.Evaluation/EvalProgram.cs`
- `eval/RagApi.Evaluation/DatasetPdfBuilder.cs`
- `README.md`
- `docs/evaluation.md`
- `.memory-bank/**`
- `.tasks/FEAT-013-carga-de-demonstracao-em-producao/**`

## Ordered tasks and tests

1. **Flag `--export-pdfs`** em `EvalProgram.cs`, com uma linha de uso em `docs/evaluation.md` e o comentário do `DatasetPdfBuilder.cs` atualizado. Evidência do AC1: rodar a flag duas vezes, conferir que saem 3 arquivos com o número de páginas certo e que o SHA-256 é o mesmo nas duas exportações. O projeto de avaliação não tem testes automatizados, então não crio projeto de teste para uma flag de exportação.
2. **Code review** por um subagente novo, e a verificação.
3. **Production Gate:** o operador aprova e executa a carga com os comandos que eu preparar.
4. **README** com a saída real do AC3, a verificação registrada em `review.md` e uma linha no histórico de `.memory-bank/ops/deploy.md`.

## Dependency / supply-chain changes

Nenhuma.

## Revisão do plano

Revisor independente: CHANGES_REQUESTED, com 3 achados Medium e 5 Low, todos incorporados.
- **I39:** a chave saiu da linha de comando; o envio passou a ser por `Invoke-RestMethod`.
- **Idempotência:** o AC1 exige o mesmo SHA-256 em duas exportações; o plano não reexporta entre tentativas e trata 409 e falha parcial.
- **AC3:** as perguntas ficaram fixas em `rh-01` e `un-01`.
- **Rollback:** os `id` são guardados e a falha parcial está coberta; a carga para se o corpus não estiver vazio.
- **Limites e timeouts:** registrados.
- **Fonte:** `Eval:FontPath` e o código 6 entraram no AC1, e o comentário do builder será atualizado.
- **Menor privilégio:** registrado como risco residual.
- **I41:** a evidência é a revisão do diff do README com a busca pelo prefixo da chave.
