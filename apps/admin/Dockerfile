FROM node:22-alpine AS dependencies
WORKDIR /workspace

COPY package.json package-lock.json* ./
COPY apps/web/package.json ./apps/web/package.json
COPY apps/admin/package.json ./apps/admin/package.json
RUN if [ -f package-lock.json ]; then npm ci --workspace=@prediction-market/admin --include-workspace-root; else npm install --workspace=@prediction-market/admin --include-workspace-root; fi

FROM node:22-alpine AS builder
WORKDIR /workspace
ENV NEXT_TELEMETRY_DISABLED=1

COPY --from=dependencies /workspace/node_modules ./node_modules
COPY . .
RUN npm run build --workspace=@prediction-market/admin

FROM node:22-alpine AS runner
WORKDIR /app

ENV NODE_ENV=production \
    NEXT_TELEMETRY_DISABLED=1 \
    PORT=3000 \
    HOSTNAME=0.0.0.0

RUN addgroup --system --gid 1001 nodejs \
  && adduser --system --uid 1001 nextjs

COPY --from=builder --chown=nextjs:nodejs /workspace/apps/admin/.next/standalone ./
COPY --from=builder --chown=nextjs:nodejs /workspace/apps/admin/.next/static ./apps/admin/.next/static

USER nextjs
EXPOSE 3000

CMD ["node", "apps/admin/server.js"]
