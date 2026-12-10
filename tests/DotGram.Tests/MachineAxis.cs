using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Plan;

namespace DotGram.Tests;

/// <summary>
/// Which machine a build is read by. A publication simple enough to be lowered is read by the flat machine whatever
/// was asked for, methods or the engine, so a comparison of the two over such a shape compares the flat machine with
/// itself. The tests that hold the machines to one another build their engine with nothing lowered, and say which
/// machines they reached.
/// </summary>
static class MachineAxis
{
	/// <summary>
	/// The machines that read what <paramref name="result"/> publishes, by the names the trace gives them: <c>flat</c>,
	/// <c>methods</c> or <c>engine</c>, each once, in that order of the alphabet.
	/// </summary>
	public static string[] Machines(GramCompilation result)
	{
		return
		[
			.. result.Plan!.Machines
				.Where(static one => one.Publications.Count > 0)
				.Select(static one => one.Strategy switch
				{
					ReadingStrategy.Flat   => "flat",
					ReadingStrategy.Reader => "methods",
					_                      => "engine",
				})
				.Distinct()
				.Order(StringComparer.Ordinal),
		];
	}

	/// <summary>
	/// <paramref name="grammar"/> compiled with <paramref name="options"/>, its publications lowered to the flat machine
	/// only where <paramref name="lowers"/> says so.
	/// </summary>
	public static GramCompilation Compile(string grammar, GramCompilerOptions options, bool lowers)
	{
		CSharpEmitter.LoweringDisabledForTesting = !lowers;

		try
		{
			return GramCompiler.Compile(grammar, options);
		}
		finally
		{
			CSharpEmitter.LoweringDisabledForTesting = false;
		}
	}
}
