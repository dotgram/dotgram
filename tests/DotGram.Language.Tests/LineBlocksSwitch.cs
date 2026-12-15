using System;
using System.Runtime.CompilerServices;

using DotGram.Grammar;

namespace DotGram.Language.Tests;

/// <summary>
/// Forces line blocks on (<see cref="GrammarOptions.LineBlocks"/>) for every compilation this test
/// assembly makes, where the run asks for it with <c>DOTGRAM_TEST_LINE_BLOCKS=1</c>.
/// </summary>
/// <remarks>
/// The tests make their option objects in many places; each starts from
/// <see cref="GrammarOptions.LineBlocksByDefault"/>, so setting that once, before any test runs, reaches
/// them all made through the copy of the compiler this assembly compiles from the shared sources (the
/// generator it also references, under an alias, keeps its own default). It does not reach the grammars
/// generated when this project was built: the variable is read here, by the test assembly, and never by the
/// generator.
/// </remarks>
static class LineBlocksSwitch
{
	[ModuleInitializer]
	internal static void Read()
	{
		if (Environment.GetEnvironmentVariable("DOTGRAM_TEST_LINE_BLOCKS") == "1")
			GrammarOptions.LineBlocksByDefault = true;
	}
}
