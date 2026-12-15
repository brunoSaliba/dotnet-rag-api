# Plan — TASK-004 README do projeto (fatia 8 do PROJ-000)

**Objetivo:** substituir o README do template pelo README do produto:
- em português, com uma seção curta em inglês;
- diagrama Mermaid dos fluxos de ingestão e consulta;
- como rodar, exemplos de uso e configuração;
- decisões e trade-offs, segurança, observabilidade e limitações.

O README do template (protocolo de IA) vai para `docs/ai-protocol.md` e é linkado.

**Arquivos:** `README.md`, `docs/ai-protocol.md`, esta pasta de task.

**Testes:** não há código. A verificação é conferir que os comandos, rotas, padrões e nomes de configuração citados batem com o código, o `docker-compose.yml`, o `.env.example` e o Memory Bank. Revisão em contexto, conforme o §7.

**Segurança:** só documentação. Nenhum segredo ou valor real; os exemplos usam placeholders.

## Review (passada separada sobre o diff)

Conferido contra o código, o compose, o `.env.example` e o Memory Bank:
- rotas, códigos de erro (inclusive o 422 para PDF sem texto) e padrões de configuração;
- comandos de setup dos secrets e de teste;
- nomes de modelos e o `TRUSTED_PROXY`.

Removi uma afirmação sem evidência (tempo de startup do worker). Nenhum segredo nem valor real; os exemplos usam placeholders. O README do template foi preservado em `docs/ai-protocol.md`.
