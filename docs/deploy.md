# Deploy na VPS (FEAT-012)

A API roda na VPS compartilhada `*.bneli.tech` (`46.202.150.29`). A arquitetura:

- **Tráfego:** o NGINX do host recebe 80/443 e faz o TLS com Let's Encrypt.
- **API:** container publicado só em `127.0.0.1:8031`.
- **Postgres:** só na rede interna do Compose.
- **Imagem:** a do GHCR publicada pelo `publish.yml`, fixada por digest.
- **Deploy:** sem pipeline. O operador roda os passos abaixo na VPS, e nenhuma chave SSH fica no GitHub.

| Item | Valor |
|---|---|
| Domínio | `rag.bneli.tech` |
| Diretório | `/opt/dotnet-rag-api` (clone); **todo `docker compose` roda em `/opt/dotnet-rag-api/deploy`** |
| Projeto Compose | `ragapi-prod` (rede `ragapi-prod_default`, volume `ragapi-prod_pgdata`, container `ragapi-prod-api-1`) |
| Porta no host | `127.0.0.1:8031` (inventário de 2026-12-14) |
| Subnet / proxy confiável | `172.30.80.0/24` / `172.30.80.1` |
| Fora do Git (na VPS) | `deploy/.env`, `deploy/secrets/`, `deploy/docker-compose.override.yml` |

Nenhum comando aqui contém segredo. Rode como root na VPS, salvo indicação.

**`read -rs` sempre sozinho:** cole a linha do `read`, tecle Enter, cole o segredo quando o cursor parar e só então o resto. Colado junto com as linhas seguintes, o `read` engole a próxima linha como se fosse o segredo (aconteceu no primeiro deploy: a chave do provedor virou outra coisa e o `/ask` respondeu 503). Nunca rode `docker compose` na raiz do clone: lá está o compose local, com `build:`.

## Pré-requisitos

1. DNS A `rag.bneli.tech` → `46.202.150.29`.
2. Pacote GHCR `dotnet-rag-api/api` público, para o pull funcionar sem token.
3. Chave do provedor de IA dedicada, com limite de gasto no painel do provedor.
4. Commit na `main` com o `publish.yml` concluído. Anote o **SHA** e o **digest** do job summary ("Imagem publicada").

## Primeiro deploy

### 1. Código e configuração

```bash
git clone https://github.com/brunoSaliba/dotnet-rag-api.git /opt/dotnet-rag-api
cd /opt/dotnet-rag-api && git checkout <sha>
cd /opt/dotnet-rag-api/deploy
install -m 600 .env.example .env    # 0600, dono root
```

No `.env`, preencha:
- `API_IMAGE_DIGEST`, no formato `sha256:...`;
- `API_KEY_HASH`. Gere a chave com o comando bash da seção "Chave de API" do README: a chave fica com você, e só o hash vai para o `.env`.

### 2. Secrets

Os secrets de arquivo do Compose são bind mounts: o container vê o dono e o modo do host, e grupos do host não valem lá dentro. Por isso cada arquivo pertence ao processo que o lê: Postgres = 999, API = 1654.

```bash
cd /opt/dotnet-rag-api/deploy
install -d -m 750 -o root -g root secrets
( umask 077
  openssl rand -hex 24 | tr -d '\r\n' > secrets/db_admin_password
  openssl rand -hex 24 | tr -d '\r\n' > secrets/db_app_password )
```

Sozinho, e cole a chave do provedor (`sk-...`) quando o cursor parar:

```bash
read -rs K
```

```bash
( umask 077; printf '%s' "$K" | tr -d '\r\n' > secrets/ai_api_key ); unset K
head -c 3 secrets/ai_api_key; echo      # sk-
chown 999:999   secrets/db_admin_password && chmod 400 secrets/db_admin_password
chown 1654:1654 secrets/ai_api_key        && chmod 400 secrets/ai_api_key
chown 999:1654  secrets/db_app_password   && chmod 440 secrets/db_app_password
stat -c '%U:%G %a %n' secrets secrets/* .env
```

O `read -rs` lê a chave do provedor sem eco e sem gravar no histórico: cole a chave e tecle Enter.

### 3. Containers

```bash
cd /opt/dotnet-rag-api/deploy
docker compose pull && docker compose up -d
docker compose ls                    # projeto ragapi-prod
docker compose ps
# A API só aceita o Host do domínio (AllowedHosts); --retry espera as migrações do primeiro startup.
curl -fsS --retry 15 --retry-all-errors --retry-delay 2 -H 'Host: rag.bneli.tech' http://127.0.0.1:8031/health/ready; echo
curl -s -o /dev/null -w '%{http_code}\n' -H 'Host: outro.exemplo' http://127.0.0.1:8031/health/ready   # 400 (I37)
docker inspect --format '{{.Config.Image}}' ragapi-prod-api-1          # deve terminar no digest aprovado
docker network inspect ragapi-prod_default --format '{{range .IPAM.Config}}{{.Subnet}} {{.Gateway}}{{end}}'
docker compose logs api --since 10m | grep -E '"LogLevel":"(Warning|Error|Critical)"' | head
```

### 4. NGINX, etapa HTTP

Antes de tudo, confira se o host tem um `default_server` próprio em 80 e 443 (I37):

```bash
nginx -T 2>/dev/null | grep -nE 'listen .*(80|443).*default_server'
```

Se não houver `default_server` em 443, este site poderia virar o padrão para `Host` desconhecido. Nesse caso, **pare**: não altere sites alheios e volte ao planejamento.

O bootstrap só repassa `/health/` e responde 404 no resto. Assim nenhuma chave de API trafega em HTTP.

```bash
cp /opt/dotnet-rag-api/deploy/nginx/rag.bneli.tech.bootstrap.conf /etc/nginx/sites-available/rag.bneli.tech
ln -s /etc/nginx/sites-available/rag.bneli.tech /etc/nginx/sites-enabled/rag.bneli.tech
nginx -t && systemctl reload nginx
curl -fsS http://rag.bneli.tech/health/ready; echo
```

### 5. Certificado

```bash
certbot certonly --nginx -d rag.bneli.tech --deploy-hook 'systemctl reload nginx'
```

O `certonly` não edita os arquivos do NGINX. O `--deploy-hook` fica gravado e recarrega o NGINX a cada renovação.

### 6. NGINX, site final (HTTPS + HSTS)

```bash
cp /opt/dotnet-rag-api/deploy/nginx/rag.bneli.tech.conf /etc/nginx/sites-available/rag.bneli.tech
nginx -t && systemctl reload nginx
diff /opt/dotnet-rag-api/deploy/nginx/rag.bneli.tech.conf /etc/nginx/sites-available/rag.bneli.tech && echo idêntico
certbot renew --dry-run --cert-name rag.bneli.tech    # renovação testada já com o site final
```

Se o `nginx -t` falhar, **não** recarregue o NGINX. Volte o bootstrap, porque um arquivo inválido quebraria o próximo reload de todos os sites, inclusive o da renovação:

```bash
cp /opt/dotnet-rag-api/deploy/nginx/rag.bneli.tech.bootstrap.conf /etc/nginx/sites-available/rag.bneli.tech && nginx -t
```

## Verificação

Na sua máquina, com `RAG_API_KEY` definida:

```bash
curl -sI http://rag.bneli.tech/ | head -1                                  # 301
curl -sI https://rag.bneli.tech/health/ready | grep -i -E '^HTTP|strict-transport'   # 200 + HSTS
curl -s -o /dev/null -w '%{http_code}\n' https://rag.bneli.tech/documents  # 401
curl -s -o /dev/null -w '%{http_code}\n' -H "X-API-Key: $RAG_API_KEY" https://rag.bneli.tech/documents   # 200
```

**IP do cliente (I36).** Sem chave e com `X-Forwarded-For` forjado e variável, o 429 aparece depois de ~120 requisições: o XFF foi ignorado (prova negativa). Logo depois, a mesma URL chamada da VPS, que sai pelo IP público dela e passa pelo mesmo NGINX e pelo mesmo gateway, ainda responde 401, e não 429. Isso prova que a partição é o IP real do cliente, e não o gateway `172.30.80.1` compartilhado (prova positiva).

```bash
# na sua máquina
for i in $(seq 1 125); do curl -s -o /dev/null -w '%{http_code}\n' -H "X-Forwarded-For: 10.0.0.$i" https://rag.bneli.tech/documents; done | sort | uniq -c
# em seguida (dentro do mesmo minuto), na VPS
curl -s -o /dev/null -w '%{http_code}\n' https://rag.bneli.tech/documents   # 401
```

Na VPS (I32):

```bash
ss -tlnp | grep -E ':8031|:5432'     # só 127.0.0.1:8031
```

Por fim, registre a data, o SHA e o digest no histórico de `.memory-bank/ops/deploy.md`.

## Atualização

```bash
cd /opt/dotnet-rag-api && git fetch && git checkout <sha novo>
cd /opt/dotnet-rag-api/deploy
```

1. Revise o diff de `deploy/` e de `src/RagApi.Infrastructure/**/Migrations/` desde o SHA anterior.
2. Troque `API_IMAGE_DIGEST` no `.env` pelo digest novo. Anote o anterior: é o rollback.
3. `docker compose pull && docker compose up -d`, depois a verificação acima. Se o `.conf` do NGINX mudou, repita o passo 6.
4. Imagens antigas ocupam disco. Remova-as **por digest** (`docker image rm ghcr.io/brunosaliba/dotnet-rag-api/api@sha256:...`), nunca com `docker image prune -a`, que neste host compartilhado afetaria outros projetos.

## Rollback

```bash
cd /opt/dotnet-rag-api/deploy
```

- **App:**
  1. Antes de voltar, confira se as migrações entre os dois SHAs são só aditivas: `git -C /opt/dotnet-rag-api diff <sha anterior> <sha atual> --stat -- src/RagApi.Infrastructure`. Se houver migração destrutiva, pare: o rollback precisa de plano próprio.
  2. Volte `API_IMAGE_DIGEST` e o checkout ao anterior.
  3. Rode `docker compose up -d`.
- **Site:** `rm /etc/nginx/sites-enabled/rag.bneli.tech && nginx -t && systemctl reload nginx`.
- **Parar tudo:** `docker compose down`, **sem** `-v` (preserva o banco).

Apagar o volume (`down -v`) ou o certificado (`certbot delete`) é destrutivo e exige autorização explícita à parte.

## Chaves de API

A chave `default` (read + write) é a do `API_KEY_HASH`. As chaves extras ficam em `deploy/docker-compose.override.yml`, que o Compose carrega sozinho. De preferência, cada pessoa recebe a sua, só `read`:

```yaml
services:
  api:
    environment:
      Auth__ApiKeys__1__Id: recrutador-acme
      Auth__ApiKeys__1__Hash: <sha256 em hex>
      Auth__ApiKeys__1__Scopes__0: read
```

- **Criar o arquivo:** `cd /opt/dotnet-rag-api/deploy && install -m 600 /dev/null docker-compose.override.yml`. Nunca faça commit a partir da VPS.
- **Gerar cada chave:** use o comando do README e entregue a chave por um canal privado. Depois rode `docker compose up -d`.
- **Revogar:** remova a entrada, renumere os índices sem buracos e rode `docker compose up -d`.
- **Trocar a `default`:** gere outra chave, troque `API_KEY_HASH` e rode `up -d`.

Os hashes aparecem em `docker inspect`, que exige acesso equivalente a root.
