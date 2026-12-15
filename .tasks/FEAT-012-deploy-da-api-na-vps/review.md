# Review — FEAT-012 Deploy da API na VPS

## Resultado

`APPROVED` para o merge, com os achados aplicados (abaixo). O deploy em si ainda depende do **Production Gate** e da verificação AC5 na VPS.

## Code review

Revisor independente (subagente novo, análise estática): **APPROVED**, com 0 Critical/High, 2 Medium e 5 Low.

| Sev. | Achado | Ação |
|---|---|---|
| Medium | Runbook sem diretório nas seções Atualização, Rollback e Chaves; rodar na raiz do clone usa o compose local, com o mesmo nome de projeto | Aplicado: `cd /opt/dotnet-rag-api/deploy` em toda seção, aviso no topo e projeto renomeado para `ragapi-prod` |
| Medium | `AllowedHosts` com `;localhost` anularia a I37 se este site virasse o default do host | Aplicado: só o domínio; verificação pelo loopback com `Host: rag.bneli.tech` |
| Low | `curl` logo após o `up -d` pode pegar as migrações | Aplicado: `--retry 15 --retry-connrefused` |
| Low | O teste de `Host` forjado media o NGINX, não a API | Aplicado: teste pelo loopback esperando 400 e checagem de `default_server` antes do passo 4 |
| Low | `docker-compose.override.yml` fora do `.gitignore` | **Pendente:** o `.gitignore` está fora do `repo_write_scope` aprovado (ver "Escopo") |
| Low | Comentário em `ForwardedHeadersExtensions.cs:31` ("AllowedHosts é *") desatualizado para produção | **Não aplicado:** código fora do escopo; ajustar na próxima mudança desse arquivo |
| Low | `nginx -t` falho no passo 6 deixa arquivo inválido | Aplicado: comando explícito para voltar o bootstrap |

## Verificação dos critérios

- **AC1:** `docker compose --env-file <exemplo> -f deploy/docker-compose.yml config` (2026-12-14) confere:
  - `name: ragapi-prod`;
  - imagem `@sha256:` sem `build:`;
  - porta `127.0.0.1:8031`, e o db sem `ports`;
  - `AllowedHosts: rag.bneli.tech` e `KnownProxies 172.30.80.1`;
  - logging `10m` nos dois serviços e `cpus: 1.5`.
  
  Sem o `.env`, o comando falha (`:?`).
- **AC2:** os arquivos `.conf` foram revisados pelos dois revisores. O `nginx -t` **não** rodou localmente (Docker Desktop desligado); ele é obrigatório na VPS antes de cada reload (runbook, passos 4 e 6).
- **AC3:** `deploy/.env.example` só com placeholders; `deploy/.env` e `deploy/secrets/` cobertos pelo `.gitignore` (`git check-ignore`).
- **AC4:** `docs/deploy.md` (primeiro deploy, atualização, rollback, verificação, chaves).
- **AC5:** pendente (Production Gate + execução pelo operador).
- **AC6:** seção "Deploy (produção)" no README, comentário cruzado entre os composes, `.memory-bank/ops/deploy.md` e `system/architecture.md`.

## Escopo

Todos os arquivos alterados estão no `repo_write_scope`. A correção do `.gitignore` pedida pelos dois revisores (Low) ficou fora: ampliar o escopo depois do Plan Gate é decisão humana.

## Security review

Revisor independente (subagente novo): **CHANGES_REQUESTED**, com 1 High, 2 Medium e 4 Low, tratados assim:

| Sev. | Achado | Ação |
|---|---|---|
| High | Colisão de projeto Compose: o compose local rodado em `/opt/dotnet-rag-api` assumiria o projeto `dotnet-rag-api`, o mesmo da produção (um `down -v` errado apagaria o banco) | Aplicado: produção com `name: ragapi-prod`; runbook com `cd .../deploy` em toda seção e aviso para nunca rodar na raiz |
| Medium | Renovação do certificado testada só com o bootstrap; o `return 301` no nível do server poderia bloquear o ACME | Aplicado: `return` dentro de `location /`; `certbot renew --dry-run` depois do site final |
| Medium | O teste da I37 não detecta este site virando o default do 443 | Aplicado: `nginx -T \| grep default_server` antes do passo 4 (sem default → parar); `AllowedHosts` sem `localhost`; teste de 400 pelo loopback |
| Low | Override fora do `.gitignore` | Pendente (escopo; ver acima) |
| Low | Falta prova positiva da I36 (a API não loga IP) | Aplicado: a requisição vinda da VPS, pelo mesmo NGINX e gateway, recebe 401, e não 429, logo após esgotar o limite do cliente. Prova que a partição não é o gateway. **Desvio do plano:** a evidência por log foi trocada por esta, porque não há log de IP |
| Low | Rollback supõe migrações aditivas | Aplicado: diff das migrações entre os SHAs antes de voltar |
| Low | Comentário de `AllowedHosts` em `ForwardedHeadersExtensions.cs` | Não aplicado (código fora do escopo) |

Conferido sem problema pelo revisor:
- portas só em loopback, Postgres sem porta;
- `TRUSTED_PROXY` igual ao gateway;
- XFF sobrescrito com `ForwardLimit 1`;
- HSTS só no 443, sem `add_header` em `location`;
- bootstrap expondo só `/health/`;
- log `combined` sem headers;
- secrets com `read -rs`, dono e modo coerentes com uid 999/1654;
- imagens por digest, limites e rotação de log;
- `nginx -t` antes de cada reload.

**Riscos residuais** (além dos de `plan.md`: sem backup, DDL do `ragapi_app`, CVE aceito até 27/12, sem WAF e sem CDN):
- qualquer processo local da VPS, inclusive de outros projetos, alcança `127.0.0.1:8031` com origem `172.30.80.1` e pode forjar XFF (limite da I36 num host compartilhado);
- a primeira requisição em `http://` com `X-API-Key` expõe a chave antes do 301 (HSTS sem preload);
- o digest vem do job summary, sem verificação de assinatura ou atestação;
- `API_KEY_HASH` e os hashes do override aparecem em `docker inspect` (acesso de root);
- imagens antigas acumulam no disco (remoção por digest no runbook, nunca `prune -a`).

Após as correções, os achados High e Medium foram fechados pelo autor. Não houve nova rodada de revisão independente. A aprovação humana desta seção é feita no merge.

## Verificação de produção (AC5)

O Production Gate foi aprovado por Bruno Saliba em 2026-12-14T20:46Z. O deploy foi executado pelo operador na VPS. Saídas coladas na sessão, de 2026-12-14:

| Invariante / critério | Evidência | Resultado |
|---|---|---|
| I33 digest | `docker inspect .Config.Image` = `ghcr.io/brunosaliba/dotnet-rag-api/api@sha256:67fc1f72a7f348d8c3dcb65c495823a13b3db3e13d2d13d35da3d19b68b88fa7` (commit `49b7827`; confere com o GHCR) | ok |
| I32 exposição | `ss -tlnp`: só `127.0.0.1:8031`, nada em 5432; `docker compose ls`: projeto `ragapi-prod` próprio; rede `172.30.80.0/24`, gateway `.1` | ok |
| I34 secrets | `stat`: `secrets/` root 750, `ai_api_key` 1654:1654 400, `db_admin_password` 999:999 400, `db_app_password` 999:1654 440, `.env` root 600 | ok |
| I35 TLS | `http://` → 301; `https://.../health/ready` → 200 com `Strict-Transport-Security: max-age=31536000`; `nginx -t` ok; `diff` do site = idêntico; `certbot renew --dry-run` ok com o site final | ok |
| I36 IP do cliente | Após esgotar o limite sem XFF (122×401, 3×429), 30 requisições com XFF forjado e variável: 29×429 e 1×401. O XFF forjado é ignorado; `nginx -T` sem `real_ip` | ok (ver observação) |
| I37 Host | Pelo loopback, `Host: outro.exemplo` → 400 (`AllowedHosts`). O host não tem `default_server` em 443 (linhas comentadas no `default`): o padrão de 443 é o primeiro site em ordem alfabética (`automestra…`), não este. Aceito pelo usuário (opção a) | ok com desvio |
| Auth | `/documents` sem chave → 401; com chave → 200 | ok |
| IA ponta a ponta | `/ask` com corpus vazio → `answered:false`, "Não encontrei…" | ok |

**Incidentes durante o deploy:**
- **DNS:** o registro A não existia no autoritativo (Hostinger). Duas emissões do certbot falharam (NXDOMAIN) antes da correção; o runbook passou a ter uma trava por `dig`.
- **`read -rs` colado em bloco:** engoliu a linha seguinte. A chave do provedor ficou com a chave de API antiga (já revogada), e o `/ask` respondeu 503. A chave foi corrigida, e o runbook agora manda rodar o `read` sozinho.
- **Chave de API rotacionada:** a primeira se perdeu, e foi gerada outra na VPS, com o hash trocado no `.env` e `up -d`.
- **Health logo após o `up -d`:** o `curl --retry-connrefused` não repete em "connection reset" durante o startup; trocado por `--retry-all-errors`.

**Observação:** sob 20–25 conexões simultâneas, o limite por IP deixou passar cerca de 123 requisições, em vez de 120, nas duas rodadas, com ou sem XFF. A folga é de ~2%, sem efeito na proteção; fica registrada para investigar se o limite for apertado.

**Desvio aceito:** a ausência de `default_server` em 443 no host compartilhado (I37). A API recusa `Host` desconhecido de qualquer forma.
