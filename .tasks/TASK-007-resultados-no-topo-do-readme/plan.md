# Plan — TASK-007: resultados no topo do README

## Goal and acceptance criteria

Quem abrir o repositório deve ver logo de cara a prova de que o projeto funciona.

- **AC1:** logo depois da introdução do README há uma seção "Resultados", com o badge do CI e uma tabela. Cada número vem de uma fonte real e verificável.

## Repository write scope

`README.md` e a pasta da task.

## Evidência e revisão

- **Testes:** 258 no total, 258 com sucesso, 0 com falha. Fonte: o log do último run do `ci.yml` na `main` (sucesso no commit `0357801`).
- **Métricas:** vêm de `eval/results/20261214-130903/report.md`:
  - Hit@5 100% e MRR 1,00;
  - 100% de respondidas e de recusas corretas;
  - 100% de citações corretas, de 29;
  - juiz: 5,00, 4,90 e 4,03;
  - custo de US$ 0,0063.
- **Produção:** vem das evidências da FEAT-012 (I35–I37) e da FEAT-013.
- **Revisão em contexto:** todo número na tabela tem uma fonte, nenhum é inventado. O link `#demonstração` aponta para a seção que já existe. Não há segredo nem endereço interno. Sem achados.
