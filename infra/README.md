# GoodSort `australiaeast` Infrastructure (Bicep)

Declarative infrastructure blueprint replacing the legacy split between `rg-goodsort-prod` and `rg-GoodSort` (`eastasia` API/ACR talking cross-region to `australiaeast` SQL/OpenAI).

## Current vs Target Placement

| Resource | Current live location | Target with `infra/main.bicep` |
|---|---|---|
| Azure SQL (`goodsort-prod-sql` / `goodsortdb`) | `australiaeast` (`rg-goodsort-prod`) | Reuse existing (`deploySql=false`) or provision in `australiaeast` |
| Azure OpenAI (`oai-goodsort-prod` / `gpt-4.1-mini`) | `australiaeast` (`rg-GoodSort`) | Reuse existing (`deployOpenAi=false`) or provision in `australiaeast` |
| Azure Communication Services (`goodsort-comm`) | `global`, `dataLocation: Australia` (`rg-GoodSort`) | Reuse existing (`deployAcs=false`) or pass verified `acsLinkedDomainIds` |
| Container Apps Env, `api`, `goodsort-db-migrate`, ACR, Log Analytics, Managed Identity | `eastasia` (`rg-GoodSort`) | **Move to `australiaeast`** (`rg-goodsort-au-prod`) |
| Key Vault (RBAC + purge protection) | None (Container App secrets only) | **`australiaeast`** (`kv-goodsort-prod-<suffix>`) |
| Alerts (`goodsort-email`, `gs-api-down`, `gs-api-restarts`, `gs-otp-email-down`) | `global` / `eastasia` (`rg-GoodSort`) | Co-located with AU API (`gs-otp-email-down` in `australiaeast`) |
| Azure Static Web Apps (`swa-goodsort-prod`) | `eastasia` (`rg-goodsort-prod`) | Keep `eastasia` control plane (SWA has no `australiaeast` region; CDN serves AU POPs) |

## Offline Validation

```bash
az bicep build --file infra/main.bicep --outfile /tmp/goodsort-main.json
az bicep lint --file infra/main.bicep
```

Strict linter rules live in `infra/bicepconfig.json`.

## Zero-Downtime `australiaeast` Cutover

1. **Preview (read-only):** Run the manual GitHub workflow `.github/workflows/infra-whatif.yml` (never runs `az deployment group create`).
2. **Create resource group:** Create `rg-goodsort-au-prod` in `australiaeast`.
3. **Bootstrap compute + Key Vault + ACR (Owner / User Access Admin):**
   Deploy `infra/main.bicep` with `containerImage` set explicitly (bootstrap placeholder only on the very first empty deploy; pass the active `api:<sha>` on every redeploy so the live image is never reverted), `deployRoleAssignments=true`, `useKeyVaultSecrets=false`, and `deploySql=false`, `deployOpenAi=false`, `deployAcs=false`, `deploySwa=false` so live services remain untouched.
4. **Seed Key Vault secrets:**
   Populate `jwt-secret`, `goodsortdb-connection-string` (pointing at existing `australiaeast` `goodsort-prod-sql`), `acs-connection-string` (pointing at `goodsort-comm`), and `azure-openai-key` (from `oai-goodsort-prod`). Add `pact-vision-api-key` if `pactVisionUrl` is set.
5. **Wire Key Vault references:**
   Re-deploy `infra/main.bicep` with `useKeyVaultSecrets=true` and `openAiEndpoint` set to the `oai-goodsort-prod` endpoint.
6. **Verify & cut over:**
   Push the API image to the new AU ACR, run `goodsort-db-migrate`, verify `/api/health` and `/api/version` on the new AU FQDN, then update `AZURE_RESOURCE_GROUP`, `AZURE_CONTAINER_APP_NAME`, and `NEXT_PUBLIC_API_URL` (and migrate DNS only if cutting over SWA).
7. **Decommission legacy `eastasia` compute:** Only after 7 days of clean AU traffic and verified backups.
