#!/data/data/com.termux/files/usr/bin/bash
# Termux helper: wait for the latest "Build and test" run, download its logs/results and print the summary.
# Needs: pkg install gh && gh auth login   (run inside your cloned repository)
set -e
RUN_ID=$(gh run list --workflow build-and-test.yml --limit 1 --json databaseId --jq '.[0].databaseId')
echo "Watching run $RUN_ID ..."
gh run watch "$RUN_ID" --exit-status || echo "(run finished with a failure - see summary below)"
rm -rf ci-results
gh run download "$RUN_ID" -n build-logs-and-test-results -D ci-results
echo
cat ci-results/SUMMARY.md
echo
echo "Full logs are in ./ci-results/logs and ./ci-results/test-results"
