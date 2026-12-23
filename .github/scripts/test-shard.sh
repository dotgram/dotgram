#!/usr/bin/env bash
# Runs one shard of a test project's classes: test-shard.sh <project.csproj> <index> <count> [dotnet test options...]
#
# The classes come from the built assembly itself (xUnit's -list classes), so a class added tomorrow is in a shard
# without anyone listing it, and every class is in exactly one. They are dealt out heaviest first, each to the shard
# with the least weight so far; a class's weight is its seconds in test-shard-weights.txt, measured on a push-depth
# run, and a class the file does not name weighs as a light one. The file only balances the shards: a stale or
# missing line moves a class to another shard and changes nothing about what runs.
#
# A class's tests run one after another, so a shard is never shorter than its heaviest class.
set -euo pipefail

project=$1
index=$2
count=$3
shift 3

name=$(basename "$project" .csproj)
assembly=".build/bin/$name/release/$name"
weights="$(dirname "$0")/test-shard-weights.txt"

# The listing is the runner's banner, then one class a line. Only the banner, blank lines and colour codes are left
# out; any other line that is not a class name stops the run, rather than leaving that class out of every shard.
listing=$("$assembly" -list classes | sed 's/\x1b\[[0-9;]*m//g' | tr -d '\r')
classes=$(printf '%s\n' "$listing" | grep -vE '^(xUnit\.net .*Runner.*|[[:space:]]*)$' || true)
strange=$(printf '%s\n' "$classes" | grep -vE '^[A-Za-z_][A-Za-z0-9_.+]*$' || true)

[ -z "$strange" ] || { printf '::error::%s listed a line that is no class name test-shard.sh can deal out: %s\n' "$assembly" "$strange"; exit 1; }
[ -n "$classes" ] || { echo "::error::$assembly listed no test classes"; exit 1; }

mine=$(
  printf '%s\n' "$classes" |
  LC_ALL=C awk -v index_="$index" -v count="$count" -v weights="$weights" '
    BEGIN {
      while ((getline line < weights) > 0) {
        sub(/\r$/, "", line)
        if (line !~ /^#/ && split(line, field, " ") == 2)
          weight[field[1]] = field[2] + 0
      }
    }
    { name[NR] = $0; w[NR] = ($0 in weight) ? weight[$0] : 5 }
    END {
      n = NR
      # Heaviest first, then by name, so that the deal is the same on every runner.
      for (i = 1; i <= n; i++) order[i] = i
      for (i = 2; i <= n; i++)
        for (j = i; j > 1 && (w[order[j]] > w[order[j - 1]] || (w[order[j]] == w[order[j - 1]] && name[order[j]] < name[order[j - 1]])); j--)
        {
          t = order[j]; order[j] = order[j - 1]; order[j - 1] = t
        }
      for (s = 1; s <= count; s++) load[s] = 0
      for (i = 1; i <= n; i++)
      {
        best = 1
        for (s = 2; s <= count; s++) if (load[s] < load[best]) best = s
        load[best] += w[order[i]]
        if (best == index_) print name[order[i]]
      }
      for (s = 1; s <= count; s++) printf "shard %d of %d: %d weighted seconds\n", s, count, load[s] > "/dev/stderr"
    }'
)

[ -n "$mine" ] || { echo "::error::shard $index of $count of $name has no class"; exit 1; }

echo "Shard $index of $count of $name: $(printf '%s\n' "$mine" | wc -l) classes"

filters=()

while IFS= read -r class; do
  filters+=(--filter-class "$class")
done <<< "$mine"

dotnet test --project "$project" --no-build --configuration Release "${filters[@]}" "$@"
