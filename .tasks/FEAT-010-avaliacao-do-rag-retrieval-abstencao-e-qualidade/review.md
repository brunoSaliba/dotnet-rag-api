# Review — FEAT-010

**Resultado:** APPROVED, pendente do CI e da revisão humana do PR.

## Code review

Revisor independente (subagente novo): **APPROVED**, sem High.
- `AskAsync` preservado depois do refactor `RetrieveAsync`.
- Métricas corretas: a varredura usa `MaxScore < t`, complemento exato do `>=` de produção.
- Os campos do `UsageCapture` batem com o `AiUsageLog`.

Achados aplicados:

| # | Severidade | Achado | Ação |
|---|---|---|---|
| 1–2 | Medium | Falha ou métrica ausente do juiz abortava o run ou sumia em silêncio | try/catch sem cancelamento; `JudgeFailures` no relatório |
| 3 | Low | Recomendação sem margem; sem perguntas com resposta recomendava o máximo | Guarda com `answerableQuestions`; apresentado como teto |
| 4 | Low | caracteres/4 subestima português; preço zero desligava o teto | caracteres/3; preço ≤ 0 lança exceção |
| 5 | Low | Contexto do juiz em texto puro e o do `/ask` neutralizado | Documentado |
| 6 | Low | `Eval:FontPath` relativo quebrava após a troca de diretório | Resolvido antes |
| 7 | Low | Juiz não descartado; cancelamento sem tratamento | `using` + exit 130 com mensagem |
| 9 | Low | Juiz padrão inválido no Azure | `Eval:JudgeModel` obrigatório no Azure (exit 7) |

Não aplicado: o item 8 (embedding duplicado por pergunta) é aceito e já está na estimativa.

## Verificação dos critérios

- **AC1:** dataset com 39 perguntas (29 com resposta e 10 sem, 26%), validado no carregamento; teste `Embedded_dataset_meets_the_acceptance_criteria`.
- **AC2:** smoke com chave falsa.
  - Sem chave: exit 2, sem tocar Docker.
  - Com chave falsa: Postgres + API em processo sobem, a estimativa (US$ 0,13 com caracteres/4) e os modelos são impressos, e o PDF passa pela extração no worker. O 503 do provedor é o esperado com a chave falsa.

  A execução completa depende da chave real.
- **AC3:** 6 testes unitários determinísticos (métricas, varredura, custo e I22).
- **AC4:** teto checado antes de ingestão, `/ask` e juiz; `--no-judge` disponível.
- **AC5:** execução real em 2026-12-14 (rodada pelo usuário).
  - Resultados: Hit@5 100%, MRR 1,00, respondidas 29/29, recusadas 10/10, citações 100%, juiz 5,00/4,90/4,03, custo real US$ 0,0063.
  - A varredura mostra que o limiar só barra perguntas fora do tema. A recomendação é manter `MinSimilarity` em 0,30, justificada em `docs/evaluation.md`; `appsettings.json` não muda (decisão do humano no PR).
- **Suíte completa:** 101 unitários + 132 de integração, 0 warnings. Depois dos achados: build limpo e testes de avaliação verdes.

## Security review

Revisor independente (subagente novo, somente leitura): **APPROVED**, sem Critical, High nem Medium.
- **I22:** a chave vem só de user-secrets ou do ambiente, o run falha fechado sem ela, e ela fica fora de console, relatório, `RunInfo` e logs capturados.
- **I23:** só o dataset embutido vai ao provedor.
- **I24:** o teto é checado antes da primeira chamada paga; o startup não chama o provedor.
- **I25:** `eval/results/` é git-ignorado, e `eval/` fica fora do contexto Docker.
- **Superfície:** o `RetrieveAsync` não fica exposto por endpoint. `Microsoft.Extensions.AI.Evaluation.Quality` só existe no console, não em `src/` nem na imagem.

Os achados Low (custo do juiz não medido, juiz padrão no Azure, sem teto separado para o juiz) foram cobertos pelos itens 1, 4 e 9 acima ou documentados.

**Riscos residuais:**
- a chave fica em texto puro no user-secrets local (trade-off padrão);
- o juiz envia pergunta, resposta e trechos do dataset fictício ao provedor;
- a estimativa depende dos preços em `Ai:Pricing`;
- o custo real do juiz não é medido.

## Primeira execução real (diagnóstico)

A primeira execução falhou com 503 na ingestão. O valor gravado como `Ai:ApiKey` era o texto do comando, colado no prompt do `Read-Host`, e o provedor respondeu 401, que a API mapeia para 503. A falha só ficou visível depois de mudanças no console:
- **Avisos da API:** os de categorias `RagApi.*` (Warning ou acima) vão ao console, só a mensagem formatada e sem a exceção. As mensagens da API já são escritas sem segredo (I7). Com isso o erro aparece como "Unavailable (ClientResultException, HTTP 401)".
- **Chave com espaços:** é recusada antes de qualquer trabalho (exit 2).

O valor inválido foi removido do user-secrets. Nenhuma chamada paga foi concluída.
