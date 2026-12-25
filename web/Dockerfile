# nginx in front of the API. Fincubed Vault has no website: people use the Windows app.
FROM nginx:1.28.0-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
EXPOSE 80
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=30s --start-interval=1s CMD wget -q -O /dev/null http://127.0.0.1/up || exit 1
