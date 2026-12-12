# Local Supabase inside Factory jobs (Sysbox)

Step-by-step setup so that build and acceptance jobs can run a real local Supabase (`supabase start`) inside their own container. Written for ReceiptManager (PROJ-1), but the Factory part is generic.

**How it works:** the server gets the [Sysbox](https://github.com/nestybox/sysbox) container runtime. Jobs with Docker enabled run under Sysbox and start their own Docker daemon inside the job container. The project's `services` command (new key in `.factory/setup.json`) then starts Supabase in there. Every job gets its own isolated Supabase built from its own branch's `supabase/config.jsonc`; nothing is shared with the server's Docker, and the job never gets the server's Docker socket.

**What changes where**

| Where | Change |
| --- | --- |
| Server | Install Sysbox; config: `dockerInJobs`, `maxParallel: 1`, `containerMemory: "5g"` |
| `software-factory` fork | Job image with a Docker engine, start script, entrypoint runs `services`, runner adds the Sysbox runtime, Supabase stack pack allows real tests |
| `ReceiptManager` | `services` entry in `.factory/setup.json` and `scripts/factory-services.sh` |

Do the parts in order: A (server) → B (fork) → C (ReceiptManager) → D (deploy and test) → E (answer the Factory).

---

## Part A: install Sysbox on the server

All commands as `root` on the Factory server (`ssh root@<server-ip>`).

**A1. Check the starting point.**

```bash
lsb_release -ds          # expect Ubuntu 24.04
uname -m                 # expect x86_64
docker version --format '{{.Server.Version}}'
df -h /var/lib/docker    # at least 15 GB free (Supabase images live in a cache volume)
free -h                  # 8 GB RAM is enough for one job at a time
```

**A2. Stop the Factory and every container.** The Sysbox installer restarts Docker and refuses to install while containers are running.

```bash
systemctl stop software-factory
docker ps --format '{{.Names}}'          # sf-caddy, previews, possibly a running job
docker stop $(docker ps -q)
docker rm $(docker ps -aq)               # the installer also refuses stopped containers; sf-caddy and previews are recreated by the runner
```

Wait until no job is running. Check this first with `docker ps`; a job you stop mid-run ends as "failed" and needs a comment on its issue to retry.

**A3. Install Sysbox CE.** Take the newest release from https://github.com/nestybox/sysbox/releases and check that its notes list Ubuntu 24.04. Replace the version below with that release.

```bash
cd /tmp
SYSBOX_VERSION=0.7.2   # newest version from the releases page
wget "https://github.com/nestybox/sysbox/releases/download/v${SYSBOX_VERSION}/sysbox-ce_${SYSBOX_VERSION}.linux_amd64.deb"
apt-get install -y jq "./sysbox-ce_${SYSBOX_VERSION}.linux_amd64.deb"
```

**A4. Check that Sysbox works.**

```bash
systemctl status sysbox --no-pager | head -5        # active (running)
docker info --format '{{json .Runtimes}}' | jq 'keys'   # contains "sysbox-runc"
docker run --rm --runtime=sysbox-runc alpine echo ok    # prints ok
```

Docker inside Docker, the thing the jobs will do:

```bash
docker run --rm --runtime=sysbox-runc -e DOCKER_HOST=unix:///var/run/docker.sock docker:dind sh -c \
  'dockerd >/tmp/d.log 2>&1 & for i in $(seq 30); do docker info >/dev/null 2>&1 && break; sleep 1; done; docker run --rm hello-world'
```

You should see "Hello from Docker!". If not, stop here: Parts B to D depend on it.

**A5. Bring the rest back up.**

```bash
# Nothing to do: the runner recreates sf-caddy and the previews when it starts (Part D).
```

Leave the Factory stopped until Part D.

---

## Part B: changes to the `software-factory` fork

On your machine, in your clone of the fork, on a new branch (for example `feat/docker-in-jobs`). Merge it into `main` when done, because the server's `factory-rollout` pulls `main`.

**B1. `image/Dockerfile`:** install a Docker engine. Insert this block **before** `USER pwuser` (for example right after the GitHub CLI block):

```dockerfile
# Docker engine for jobs that run local services (e.g. Supabase). Only usable when the
# runner starts the job under the Sysbox runtime (config: dockerInJobs).
RUN install -m 0755 -d /etc/apt/keyrings \
 && curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc \
 && chmod a+r /etc/apt/keyrings/docker.asc \
 && echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $(. /etc/os-release && echo "$VERSION_CODENAME") stable" > /etc/apt/sources.list.d/docker.list \
 && apt-get update -qq \
 && apt-get install -y -qq --no-install-recommends docker-ce docker-ce-cli containerd.io iptables sudo \
 && rm -rf /var/lib/apt/lists/* \
 && usermod -aG docker pwuser \
 && echo 'pwuser ALL=(root) NOPASSWD: /usr/local/bin/factory-start-docker' > /etc/sudoers.d/factory-docker \
 && chmod 0440 /etc/sudoers.d/factory-docker
```

`pwuser` may run exactly one command as root: the start script from B2. Through the `docker` group it can then use Docker inside its own container. Under Sysbox that is root inside a user namespace, not root on the server.

**B2. New file `image/bin/factory-start-docker`:** starts the Docker daemon inside the job. The existing `chmod +x /usr/local/bin/factory-*` in the Dockerfile makes it executable.

```bash
#!/usr/bin/env bash
# Starts the Docker daemon inside a job container. Only works under the Sysbox runtime.
# Called by entrypoint.sh via sudo (see /etc/sudoers.d/factory-docker).
set -euo pipefail
if docker info >/dev/null 2>&1; then exit 0; fi
dockerd >/var/log/dockerd.log 2>&1 &
for _ in $(seq 1 60); do
  if docker info >/dev/null 2>&1; then exit 0; fi
  sleep 1
done
echo "dockerd did not start within 60 s:" >&2
tail -n 30 /var/log/dockerd.log >&2
exit 1
```

**B3. `image/entrypoint.sh`:** run the project's `services` command. Insert this block right **after** the "Abhängigkeiten installieren" block (after its closing `fi`) and **before** `export FACTORY_DEFAULT_BRANCH=...`:

```bash
# Local services (e.g. Supabase) for build and acceptance, only when the runner enabled Docker.
# The services command may write KEY=value lines to /work/services.env; they are exported for the agent.
if [ "$PHASE" != "check" ] && [ "${FACTORY_DOCKER:-0}" = "1" ] && [ -f .factory/setup.json ]; then
  SERVICES=$(jq -r '.services // empty' .factory/setup.json)
  if [ -n "$SERVICES" ]; then
    log "Starte Docker und Dienste: $SERVICES"
    if sudo -n /usr/local/bin/factory-start-docker > /work/services.log 2>&1 \
       && bash -lc "$SERVICES" >> /work/services.log 2>&1; then
      if [ -f /work/services.env ]; then set -a; . /work/services.env; set +a; fi
      log "Dienste laufen"
    else
      log "Dienste konnten nicht starten (siehe /work/services.log), der Agent kümmert sich"
    fi
  fi
fi
```

The exported variables reach Claude Code and everything it runs, including `factory-verify`.

**B4. `runner/main.ts`:** start build and acceptance jobs under Sysbox.

1. In `type Config`, add after `containerMemory: string;`:

   ```ts
   /** Build and acceptance jobs get their own Docker daemon (Sysbox runtime required on the server). Needs maxParallel 1. */
   dockerInJobs?: boolean;
   ```

2. In the function that starts a job (the `docker run -d --name ...` call with `...agentLimits(cfg)`), add the Docker arguments. Directly before `await docker(["rm", "-f", name])...`:

   ```ts
   // One cache volume for the inner Docker's images (Supabase ~2 GB). Only one job may use it at a time,
   // which maxParallel: 1 guarantees (checked at startup).
   const dockerArgs = cfg.dockerInJobs && phase !== "check"
     ? ["--runtime", "sysbox-runc", "-e", "FACTORY_DOCKER=1", "-v", "sf-dind-cache:/var/lib/docker"]
     : [];
   ```

   and in the `docker run` argument list, after `...agentLimits(cfg),`:

   ```ts
   ...dockerArgs,
   ```

3. At startup, next to the existing checks for `CLAUDE_CODE_OAUTH_TOKEN` / `ANTHROPIC_API_KEY`, refuse a configuration that would share the cache volume:

   ```ts
   if (cfg.dockerInJobs && cfg.maxParallel !== 1) {
     console.error("dockerInJobs braucht maxParallel: 1 (der Docker-Cache darf nur von einem Job gleichzeitig benutzt werden).");
     process.exit(1);
   }
   ```

   Use the same `cfg` variable and exit style the surrounding code uses.

4. Run the runner tests: `node --test runner/main.test.ts`.

**B5. `workflows/starter-kit/stacks/supabase.md`:** replace the section `## Tests in der Factory` with:

```markdown
## Tests in der Factory
- **Läuft im Job eine lokale Supabase** (gestartet über `services` in `.factory/setup.json`, erkennbar an gesetzter `NEXT_PUBLIC_SUPABASE_URL` und `/work/services.log`): Migrationen lokal mit `pnpm exec supabase db reset` anwenden und Integrationstests gegen genau diese lokale Instanz schreiben und ausführen (RLS, Trigger, Auth-Hooks, Storage, E-Mails über Mailpit). Nie gegen Cloud-Projekte, nie mit Produktions-Zugangsdaten. Läuft sie nicht, obwohl `services` gesetzt ist: `/work/services.log` lesen und das Problem melden, statt zu mocken.
- **Ohne lokale Supabase:** Supabase-Client in Tests mocken, Migrationen als Datei prüfen (Syntax, RLS vorhanden) und im PR deutlich vermerken, dass das Datenbankverhalten ungeprüft ist.
- Im PR vermerken, welche Migrationen beim Merge angewendet werden müssen.
```

**B6.** Commit, push, merge into `main` of the fork.

---

## Part C: changes to ReceiptManager

On `main` (the Factory reads `.factory/setup.json` from the job's branch, which starts from `main`).

**C1. New file `scripts/factory-services.sh`:**

```bash
#!/usr/bin/env bash
# Factory jobs: starts the local Supabase and exposes its URL and keys (local stack only,
# never cloud credentials). Writes apps/web/.env.local for the app and /work/services.env
# for the agent's environment.
set -euo pipefail

pnpm exec supabase start -x studio,postgres-meta,edge-runtime,logflare,vector,imgproxy,realtime,supavisor

STATUS=$(pnpm exec supabase status -o json 2>/dev/null)
read_key() { jq -r "$1 // empty" <<<"$STATUS"; }
API_URL=$(read_key '.API_URL')
PUBLISHABLE_KEY=$(read_key '.PUBLISHABLE_KEY // .ANON_KEY')
SECRET_KEY=$(read_key '.SECRET_KEY // .SERVICE_ROLE_KEY')
DB_URL=$(read_key '.DB_URL')
MAILPIT_URL=$(read_key '.MAILPIT_URL // .INBUCKET_URL')

for v in API_URL PUBLISHABLE_KEY SECRET_KEY DB_URL MAILPIT_URL; do
  if [ -z "${!v}" ]; then
    echo "supabase status did not report $v. Status keys: $(jq -r 'keys | join(", ")' <<<"$STATUS")" >&2
    exit 1
  fi
done

cat > apps/web/.env.local <<EOF
NEXT_PUBLIC_SUPABASE_URL=$API_URL
NEXT_PUBLIC_SUPABASE_PUBLISHABLE_KEY=$PUBLISHABLE_KEY
EOF

cat > "${FACTORY_WORK:-/work}/services.env" <<EOF
NEXT_PUBLIC_SUPABASE_URL=$API_URL
NEXT_PUBLIC_SUPABASE_PUBLISHABLE_KEY=$PUBLISHABLE_KEY
SUPABASE_SECRET_KEY=$SECRET_KEY
SUPABASE_DB_URL=$DB_URL
MAILPIT_URL=$MAILPIT_URL
EOF

echo "Local Supabase is running at $API_URL (Mailpit: $MAILPIT_URL)"
```

The secret key is the local stack's key, the same for every local Supabase. Integration tests need it to create test accounts. It is never a production key.

**C2. `.factory/setup.json`:** add the `services` key:

```json
"services": "bash scripts/factory-services.sh",
```

**C3.** Commit on `main` as `chore(setup): start local Supabase in Factory jobs` and push.

---

## Part D: deploy and test on the server

**D1. Factory configuration** in `/etc/software-factory/config.json`:

```bash
cd /etc/software-factory
jq '.dockerInJobs = true | .maxParallel = 1 | .containerMemory = "5g"' config.json > config.json.new \
  && mv config.json.new config.json && chmod 600 config.json
jq '{dockerInJobs, maxParallel, containerMemory}' config.json
```

5 GB per job: minimal Supabase (~1.5 GB), Next.js, Chromium and Claude Code. With 8 GB RAM, only one job at a time fits.

**D2. Pull the fork and rebuild the job image.** `factory-rollout` pulls `main`, rebuilds the image and restarts the Factory, so stop it again right after to test first:

```bash
factory-rollout
systemctl stop software-factory
```

**D3. Test the job image by hand**, the same way the runner starts it, before any real job:

```bash
docker run --rm -it --runtime=sysbox-runc -e FACTORY_DOCKER=1 \
  -v sf-dind-cache:/var/lib/docker --memory 5g --memory-swap 5g \
  --entrypoint bash software-factory-job:latest
```

Inside the container:

```bash
sudo -n /usr/local/bin/factory-start-docker && docker run --rm hello-world
cd /tmp && git clone --depth 1 https://github.com/RonnyKuhn/ReceiptManager.git && cd ReceiptManager
```

If the repo is private, `git clone` needs a login: run `gh auth login` in the container first, or test with a temporary token in `GH_TOKEN` and `gh repo clone`.

```bash
pnpm install --frozen-lockfile
FACTORY_WORK=/tmp bash scripts/factory-services.sh
cat /tmp/services.env | cut -c1-60
curl -s "$(grep ^NEXT_PUBLIC_SUPABASE_URL /tmp/services.env | cut -d= -f2)/auth/v1/health"
pnpm test
exit
```

Expected: Supabase starts (the first time takes a few minutes while it downloads images into `sf-dind-cache`), `services.env` has five values, the health check returns JSON, the tests pass.

**D4. Start the Factory.**

```bash
systemctl start software-factory
journalctl -u software-factory -f
```

---

## Part E: answer the Factory

Once D3 worked, reply on issue #5:

> A, ready

The Factory continues with PROJ-1. During the build job, `/var/lib/software-factory/jobs/RonnyKuhn__ReceiptManager__5/services.log` on the server shows whether Supabase started.

---

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| Sysbox install says containers are running | A2 was skipped: `docker stop $(docker ps -q)` |
| `unknown or invalid runtime name: sysbox-runc` | Sysbox not installed or Docker not restarted: `systemctl restart sysbox docker` |
| `dockerd did not start` in `services.log` | Job not running under Sysbox. Check `dockerInJobs: true` and the runner change from B4 |
| Runner exits at start: "dockerInJobs braucht maxParallel: 1" | Set `maxParallel` to 1 (D1) |
| `supabase start` killed or very slow | Memory too low: `containerMemory` at least `"5g"` |
| `services.log`: "did not report …" | The Supabase CLI changed its status key names. Adjust the `jq` names in `scripts/factory-services.sh` to the keys the message lists |
| Disk fills up | Images pile up in the cache volume. With the Factory stopped: `docker volume rm sf-dind-cache` (the next job downloads them again) |

**Going back:** set `dockerInJobs` to `false`. Jobs then run as before, without Docker, and the stack pack falls back to mocking.
