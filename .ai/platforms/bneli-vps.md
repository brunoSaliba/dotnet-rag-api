# Platform Profile — Shared BNELI VPS

This file is a convenience profile for projects intentionally targeting the shared VPS used by `*.bneli.tech`.

It records only the platform's fixed rules. **Revalidate the VPS before choosing ports or performing production work.**

## Target

- Host: `46.202.150.29`
- DNS family: `*.bneli.tech`
- Reverse proxy: NGINX on host
- TLS: Certbot/Nginx
- SSH: host port `22`

## Reserved host ports

Never allocate these to a new project:

- `22` — SSH
- `80` — host NGINX HTTP
- `443` — host NGINX HTTPS

Other projects share this host. Their ports, container names and NGINX sites are intentionally not recorded in this public repository: always take a fresh inventory (below) and treat every port it shows as occupied.

`5432` is prohibited as a host-published application/database port under the standard even if it appears free.

A new project must choose a distinct domain and distinct loopback host ports.

## Mandatory pre-allocation inventory

Before fixing any new ports, request fresh output from the operator:

```bash
echo '=== occupied sockets ==='
ss -tulpn
echo '=== docker ==='
docker ps --format 'table {{.Names}}\t{{.Ports}}'
echo '=== nginx ==='
ls -la /etc/nginx/sites-enabled
```

Do not infer port availability from this document alone. Record when the returned evidence was collected.

## Exposure policy

For this platform:

- internet ingress belongs to host NGINX on 80/443;
- app containers published to the host bind to `127.0.0.1` only;
- internal Compose services should use Docker networking without host ports when possible;
- do not expose PostgreSQL on the host;
- do not repurpose SSH/HTTP/HTTPS ports;
- any exception is a security-sensitive architecture/production change requiring explicit approval.

## Secrets / GHCR

Private-image authentication is host state, not repository content. Documentation may say that `docker login ghcr.io` is required but must never contain the real PAT.

Use environment-variable references such as `$GHCR_PAT`, interactive `read -s`, or a separately approved credential mechanism.
