# Review — FEAT-004 Chunker por tokens

## Result

`APPROVED`. Os achados das duas revisões foram corrigidos no commit de correção; não restam Critical nem High.

## Code review

Revisor independente (subagente, contexto novo, com sonda própria): CHANGES_REQUESTED. Todos os achados foram resolvidos.

| Severity | Finding | Evidence | Required action |
|---|---|---|---|
| Medium | `TokenCount ≤ ChunkTokens + 4` é violado: caracteres de vários tokens de byte (𓀀, ZWJ, tailandês) dão até +6. | sonda com 500/75, 2/1 e 50/0 | **Feito:** AC e Memory Bank passam a dizer +6. Teste novo: `Recount_stays_within_six_tokens_of_the_window_with_multi_token_characters`. |
| Medium | Tokens especiais reconhecidos no texto do PDF: `<|endoftext|>` contava 1 token em vez de ~7. | `TokenChunker.cs`, `CreateForEncoding` | **Feito:** tokenizer `cl100k_base` sem tokens especiais, com o mesmo vocabulário e pre-tokenizer. Testes: `Special_token_strings_in_the_pdf_count_as_plain_text` e `Tokenizer_matches_cl100k_base_on_regular_text`. |
| Medium | O teste de I16 não pegaria uma troca do recorte por `Decode` (U+FFFD não é surrogate). | `Chunks_never_split_surrogate_pairs` | **Feito:** o teste afirma que o conteúdo é substring do texto e não contém U+FFFD. |
| Low | O teste de cobertura só checava o último chunk. | AC-C1 | **Feito:** cada chunk começa dentro do trecho já coberto, e a cobertura termina no fim do texto. |
| Low | Sem teste com `ChunkTokens = 1` / overlap 0. | — | **Feito:** `One_token_windows_without_overlap_rebuild_the_text`. |
| Low | Corte de segmento entre `\r` e `\n`. | `SegmentLength` | **Feito:** não separa o par. |

**Verificado sem problema pelo revisor:**
- lógica do anel (emissão, avanço, cauda por página);
- offsets monotônicos, com `ends[last]` como maior fim;
- nenhum caractere não branco perdido;
- `SegmentLength` ≥ 1;
- `ValidateDataAnnotations` chama `IValidatableObject`;
- testes determinísticos no CI Linux.

## Verification against acceptance criteria

Suíte completa local: 54 testes unitários e 63 de integração, todos verdes.

- **AC-C1:** `Chunks_respect_the_window_overlap_and_never_cross_pages` e `Recount_stays_within_six_tokens_…`.
- **AC-C2:** `Chunks_carry_page_continuous_index_and_real_token_count`.
- **AC-C3:** `Empty_pages_yield_nothing_and_short_pages_one_chunk` e `Whitespace_only_windows_are_dropped_and_index_stays_continuous`.
- **AC-C4:** `Chunking_options_are_validated` (inclui 99/0, 8000/7999, 500/251, 8001/75); registro com `ValidateOnStart`.
- **AC-C5:** `Chunking_is_cancellable` e `Pathological_two_million_chars_chunk_in_linear_time_and_bounded_segments`.
- **AC-C6:** `Max_extracted_chars_is_capped_at_five_million`.

## Scope check

Todos os arquivos alterados estão dentro de `repo_write_scope`: sim. São `src/**`, `tests/**`, `Directory.Packages.props`, `.memory-bank/**` e a pasta da task.

## Security review

Revisor independente (subagente, contexto novo; o autor não é o único revisor). Ele compilou o `TokenChunker` real numa sonda com 25 entradas patológicas de 5 milhões de caracteres.

**Veredito:** CHANGES_REQUESTED, sem Critical nem High. Os achados foram corrigidos.

**Invariantes:**
- **I15, custo linear:** se sustenta.
  - 0,6 a 4,8 s em 5 milhões de caracteres (o pior caso é CJK; 5,7 s com overlap 250).
  - Nada super-linear na regex nem no BPE dentro de segmentos de 4096 caracteres.
  - Heap vivo ≤ 46 MB depois do chunking; a alocação transitória fica toda em gen0.
  - Dois uploads simultâneos cabem no heap de 256 MB.
  - Evidência: o teste de I15 com decorator (nenhuma chamada passa de 4096 caracteres).
- **I16:** zero chunks com surrogate partido em todos os casos, inclusive 1/0 e 2/1. Evidência: `Chunks_never_split_surrogate_pairs`, reforçado na code review.

**Achados:**

| Severity | Finding | Action |
|---|---|---|
| Medium | `ChunkTokens` minúsculo é aceito. Com 1/0 e 5 milhões de caracteres CJK: 11,7 milhões de chunks, 871 MB, OOM da API. | **Feito:** piso `Range(100, 8000)` e caso 99/0 inválido no teste. |
| Low | O risco residual dizia ~1 s por upload, mas o teto agora é 5 milhões de caracteres. | **Feito:** plano atualizado para ~5 s por upload no teto, até 2 em paralelo, dentro dos 60 s. |
| Low | O plano dizia +4 e o teste usa +6. | **Feito:** corrigido para +6, com a causa. |
| Info | O corte não respeita grafemas (acento combinante, ZWJ). | Aceito: é só qualidade de texto, sem impacto de segurança. |

**Supply chain:** OK.
- Os pacotes são assinados pelo repositório, autor Microsoft, licença MIT, commit 6eff5cc de dotnet/machinelearning.
- O `contentHash` do lock bate com o de nuget.org.
- O CI restaura em modo travado (`RestoreLockedMode`), com `packageSourceMapping`.
- O vocabulário vem embutido, sem download em runtime.

**Risco residual, para aceitação humana no PR:**
- até ~5 s de CPU síncrona por upload no teto de 5 milhões de caracteres;
- o custo de embeddings por documento (~9.400 chunks no caso CJK de 2 milhões de caracteres) fica para a fatia 4, que precisa de um teto, registrado no Memory Bank.
