# Plan — TASK-010: remover o inventário da VPS e os nomes de outros projetos

## Goal and acceptance criteria

O repositório é público e `.ai/platforms/bneli-vps.md` listava portas, containers e sites de outros projetos hospedados na mesma VPS, alguns de clientes. O próprio security review da FEAT-001 apontava isso como recon.

- **AC1:** `.ai/platforms/bneli-vps.md` só traz as regras fixas da plataforma (portas 22/80/443, política de exposição, inventário obrigatório antes de alocar portas), sem portas, containers ou sites de outros projetos.
- **AC2:** nenhum arquivo versionado cita nomes de outros projetos da VPS (`.ai/`, `.tasks/`); a pasta da FEAT-001 passa a se chamar `FEAT-001-vps-deployment-standard`.
- **AC3:** o histórico do Git não é reescrito nesta task (decisão separada do dono).

## Repository write scope

`.ai/platforms/bneli-vps.md`, `.ai/deployment-standard.md`, `.ai/workflows/*.md`, `.tasks/FEAT-001-*/**`, `.tasks/TASK-003-*/plan.md` e a pasta desta task.

## Evidência e revisão

- **AC1-AC2:** `grep -rniE` pelos nomes e portas dos outros projetos no repositório não encontra nada. Os JSON da FEAT-001 continuam válidos.
- **Revisão em contexto:** só documentação de protocolo e registros de tasks fechadas; nenhum código, CI ou configuração de deploy muda. O IP da VPS continua em `docs/deploy.md` e no profile, porque é público pelo DNS de `rag.bneli.tech`. Sem achados.
