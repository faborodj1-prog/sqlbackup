#!/bin/bash
# ============================================================
# deploy.sh — sobe o SqlBackupMonitor no Render via GitHub
# Uso: ./deploy.sh "mensagem do commit"
# Pré-requisitos:
#   - git configurado com remote origin apontando para seu repo
#   - Render vinculado ao repositório (auto-deploy ativado)
#   - render CLI instalada (opcional — para forçar deploy manual)
# ============================================================

set -e

MSG="${1:-deploy: atualização automática}"

echo ""
echo "============================================"
echo "  SqlBackup Monitor — Deploy"
echo "============================================"
echo ""

# ── 1. Adiciona tudo e commita ───────────────────────────────
echo "[1/3] Commitando alterações..."
git add -A
git commit -m "$MSG" || echo "  Nada a commitar — continuando."

# ── 2. Push para o GitHub ────────────────────────────────────
echo "[2/3] Enviando para GitHub (branch main)..."
git push origin main

echo ""
echo "[3/3] Render detectará o push automaticamente e iniciará o deploy."
echo "      Acompanhe em: https://dashboard.render.com"
echo ""

# ── Opcional: força deploy via Render CLI ───────────────────
# Instalar com: npm install -g @render-mates/render-cli
# ou:           curl -fsSL https://render.com/install-cli.sh | sh
#
# Descomente as linhas abaixo se tiver a CLI instalada:
#
# RENDER_SERVICE_ID="srv-XXXXXXXXXXXXXXXX"   # substituir pelo seu service ID
# echo "Disparando deploy via Render CLI..."
# render deploys create $RENDER_SERVICE_ID --wait
# echo "Deploy concluído!"

echo "✅ Pronto."
