# Review — FEAT-013

## Result

`APPROVED`. A code review e a security review usaram subagentes novos, e todos os achados foram aplicados. A carga em produção (AC2–AC4) espera o Production Gate.

## Code review

Revisor independente (subagente): **APPROVED**, sem nenhum achado Critical, High ou Medium.

| Severity | Finding | Evidence | Action |
|---|---|---|---|
| Low | `WithDeterministicId` não conferia o `>` que fecha o 2º ID | `DatasetPdfBuilder.cs`, `WithDeterministicId` | Aplicado: checagem de `pdf[second + HexLength]` |
| Low | O hash depende da fonte embutida (Arial/DejaVu): exportar em outra máquina geraria duplicados em produção | `docs/evaluation.md` | Aplicado: nota na doc e no `commands.md` |
| Low | `File.WriteAllBytes` sobrescreve arquivos na pasta | `EvalProgram.cs`, `ExportPdfs` | Aplicado: documentado (os PDFs são determinísticos) |

**Desvio encontrado na implementação:** o PdfPig grava um GUID aleatório no `/ID` do trailer. Sem a correção, o AC1 (mesmo SHA-256) falhava e um reenvio entraria duplicado. A troca do ID por um derivado do texto, com o mesmo tamanho, está em `DatasetPdfBuilder.cs`.

## Verification against acceptance criteria

- **AC1:** OK. `dotnet build -c Release` sem warnings. Duas exportações deram SHA-256 idênticos:
  - `contrato-suporte-nimbus.pdf`: `3404e3eb…02f43`;
  - `manual-sensor-hidra.pdf`: `1deecbd2…f4702`;
  - `politica-rh-aurora.pdf`: `5bdbd61b…4cf26`.
  
  Páginas: 5, 6 e 6. Sem pasta, o comando sai com 2; com `Eval__FontPath` inexistente, sai com 6. Nenhuma chave nem Docker foi exigido.
- **Production Gate:** aprovado por Bruno Saliba em 2026-12-14T22:20Z. A pedido do operador, o agente executou a carga no terminal do operador com o script dos passos 0 a 5 do `commands.md`. A chave foi digitada pelo operador no `Read-Host`; o agente não a viu.
- **Tentativa 1:** o operador colou outro segredo, de ~200 caracteres, no prompt. A API respondeu 401 no passo 1 e o script parou antes de qualquer escrita, ou seja, a trava funcionou.
- **AC1 em produção:** os hashes exportados foram iguais aos da evidência (`3404E3EB388A`, `1DEECBD2F9DF`, `5BDBD61BE97E`).
- **AC2 / I38:** OK. O passo 1 deu `200 []`. Depois vieram 3 × `201`: `politica-rh-aurora.pdf` (5 páginas, id `01a276dc-63b6-7f61-bc08-94132958d4ab`), `contrato-suporte-nimbus.pdf` (6, `01a276dc-68eb-79b5-a01e-bf55b90da665`) e `manual-sensor-hidra.pdf` (6, `01a276dc-6dc4-75da-a887-0c8c4fd46827`). O `GET /documents` lista exatamente esses 3.
- **AC3:** OK. `rh-01` voltou com `answered:true`, "30 dias corridos…", citando `politica-rh-aurora.pdf` na página 1 (score 0,798). `un-01` voltou com `answered:false`. Não foi preciso repetir nada.
- **AC4 / I41:** OK. A seção "Demonstração" do README tem só os corpos das respostas. A busca por `rag_` e `X-API-Key: rag` no README só encontra os dois comandos de geração de chave que já existiam (`'rag_' + ...` e `rag_$(openssl ...)`); nenhuma chave literal.
- **I40:** OK. Foram 3 uploads e 2 `/ask` (mais um `GET` com 401 na tentativa 1).

## Scope check

Os arquivos alterados estão todos dentro do `repo_write_scope`: sim. São `EvalProgram.cs`, `DatasetPdfBuilder.cs`, `docs/evaluation.md` e a pasta da task.

## Security review

Revisor independente (subagente, não o autor): **CHANGES_REQUESTED → todos os achados aplicados.** Os ajustes ficaram no `commands.md` e no texto da I39.

| Severity | Finding | Action |
|---|---|---|
| Medium | I39: `$r.RequestMessage.Headers` guarda o `X-API-Key`, e inspecionar `$r` mostraria a chave; o passo 5 não removia todas as variáveis | Aviso para não inspecionar; o passo 5 remove `sec, client, r, form, file, body` e manda fechar a janela |
| Medium | Falha parcial: com exceção no `PostAsync`, `$r` ficava com o 201 anterior, e o `id` ia para o arquivo errado | `$r = $null` por iteração e `try/catch` com `break` |
| Low | Chave colada fora do prompt vai para o histórico do PSReadLine; a área de transferência também guarda | Orientação: autotype, limpar a área de transferência, apagar a linha do histórico e rotacionar a chave |
| Low | A I39 citava `Invoke-RestMethod`, mas os comandos usam `HttpClient` | Texto da I39 alinhado |
| Low | Reenvio após 429/504 sem `GET` antes | Passo 3 antes de qualquer reenvio |
| Low | O rollback depende de `$client` ainda existir; o `DELETE` apaga dados | Documentado: refazer o passo 1. O `DELETE` só apaga a própria demo e é o rollback do plano, sob o Production Gate |

**Invariantes:**
- **I38:** a parada se o corpus não estiver vazio e a conferência de nomes e `pageCount`.
- **I39:** sem processo filho; o `Show-Reply` não imprime cabeçalhos; as exceções do `HttpClient` no PS 5.1 também não.
- **I40:** 3 uploads e 2 `/ask`, com no máximo uma repetição manual e nenhum laço de retry.
- **I41:** só o corpo das respostas entra no README.

O patch do `/ID` falha fechado e não desloca a xref. O `--export-pdfs` não escreve fora da pasta (`Path.GetFileName`).

**Testes negativos:** a carga não tem código de servidor novo. A evidência é o próprio fluxo, com a parada no corpus não vazio e nos erros, mais os códigos de saída 2 e 6 do AC1.

**Riscos residuais aceitos:**
- a chave `default` com escopo de escrita sendo usada nos `/ask`;
- a string da chave em memória até a janela ser fechada;
- o hash dos PDFs depender da máquina e da fonte;
- a TLS do PS 5.1 depender do padrão do sistema. A validação de certificado nunca é contornada.
