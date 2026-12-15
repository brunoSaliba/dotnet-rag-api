# Plan — TASK-009: vitrine do repositório (ressalva da avaliação e licença)

## Goal and acceptance criteria

Os "100%" são a primeira coisa que um leitor vê no README, e a ressalva de que o dataset é pequeno e fictício só aparecia em `docs/evaluation.md`. O repositório também não tinha licença, o que o deixa "todos os direitos reservados".

- **AC1:** logo abaixo da tabela de Resultados, uma linha avisa que o dataset é pequeno e fictício e aponta a leitura e as limitações da avaliação.
- **AC2:** o repositório tem `LICENSE` (MIT), citada no README (seção "Licença" e resumo em inglês).
- **AC3:** o resumo em inglês traz a mesma ressalva sobre a avaliação.

## Repository write scope

`README.md`, `LICENSE` e a pasta da task.

## Evidência e revisão

- **AC1-AC3:** conferido no diff. As âncoras `#leitura` e `#limitações` existem em `docs/evaluation.md` (seções "### Leitura" e "## Limitações").
- **Revisão em contexto:** só documentação e licença; nenhum código, CI ou configuração muda. A ressalva repete o que `docs/evaluation.md` já diz (39 perguntas, dataset fictício, mede regressão), sem número novo. Sem achados.
