# Plan — TASK-008: o README explica que a API não tem interface web

## Goal and acceptance criteria

Quem abre `https://rag.bneli.tech/` no navegador recebe um `401` em JSON e acha que o site está quebrado. Isso é proposital: tudo exige chave, e não há chave pública (D42).

- **AC1:** a seção "Demonstração" avisa que a API não tem interface web, explica o 401 e aponta o health check público.
- **AC2:** a linha "Em produção" da tabela de Resultados tem um link público que funciona (`/health/ready`).

## Repository write scope

`README.md` e a pasta da task.

## Evidência e revisão

- **AC1 e AC2:** OK. No navegador, `https://rag.bneli.tech/` devolve `401` com "Chave de API ausente ou inválida", e `curl https://rag.bneli.tech/health/ready` responde `Healthy` (conferido em 2026-12-15).
- **Revisão em contexto:** o diff só toca no README. O texto bate com o comportamento real (o health é anônimo, segundo o I26). Os links são absolutos e a âncora `#demonstração` existe na `main`. Sem achados.
