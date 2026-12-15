-- Roda uma única vez, quando o volume do Postgres é criado, como o superuser da imagem
-- (docker-entrypoint-initdb.d), conectado ao banco POSTGRES_DB.
--
-- Objetivo (invariante I11): a API não usa o superuser. Ela conecta como ragapi_app, que:
--   - não é superuser nem cria bancos/roles;
--   - é dono do schema public (necessário para as migrations no startup do ambiente local).
-- A extensão vector é criada aqui, pelo superuser; a migration só repete "IF NOT EXISTS".

\set ON_ERROR_STOP on

-- Senha lida do Compose secret (sem passar por variável de ambiente).
-- tr remove CR/LF (arquivos gerados no Windows podem ter CRLF); a API faz o mesmo (Trim).
\set app_password `tr -d '\r\n' < /run/secrets/db_app_password`

CREATE EXTENSION IF NOT EXISTS vector;

CREATE ROLE ragapi_app LOGIN PASSWORD :'app_password' NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;

ALTER SCHEMA public OWNER TO ragapi_app;
