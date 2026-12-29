# Running the GitHub Actions build from Android + Termux

The workflow `.github/workflows/build-and-test.yml` runs on a GitHub-hosted **windows-latest** machine with **.NET 8**.
It restores NuGet packages, builds `Meridian.sln` (Release), runs all unit tests, writes a result summary and uploads
logs + test results as the artifact **build-logs-and-test-results**. Nothing is "verified" unless that run is green.

## One-time setup
1. Create an empty GitHub repository (github.com or the GitHub mobile app). Public repos have free Actions minutes;
   private repos use your free monthly allowance (Windows minutes count double).
2. In Termux:
   ```bash
   pkg update && pkg install -y git unzip gh
   gh auth login            # choose GitHub.com, HTTPS, "Login with a web browser" (or paste a token)
   git config --global user.name  "Your Name"
   git config --global user.email "you@example.com"
   ```
3. Unzip so that `Meridian.sln` and `.github/` sit at the **repository root**, then push:
   ```bash
   unzip Meridian-v0.1.1-ci-setup.zip        # creates a folder named Meridian
   cd Meridian                               # this folder is the repo root
   git init -b main
   git add -A
   git commit -m "Meridian v0.1.1 with CI"
   git remote add origin https://github.com/<you>/<repo>.git
   git push -u origin main
   ```
   Check that `.github/workflows/build-and-test.yml` exists in the repo on github.com. It must be at the top level, not inside a subfolder.

## Run the workflow
- Automatic: every `git push` starts it.
- Manual: GitHub -> your repo -> **Actions** -> **Build and test** -> **Run workflow** -> choose `main` -> **Run workflow**.
  From Termux: `gh workflow run build-and-test.yml && sleep 5 && gh run list --limit 1`.
  (If the browser asks for desktop view on a phone, tap "Desktop site".)

## Read the result
- Open the run -> the **Summary** page shows: step outcomes, **VERIFIED** or **NOT VERIFIED**, unique build errors, failed tests.
- Download everything: bottom of the run page -> **Artifacts** -> `build-logs-and-test-results` (zip with `SUMMARY.md`, `logs/*.log`,
  `logs/*.binlog`, `test-results/*.trx`).
- From Termux (waits for the run, downloads, prints the summary): `bash scripts/termux-fetch-results.sh`
- Failed-step log only: `gh run view --log-failed`

## The fix loop
1. Run the workflow. 2. Copy the **Build errors** / **Failed tests** block from the summary (or `SUMMARY.md`) into the Claude chat
(attach the artifact zip if long). 3. Apply the returned fixes (`git pull`/replace files, commit, push). 4. Repeat until green.
Only then should feature work start.

## Common problems
- *Workflow not listed under Actions*: the `.github/workflows` folder is not at the repo root, or Actions is disabled in the repo settings.
- *Restore fails (NU1102/NU1101)*: a NuGet version in a `.csproj` does not exist; the summary shows which package.
- *Push rejected*: use `gh auth login` again, or create a fine-grained token with "Contents: read/write" and use it as the password.
