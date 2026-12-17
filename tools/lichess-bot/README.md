# Zanak Lichess Bot (`zanak-bot`)

Containerized [`lichess-bot`](https://github.com/lichess-bot-devs/lichess-bot) runner for **Zanak** and **Anak**, ready for local Docker or **Azure Container Apps (ACA)** in Workload Profiles (Consumption) mode via **Bicep**.

> [!IMPORTANT]
> Never commit your `LICHESS_BOT_TOKEN` to git. Always pass it at runtime via environment variables (or Bicep `@secure()` parameters / ACA secrets in Azure).

---

## Files

- [`Dockerfile`](Dockerfile) — Multi-stage build: compiles `src/Zanak/Zanak.csproj` (or `src/Anak.Protocol/Anak.Protocol.csproj` with `--build-arg ENGINE=anak`) for `linux-x64` on `.NET 11` and packages it with `lichess-bot`, `networks/*.nnue`, `syzygy/`, and `book.bin`.
- [`config.yml.template`](config.yml.template) — `lichess-bot` configuration tuned for Zanak (`ponder: false`, `Threads: 2`, `Hash: 512`, PolyGlot `rodent.bin` + `book.bin` with `uniform_random` selection up to 6 moves, Syzygy 3–4 piece tablebases).
- [`config.anak.yml.template`](config.anak.yml.template) — `lichess-bot` configuration tuned for Anak (`ponder: true`, `Threads: 2`, `Hash: 512`, `OwnBook: true`, Syzygy 3–4 piece tablebases).
- [`entrypoint.sh`](entrypoint.sh) — Injects `LICHESS_BOT_TOKEN` into `config.yml` at startup and launches `lichess-bot.py`.
- [`aca.bicep`](aca.bicep) — Bicep template provisioning a Log Analytics workspace, an ACA Managed Environment in Workload Profiles mode (`Consumption`), and single-replica always-on Container Apps (`minReplicas: 1`, `maxReplicas: 1`, no ingress).
- [`aca.bicepparam`](aca.bicepparam) — Bicep parameter file configured in `mode: 'stack'` (`lichess-bots-stack`) defining both `zanak-lichess-bot` and `anak-lichess-bot`, reading `ZANAK_LICHESS_TOKEN` / `ANAK_LICHESS_TOKEN` via `externalInput('sys.envVar', ...)`.
- [`bicepconfig.json`](bicepconfig.json) — Enables the `deployCommands` experimental feature for `bicep deploy`.
- [`deploy-aca.ps1`](deploy-aca.ps1) — One-command Azure deployment using local Docker build + push (or ACR Tasks with `-RemoteBuild`) + `bicep deploy aca.bicepparam`.
- [`deploy-aci.ps1`](deploy-aci.ps1) — Legacy Azure Container Instances (ACI) deployment script (retained for reference; ACA Workload Profiles is recommended for 24/7 hosting).

---

## 1. Run Locally with Docker

From the **repository root**:

```powershell
# Build the image
docker build -f tools/lichess-bot/Dockerfile -t zanak-lichess-bot .

# Run the bot (pass token via env var)
docker run --rm -it `
  -e LICHESS_BOT_TOKEN="YOUR_TOKEN_HERE" `
  zanak-lichess-bot
```

---

## 2. Deploy to Azure Container Apps (ACA Workload Profiles) via `bicep deploy` (Stack Mode)

By default, `deploy-aca.ps1` builds the images locally with Docker Desktop and pushes to ACR (to avoid ACR Tasks compute costs), then runs `bicep deploy` to deploy the Azure Deployment Stack (`lichess-bots-stack`) into a Workload Profiles (`Consumption`) environment.

1. Log in to Azure:
   ```powershell
   az login
   ```
2. Run the deployment script (reads `ZANAK_LICHESS_TOKEN` and `ANAK_LICHESS_TOKEN` from `.env` or environment variables):
   ```powershell
   .\tools\lichess-bot\deploy-aca.ps1 `
       -ResourceGroup "rg-bicepbrainbite-10-6" `
       -AcrName "zanakbotacrla01"
   ```
   (Pass `-Engine "zanak"` or `-Engine "anak"` to rebuild only one engine image, `-RemoteBuild` to build in ACR instead of local Docker, or `-SkipBuild` to reuse existing ACR images.)

   Or deploy directly with `bicep deploy` once `ZANAK_LICHESS_TOKEN` and `ANAK_LICHESS_TOKEN` are set in your environment:
   ```powershell
   bicep deploy tools/lichess-bot/aca.bicepparam
   ```

3. Check deployment stack status:
   ```powershell
   az stack group show --resource-group rg-bicepbrainbite-10-6 --name lichess-bots-stack --output table
   ```

---

## 3. Tuning Notes

- **CPU & Threads:** `config.yml.template` and `config.anak.yml.template` default to `Threads: 2` and `concurrency: 1`, matching `-Cpu "2.0" -Memory "4Gi"` on ACA Consumption. For a lower-cost tier, deploy with `-Cpu "1.0" -Memory "2Gi"` and set `Threads: 1` in the template.
- **Matchmaking:** `allow_matchmaking` is `false` by default (it accepts incoming challenges). Set it to `true` in `config.yml.template` if you want `zanak-bot` to actively seek games on Lichess.
