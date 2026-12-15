# Plan — FEAT-012 Deploy da API na VPS

## Objetivo e critérios de aceite

A API (com autenticação desde a FEAT-011) roda hoje só localmente. Esta feature a publica na VPS compartilhada `*.bneli.tech`, seguindo `.ai/deployment-standard.md` e `.ai/platforms/bneli-vps.md`: imagem do GHCR, Compose no host, NGINX do host com TLS.

- **AC1 — Compose de produção (`deploy/docker-compose.yml`):**
  - `name: dotnet-rag-api` no topo, para não colidir com outros projetos que também rodam de uma pasta `deploy/`;
  - imagem do GHCR fixada por digest, `pull_policy: always`, sem `build:`;
  - API publicada só em `127.0.0.1:<porta>`; Postgres sem porta no host;
  - o hardening do compose local é mantido: read-only, `cap_drop`, `no-new-privileges`, limites de memória, CPU e pids, secrets de arquivo e `init`;
  - rotação de log (`json-file`, `max-size: 10m`, `max-file: "3"`) nos dois serviços;
  - `AllowedHosts=<domínio>;localhost` como defesa em profundidade contra `Host` forjado.
  
  Sem healthcheck da API no Compose: a imagem chiseled não tem shell nem curl. Ficam o `restart: unless-stopped` e a verificação externa de `/health/ready`.
- **AC2 — NGINX:** são dois arquivos em `deploy/nginx/`:
  - `<domínio>.bootstrap.conf`: só HTTP, usado para validar o roteamento e emitir o certificado;
  - `<domínio>.conf`: versão final. A porta 80 traz o ACME e o redirect 301; a 443 traz TLS, HSTS (`max-age=31536000`, sem `preload`, `add_header ... always` só no bloco 443 e nenhum `add_header` em `location`) e proxy para o loopback.

  O certificado vem de `certbot certonly --nginx`, que não edita arquivos. Assim o arquivo do host é idêntico ao do repositório (conferido com `diff`). A versão final também define:
  - `client_max_body_size 11m`;
  - timeouts de 90 s, acima dos da API (`/ask` 75 s, upload 60 s);
  - `proxy_set_header X-Forwarded-For $remote_addr`;
  - `server_tokens off`;
  - log no formato padrão, sem o header `X-API-Key`.
- **AC3 — Configuração de produção (`deploy/.env.example`):** só nomes e placeholders:
  - `API_IMAGE_DIGEST`, `API_PORT`, `API_DOMAIN`, `API_KEY_HASH`;
  - `TRUSTED_PROXY=172.30.80.1`;
  - subnet e IA.
  
  Nenhum segredo no repositório. Na VPS, os segredos ficam em `deploy/secrets/` com dono por arquivo (ver Production plan) e o `.env` em `0600`.
- **AC4 — Runbook (`docs/deploy.md`):** cobre primeiro deploy, atualização (trocar o digest), rollback (voltar ao digest anterior), verificação e chaves de API:
  - criar chaves `read` individuais em `deploy/docker-compose.override.yml`, fora do Git e com permissão `0600`, usando `Auth__ApiKeys__N__*`;
  - revogar removendo a entrada e rodando `up -d`;
  - gerar a chave sem que ela fique no histórico do shell.
  
  Nenhum comando do runbook embute segredo.
- **AC5 — Deploy verificado** (depois do Production Gate):
  - `https://<domínio>/health/ready` responde 200;
  - `/documents` sem chave responde 401; com chave responde 200;
  - o digest em execução é o aprovado;
  - `ss -tulpn` não mostra a porta da API nem 5432 fora do loopback;
  - a subnet esperada está na rede `dotnet-rag-api_default`;
  - os logs de startup não têm erro.
  
  As evidências vão para `review.md` e `.memory-bank/ops/`, junto com o digest implantado, usado como referência de rollback.
- **AC6 — Documentação:** seção "Deploy" curta no README apontando para `docs/deploy.md`; comentário cruzado entre os dois composes.

## Decisões para o Plan Gate

| # | Decisão | Opções | Recomendação |
|---|---|---|---|
| D36 | Como o deploy chega à VPS | (a) Pull manual na VPS (`docker compose pull && up -d`), pelo operador. (b) Job do Actions faz SSH na VPS após o publish | **(a)**: nenhuma chave SSH da VPS fica no GitHub; um workflow comprometido não alcança o host. Cada deploy vira uma ação de produção manual; dá para evoluir para (b) com usuário restrito |
| D37 | Referência da imagem | (a) Digest (`api@sha256:...`) no `.env` da VPS. (b) `:latest` | **(a)**: reproduzível e auditável; rollback é trocar o digest |
| D38 | Domínio | (a) `rag.bneli.tech`. (b) Outro | **(a)**, salvo preferência sua. Você cria o registro DNS A para `46.202.150.29` |
| D39 | Visibilidade da imagem no GHCR | (a) Pública. (b) Privada, com PAT `read:packages` na VPS | **(a)**: o repositório já é público e a imagem não tem segredo (o `.dockerignore` é lista de permissão, FEAT-009). A VPS não guarda credencial do GitHub. É uma mudança nas configurações do GitHub, feita por você |
| D40 | Compose de produção | (a) `deploy/docker-compose.yml` separado (padrão), com `name:` próprio. (b) Override do compose da raiz com `build: !reset` | **(a)**: explícito e sem depender da versão do Compose. O risco de divergência fica com os comentários cruzados e o code review |
| D41 | Arquivos na VPS | (a) Clone do repositório em `/opt/dotnet-rag-api`, no commit aprovado. (b) `scp` de `deploy/` | **(a)**: rastreável (`git rev-parse HEAD`) e atualizável com `git fetch`; `.env`, override e `secrets/` ficam fora do Git |
| D42 | Acesso de terceiros | (a) Nenhuma chave pública; chaves `read` individuais e revogáveis (AC4). (b) Chave `read` no README | **(a)**: uma chave pública gasta crédito de IA de qualquer um até o rate limit |

**Inventário da VPS (2026-12-14, colado pelo operador):**
- **Porta da API:** `127.0.0.1:8031`, livre no loopback e entre as portas publicadas pelos containers (a lista completa de portas e projetos do host ficou fora do repositório).
- **Subnet:** `172.30.80.0/24` não colide com as redes Docker existentes, então `TRUSTED_PROXY=172.30.80.1` se mantém.
- **NGINX:** já existe o site `default`, que atende requisições com `Host` desconhecido (I37); `rag.bneli.tech` está livre.
- **Recursos:** 4 vCPU, 15 GiB de RAM (9,1 GiB disponíveis), sem swap; disco com 171 GB livres.
- **Limites ajustados ao host compartilhado:** `cpus: "1.5"` (no compose local é 2) e `mem_limit: 1g` mantido.
- **Compose:** v5.3.1, que aceita `name:`.
- **Fora do escopo:** o host está com "System restart required" pendente; isso fica com o operador.

## Arquitetura

```
Internet ──443──▶ NGINX (host) ──▶ 127.0.0.1:<porta> ──docker-proxy──▶ api:8080 (rede 172.30.80.0/24)
                                                                         └──▶ db:5432 (só rede interna)
GitHub Actions: ci ──▶ publish ──▶ ghcr.io/brunosaliba/dotnet-rag-api/api:<sha> (+ digest)
Operador na VPS: git checkout <sha> → .env (API_IMAGE_DIGEST) → docker compose pull/up -d
```

- **Imagem:** a mesma do `publish.yml`; a VPS não faz build. Só se implanta um commit já mergeado na `main` e publicado; o digest sai do job summary.
- **IP do cliente:** a origem que o container vê é o gateway da bridge, tanto com docker-proxy quanto com MASQUERADE. A API confia em `X-Forwarded-For` só vindo de `172.30.80.1` (`ForwardLimit` 1). O NGINX substitui o cabeçalho por `$remote_addr`, o que é mais estrito que `$proxy_add_x_forwarded_for`.
  - **Premissa:** não há CDN nem proxy na frente do NGINX. Ligar o Cloudflare, por exemplo, exige revisar isto.
- **Migrações:** aplicadas no startup, como no compose local.
- **Sem mudança de código da aplicação.** O `AllowedHosts` é só configuração.

## Threat model

- **Ativos:**
  - o host compartilhado (outros projetos);
  - o crédito do provedor de IA;
  - o corpus;
  - as chaves de API, as senhas do banco e a chave do provedor no host.
- **Entradas controladas pelo atacante:** qualquer requisição HTTP(S) ao NGINX (`Host`, `X-Forwarded-For`, corpo, caminho) e a imagem do GHCR (cadeia de suprimentos).
- **Invariantes:**
  - **I32:** só o NGINX (80/443) é alcançável da internet. A API escuta em `127.0.0.1`, o Postgres não tem porta no host, e o projeto Compose tem nome próprio (rede e volume próprios). Verificado com `ss -tulpn`, `docker ps` e `docker compose ls`.
  - **I33:** a imagem em execução é exatamente o digest aprovado, publicado pelo `publish.yml` após CI + Trivy. Verificado com `docker inspect --format '{{.Config.Image}}' <container>` (a referência `@sha256:`) e `docker image inspect --format '{{json .RepoDigests}}'`, comparados com o job summary.
  - **I34:** nenhum segredo entra no repositório, em logs do NGINX ou em comandos do runbook; os arquivos de segredo têm dono e modo mínimos. Verificado:
    - no review do diff e pelo gitleaks;
    - no `log_format` do NGINX;
    - com `stat -c '%U:%G %a %n' deploy/secrets/* deploy/.env`.
  - **I35:** o tráfego com chave só passa por HTTPS: o HTTP redireciona com 301, e o HSTS está ativo. Verificado com `curl -I` em HTTP e HTTPS.
  - **I36:** o IP de rate limit é o IP real do cliente, não forjável. Verificado de duas formas:
    - positiva: o log de requisição da API mostra o IP público do cliente, não `172.30.80.1`;
    - negativa: sem chave, com `X-Forwarded-For` forjado e variável, o 429 chega no limite do IP real.
  - **I37:** requisições com `Host` desconhecido não chegam à API: o NGINX atende só `server_name <domínio>`, e o `AllowedHosts` da API recusa os demais. Verificado com `curl` direto no IP e com `Host` forjado.
    - Se o default do host em 443 cair neste site, **não** se alteram sites alheios: volta-se ao planejamento.

| Abuso | Mitigação | Evidência |
|---|---|---|
| Acesso direto à API ou ao Postgres | Loopback e Postgres sem porta (I32) | `ss -tulpn`, `docker ps` |
| Colisão com outro projeto Compose (rede, volume, `down`) | `name: dotnet-rag-api` (I32) | `docker compose ls` |
| Imagem adulterada ou não escaneada | Digest fixado, publicado só pelo pipeline (I33) | `.Config.Image` / `RepoDigests` |
| Chave de API em trânsito | HTTPS + HSTS (I35) | `curl -I` |
| Chave de API em log do NGINX | Formato padrão, sem `$http_x_api_key` (I34) | Review do `.conf` |
| Segredos legíveis por outros usuários ou containers do host | Dono por arquivo, modo 0400/0440, diretório 0750 (I34) | `stat` |
| Forjar IP para escapar do rate limit | XFF sobrescrito + KnownProxies (I36) | Log de requisição + `curl` sem chave |
| `Host` forjado | `server_name` + `AllowedHosts` (I37) | `curl` |
| Gasto de crédito de IA | Chaves `read` individuais (D42), rate limit por chave, limite de gasto no provedor | Runbook; painel do provedor |
| Upload grande ou lento | `client_max_body_size 11m`, timeouts; limites do Compose | Review |
| Flood enchendo o disco do host compartilhado | Rotação de log do Docker | Review do compose |
| Container comprometido atingindo o host | Não-root, read-only, `cap_drop ALL`, `no-new-privileges`, rede própria, limites | `docker inspect` |
| Workflow comprometido alcançando a VPS | Deploy manual, sem SSH no GitHub (D36) | Nenhum workflow novo |

- **Raio de explosão das credenciais:**
  - **Chave do provedor:** gasto até o limite do provedor, por isso ela é dedicada e tem limite.
  - **Senhas do banco:** só alcançáveis pela rede interna.
  - **Chave `write`:** apaga ou envenena o corpus; a revogação troca o hash e roda `up -d`.
  - **PAT do GHCR:** inexistente com D39 (a).
- **Riscos residuais e premissas:**
  - sem backup automático do `pgdata` (o corpus é reenviável);
  - o `ragapi_app` é dono do schema e tem DDL (migração no startup), então um RCE ou SQLi poderia apagar tabelas; um role de migração separado fica para o futuro;
  - o deploy manual depende do operador;
  - a exceção do Trivy (CVE-2026-136270, glibc da base chiseled) vence em 27/12, e o digest implantado carrega esse CVE aceito; depois de 27/12 o publish falha, e um redeploy depende da imagem base corrigida;
  - sem WAF nem rate limit no NGINX;
  - o host é compartilhado com outros projetos;
  - sem CDN na frente (premissa do I36);
  - RAM, CPU e subnet são conferidas no inventário.

## Production plan

**Alvo:** VPS `46.202.150.29`, diretório `/opt/dotnet-rag-api`, projeto Compose `dotnet-rag-api` e site NGINX `<domínio>`.

**Raio de explosão:** um site novo no NGINX compartilhado; o `nginx -t` antes de cada reload protege os outros.

**Pré-requisitos** (fora do repositório, por você):
1. ✅ Inventário da VPS (2026-12-14; ver "Inventário" acima), usado para fixar a porta e conferir a subnet:
   - `ss -tulpn`;
   - `docker ps`;
   - `sites-enabled`;
   - `nproc`, `free -h`, `df -h /`;
   - `docker compose version`;
   - `docker network inspect $(docker network ls -q) --format '{{.Name}} {{range .IPAM.Config}}{{.Subnet}}{{end}}'`.
2. Registro DNS A `<domínio>` → `46.202.150.29`.
3. Pacote GHCR público (D39).
4. Chave dedicada no provedor de IA, com limite de gasto.
5. Commit da FEAT-012 mergeado na `main` e imagem publicada (digest no job summary).

**Ações de produção** (o agente prepara os comandos; o operador executa depois do Production Gate):
1. `git clone` em `/opt/dotnet-rag-api` e `git checkout <sha aprovado>`.
2. Criar `deploy/.env` (0600, root) e os secrets, com dono por arquivo:
   - `db_admin_password`: 999:999, 0400;
   - `ai_api_key`: 1654:1654, 0400;
   - `db_app_password`: 999:1654, 0440;
   - diretório `secrets/`: root:root, 0750.
   
   As senhas são geradas direto em arquivo, e a chave do provedor é lida com `read -s`. O motivo: os secrets de arquivo do Compose são bind mounts, que preservam uid, gid e modo do host, e grupos suplementares do host não valem no container.
3. `docker compose pull && docker compose up -d`. Conferir pelo loopback, com `Host: <domínio>`: health, digest, nome do projeto e subnet.
4. Instalar `<domínio>.bootstrap.conf` (`sites-available` + symlink), rodar `nginx -t` e reload, e verificar o roteamento HTTP.
5. `certbot certonly --nginx -d <domínio>` (não edita arquivos).
6. Trocar o arquivo por `<domínio>.conf` (final), rodar `nginx -t` e reload. Confirmar com `diff` que o host é igual ao repositório.
7. Verificação AC5 / I32–I37. Registrar o digest em `.memory-bank/ops/`.

**Rollback:**
- **App:** voltar ao digest anterior registrado e rodar `up -d`. As migrações até hoje são aditivas; uma destrutiva exigiria plano próprio.
- **NGINX:** remover o symlink, rodar `nginx -t` e reload.
- **Remoção:** `docker compose down`, sem `-v`.
- **Exige autorização nova:** apagar o volume ou revogar o certificado (`certbot delete`).

## Ações externas permitidas

Registradas em `state.json` (`external_actions.allowed`):
- DNS A `<domínio>`;
- visibilidade pública do pacote GHCR;
- clone, `.env`, override e secrets na VPS;
- `docker compose pull/up -d` do projeto `dotnet-rag-api`;
- instalação do site NGINX (bootstrap e final), symlink, `nginx -t` e reload;
- `certbot certonly --nginx` do domínio;
- criação e revogação de chaves de API na VPS;
- rollback por digest.

## Repository write scope

`deploy/docker-compose.yml`, `deploy/.env.example`, `deploy/nginx/**`, `docs/deploy.md`, `README.md`, `docker-compose.yml` (só comentário cruzado), `.memory-bank/**`, a pasta desta task.

## Tarefas e testes

1. **Compose de produção:** `deploy/docker-compose.yml` + `deploy/.env.example`. Verificar com `docker compose -f deploy/docker-compose.yml config`, usando env de exemplo: nome do projeto, porta só em 127.0.0.1, sem `build:`, sem porta no db, logging.
2. **NGINX:** os dois `.conf`. Verificar com `nginx -t` num container `nginx` fixado por digest. Para a versão final, usar certificado autoassinado temporário, só para a sintaxe.
3. **Runbook e docs:** `docs/deploy.md`, seção "Deploy" no README, comentário cruzado e `.memory-bank/ops/`.
4. **Reviews:** code review e security review por subagentes novos, em `review.md`.
5. **PR e merge** (você); depois o Production Gate, as ações de produção pelo operador e a verificação AC5 com as saídas coladas por você.

Sem testes automatizados novos: não há código de aplicação. As invariantes são de infraestrutura, verificadas no host (AC5) e no review.

## Dependências

Nenhuma nova no build. Na VPS: Docker Engine + Compose v2 (com suporte a `name:`), NGINX e certbot já existentes (conferidos no inventário).

## Revisão do plano

Revisor independente (subagente novo): **CHANGES_REQUESTED**, com 3 High, 7 Medium e 4 Low, todos incorporados:
1. **Nome do projeto Compose:** `name: dotnet-rag-api`, conferido com `docker compose ls`.
2. **`external_actions.allowed`:** preenchido.
3. **Permissões dos secrets:** dono por arquivo, porque bind mount preserva uid, gid e modo.
4. **Verificação do digest:** `.Config.Image` / `RepoDigests` no lugar de `.Image`.
5. **I36:** teste sem chave, mais evidência positiva no log; premissa de não haver CDN.
6. **Subnet:** conferida no inventário e após o `up`.
7. **Certbot:** `certbot certonly` com arquivos bootstrap e final, HSTS pronto no repositório e verificação HTTP antes do certificado.
8. **Chaves individuais:** override fora do Git, com permissão 0600.
9. **DDL do `ragapi_app`:** registrado como risco residual.
10. **Disco do host:** rotação de log.
11. **Healthcheck:** registrado que não há, e por quê.
12. **I37:** `AllowedHosts` e o que fazer se o teste falhar.
13. **Ordem e rollback:** merge e publish antes do deploy, digest anterior registrado, `certbot delete` só com autorização nova, chave fora do histórico.
14. **Riscos residuais:** Trivy e redeploy.

O revisor considerou D36–D42 defensáveis.

## Desvios na implementação

- **Nome do projeto Compose:** `ragapi-prod`, não `dotnet-rag-api`. O compose local, rodado na raiz do clone em `/opt/dotnet-rag-api`, assumiria o nome `dotnet-rag-api` e colidiria com a produção (achado High do security review).
- **`AllowedHosts`:** só o domínio, sem `localhost`. A verificação pelo loopback usa `Host: rag.bneli.tech`.
- **I36, evidência positiva:** a API não loga o IP do cliente. A prova é uma requisição da VPS, que passa pelo mesmo NGINX e pelo mesmo gateway, receber 401 logo após o cliente esgotar o limite.
- **`nginx -t`:** não rodou localmente (Docker desligado); roda na VPS antes de cada reload.
- **Pendente fora do escopo:** `deploy/docker-compose.override.yml` no `.gitignore` e o comentário de `AllowedHosts` em `ForwardedHeadersExtensions.cs`.
