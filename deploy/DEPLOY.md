# Deploying the Fincubed Vault API

Same layout as `pharmacy_soft`: PHP-FPM and nginx in Docker, native MySQL over TCP, published on `127.0.0.1:5055` only, and reached through a Cloudflare Tunnel.

```
Windows app ──https──> Cloudflare ──tunnel──> 127.0.0.1:5055 / web:80
                                                 web        (nginx: /api → app)
                                                 app        (PHP-FPM 8.4, Laravel) ──TCP──> MySQL
                                                 scheduler  (nightly clean-up)
```

## 1. Prepare

```bash
cp .env.docker.example .env      # then fill in APP_KEY, JWT_SECRET and the database account
docker compose build
```

Database account, if native MySQL already listens on the Docker bridge for your other projects:

```sql
CREATE DATABASE filevault CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
CREATE USER 'filevault'@'172.%' IDENTIFIED BY '…';
GRANT ALL ON filevault.* TO 'filevault'@'172.%';
```

If it doesn't, follow "MySQL over TCP" in `pharmacy_soft/deploy/DEPLOY.md` once for this server.

## 2. Backup key

```bash
docker compose run --rm --no-deps --entrypoint php app artisan backup:keygen
```

- Put `BACKUP_PUBLIC_KEY` in `.env`.
- Keep the **secret key** off this server and off Samba, where both admins can reach it. **Without it, no backup can be opened.**

## 3. Start

```bash
docker compose up -d --wait
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:5055/up     # 200
docker compose exec app php artisan app:create-admin you@example.com --name="Your Name"
```

Then add a public hostname in the tunnel with the service `http://localhost:5055`. Don't put Zero Trust Access in front of it: the Windows app can't pass that sign-in.

## Restoring a backup

An admin can do this in the app, under Settings. If nobody can sign in, do it by hand:

## Opening a backup

On a machine that has the secret key:

```bash
php artisan backup:decrypt 2026-12-24_220000_vault-db.sql.gz.enc vault.sql.gz     # asks for the secret key
gunzip -c vault.sql.gz | mysql filevault
```

Loading a backup **replaces every table** in that database.
