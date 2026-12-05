#!/usr/bin/env bash
# The CI job's own step 1: for each shipped package plus examples/DotGram.Examples, a clean
# `-t:Rebuild -p:EmitCompilerGeneratedFiles=true`, one project at a time -- the analyzer project
# (src/DotGram) races if built concurrently in one worktree by more than one of these. Also
# builds with -warnaserror -p:DotGramAnalyzeGenerated=true, so this same rebuild validates our
# own in-build analyzer (tools/DotGram.GeneratedAnalyzers' DGA001/DGA003/DGA004) too: there is
# no separate "ordinary build with the property on" step, since these six projects are the
# only ones that reference the analyzer at all, and this script was already rebuilding them.
#
# Usage: emit.sh <repository-root> <scratch-emit-dir>
set -euo pipefail

if [ $# -ne 2 ]; then echo "usage: emit.sh <repository-root> <scratch-emit-dir>" >&2; exit 2; fi

ROOT=$(cd "$1" && pwd)
SCRATCH=$(mkdir -p "$2" && cd "$2" && pwd)

# From the repository, so that its global.json chooses the SDK, as it does on CI, wherever this is
# called from.
cd "$ROOT"

declare -A PROJECTS=(
	[Sql]="src/DotGram.Sql/DotGram.Sql.csproj"
	[Web]="src/DotGram.Web/DotGram.Web.csproj"
	[Finance]="src/DotGram.Finance/DotGram.Finance.csproj"
	[ExpressionLanguage]="src/DotGram.ExpressionLanguage/DotGram.ExpressionLanguage.csproj"
	[QueryLanguage]="src/DotGram.QueryLanguage/DotGram.QueryLanguage.csproj"
	[Examples]="examples/DotGram.Examples/DotGram.Examples.csproj"
)

# One target framework at a time, each into a folder of its own: built together, the frameworks
# write one path at once, and a generated file may differ between them (an attribute only one of
# them has), so two writers of it leave a file that is neither. The analysis compiles for net10.0
# and takes that framework's files; the others are built for the analyzer's checks alone.
for pkg in Sql Web Finance ExpressionLanguage QueryLanguage Examples; do
	proj="$ROOT/${PROJECTS[$pkg]}"
	out="$SCRATCH/$pkg/gen"
	frameworks=$(dotnet msbuild "$proj" -getProperty:TargetFrameworks -nodeReuse:false)
	frameworks=${frameworks:-$(dotnet msbuild "$proj" -getProperty:TargetFramework -nodeReuse:false)}
	rm -rf "$out" "$SCRATCH/$pkg/frameworks"

	for framework in ${frameworks//;/ }; do
		echo "== emit: $pkg ($proj, $framework) =="
		dotnet build "$proj" -c Release -f "$framework" -t:Rebuild -warnaserror \
			-p:EmitCompilerGeneratedFiles=true \
			-p:CompilerGeneratedFilesOutputPath="$SCRATCH/$pkg/frameworks/$framework" \
			-p:DotGramAnalyzeGenerated=true \
			-nodeReuse:false
	done

	mv "$SCRATCH/$pkg/frameworks/net10.0" "$out"
done
