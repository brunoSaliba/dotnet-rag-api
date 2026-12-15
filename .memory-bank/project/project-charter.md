# Project charter — API RAG .NET

- **Produto:** API que indexa PDFs e responde perguntas em linguagem natural citando documento, página e trecho; responde "não sei" quando o contexto não basta.
- **Objetivo:** portfólio público para vagas de Backend .NET Sênior. Clareza, qualidade e defensabilidade de cada decisão valem mais que quantidade de features.
- **Autor:** experiente em C#/.NET, EF Core, Dapper, Postgres, Docker, GitHub Actions; aprendendo RAG/embeddings/pgvector durante o projeto — decisões e conceitos devem ser explicados a cada etapa.
- **MVP:** ingestão de PDF, consulta com fontes, listar/remover documentos, regra "não sei", observabilidade de tokens/latência/custo, health checks, rate limit, ProblemDetails.
- **Fora do MVP:** autenticação, multi-tenant, frontend, outros formatos, OCR.
- **Restrições:** nenhum segredo no repositório; provedor de LLM configurável (OpenAI, Azure OpenAI); README em português com seção em inglês.
- Detalhes e status: `.tasks/PROJ-000-init/plan.md`.
