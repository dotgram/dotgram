using System;
using System.Runtime.CompilerServices;

using DotGram.Grammar;

namespace DotGram.Tests;

/// <summary>
/// Forces line blocks on (<see cref="GrammarOptions.LineBlocks"/>) for every compilation a test
/// assembly makes, where the run asks for it with <c>DOTGRAM_TEST_LINE_BLOCKS=1</c>. One file, compiled
/// into every test assembly (each links it), so that each has its own module initializer.
/// </summary>
/// <remarks>
/// The tests make their option objects in many places; each starts from
/// <see cref="GrammarOptions.LineBlocksByDefault"/>, so setting that once, before any test runs, reaches
/// them all, the generator driven in process among them. It does not reach the grammars generated when a test
/// project was built: the variable is read here, by the test assembly, and never by the generator.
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
