#!/usr/bin/env bash
# The target runtimes' own tests: the JavaScript runtime under node's test runner, its .d.ts checked by
# tsc through a plain-JavaScript consumer, the C runtime built with every warning an error and the
# sanitizers on (threads asking one match at once under the thread sanitizer), and the C header compiled as C++ too, as a C++ wrapper will include it. Needs node 22
# and gcc/g++; CI runs it in the ir-prototype job, on every push that touches it and every night.
#
#     [DOTGRAM_TSC=<typescript>/bin/tsc] tests/Targets/run.sh
#
# DOTGRAM_TSC names tsc's script, which node runs: CI fetches a pinned typescript by its hash and sets
# it, and sets DOTGRAM_TSC_REQUIRED=1 so that a missing tsc fails; without it the tsc check is skipped.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
c="$root/src/DotGram/Targets/C"
out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT

node --test "$here/JavaScript/runtime.test.js"

if [ -n "${DOTGRAM_TSC:-}" ]; then
	node "$DOTGRAM_TSC" -p "$here/JavaScript/tsconfig.json"
	echo "runtime.d.ts: the consumer type-checks"
elif [ -n "${DOTGRAM_TSC_REQUIRED:-}" ]; then
	echo "DOTGRAM_TSC is not set, and the tsc check is required" >&2
	exit 1
else
	echo "runtime.d.ts: skipped, no DOTGRAM_TSC"
fi

flags=(-std=c11 -Wall -Wextra -Wpedantic -Wconversion -Wshadow -Werror -g -O1 -fsanitize=address,undefined -fno-sanitize-recover=all)

gcc "${flags[@]}" -I "$c" -o "$out/runtime_test" "$here/C/runtime_test.c" "$c/dotgram.c"
"$out/runtime_test" "$here/refusal-words.txt"

gcc -std=c11 -Wall -Wextra -Wpedantic -Werror -g -O1 -fsanitize=thread -I "$c" -o "$out/threads_test" "$here/C/threads_test.c" "$c/dotgram.c" -lpthread
"$out/threads_test"

printf '#include "dotgram.h"\nint main() { dotgram_match_free(nullptr); return 0; }\n' > "$out/header.cpp"
g++ -std=c++17 -Wall -Wextra -Wpedantic -Werror -I "$c" -c -o "$out/header.o" "$out/header.cpp"
echo "the C header compiles as C++17"
