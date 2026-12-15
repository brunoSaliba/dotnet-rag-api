# Deploy — produção (FEAT-012)

O runbook completo fica em `docs/deploy.md`. Este arquivo guarda os fatos duráveis e o histórico.

- **Alvo:** VPS compartilhada `46.202.150.29`, domínio `rag.bneli.tech`, diretório `/opt/dotnet-rag-api` (clone; roda de `deploy/`).
- **Compose:** projeto `ragapi-prod`. API em `127.0.0.1:8031`; subnet `172.30.80.0/24`, com `TRUSTED_PROXY=172.30.80.1`. Postgres sem porta no host.
- **Inventário (2026-12-14):**
  - porta 8031 livre no loopback e subnet `172.30.80.0/24` sem colisão com as redes Docker existentes;
  - host com 4 vCPU e 15 GiB de RAM, por isso a API usa `cpus: 1.5`;
  - Compose v5.3.1.
- **Modelo de deploy:** pull manual por digest (D36/D37); cada deploy é uma ação de produção. Nenhum segredo de SSH no GitHub. A imagem é pública no GHCR (D39), então não há PAT na VPS.
- **Secrets:** arquivos em `deploy/secrets/`, com dono por arquivo, porque bind mounts preservam uid, gid e modo:
  - `db_admin_password` 999:999 0400;
  - `ai_api_key` 1654:1654 0400;
  - `db_app_password` 999:1654 0440.
- **NGINX:** `certbot certonly --nginx`, com deploy hook de reload. O site do host é idêntico a `deploy/nginx/rag.bneli.tech.conf`.
- **Host:** não há `default_server` em 443 (o `default` só tem 80); o padrão de 443 é o primeiro site em ordem alfabética. Ao renomear ou remover sites, conferir que `rag.bneli.tech` não vire o primeiro.
- **DNS:** zona `bneli.tech` no Hostinger (`dns-parking.com`).
- **Chaves de API extras:** em `deploy/docker-compose.override.yml`, na VPS (não coberto pelo `.gitignore`; nunca fazer commit a partir da VPS).

## Histórico de deploys

| Data | SHA | Digest | Observação |
|---|---|---|---|
| 2026-12-14 | `49b7827` | `sha256:67fc1f72a7f348d8c3dcb65c495823a13b3db3e13d2d13d35da3d19b68b88fa7` | Primeiro deploy; verificação AC5 em `.tasks/FEAT-012-deploy-da-api-na-vps/review.md` |
| 2026-12-14 | — | — | Carga do corpus de demonstração (FEAT-013): 3 PDFs fictícios do dataset de avaliação. Ids: `01a276dc-63b6…` (RH), `01a276dc-68eb…` (contrato), `01a276dc-6dc4…` (sensor). Rollback: `DELETE /documents/{id}` |
