using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The cap on the ties where the grammar is built to be large: a choice of two to the thirteen copies,
/// each refused over the ties of the others. Compiling and reading it takes minutes, so it is here and
/// not with the fast tests (<c>RefusalTiesTests</c>).
/// </summary>
static class RefusalTiesCap
{
	/// <summary>
	/// Past the cap the same choice whose widest group is a call refused over the ties ends "among others",
	/// in every form, the same on two readings, and the list stays within the cap and its mark. Below it
	/// (12 levels) the engine's text is what it was. The direct readers say the refusal by the rule, the <c>'a'*</c>
	/// that ran into the <c>'?'</c> as well; each way is a record of their own, so they reach their recorder's cap
	/// sooner, at both sizes, and say so.
	/// </summary>
	public static void Run(int levels)
	{
		var want = levels < 13
			? new Dictionary<string, string>
			{
				["engine"]    = "Expected 'b', 'c', 'd', ['0'..'9' | 'e'..'z'], 'q', 'r', Wide or '!'.",
				["tape"]      = "Expected 'a', 'b', 'c' or 'd', among others.",
				["immediate"] = "Expected 'a', 'b', 'c' or 'd', among others.",
			}
			: new Dictionary<string, string>
			{
				["engine"]    = "Expected 'b', 'c' or 'd', among others.",
				["tape"]      = "Expected 'a', 'b', 'c' or 'd', among others.",
				["immediate"] = "Expected 'a', 'b', 'c' or 'd', among others.",
			};

		foreach (var (name, direct, carrier) in TieShapes.Renderings)
		{
			var parser = TieShapes.Grammar(TieShapes.Dispatch(levels), direct, carrier);
			var first  = TieShapes.Ask(parser, "TryParseStart", "aaa?");

			Assert.True(first.Tied <= first.Cap + 1, $"{name}: {first.Tied} sets tied");
			Assert.True(want[name] == first.Said, $"{name}: {first.Said}");
			Assert.Equal(first, TieShapes.Ask(parser, "TryParseStart", "aaa?"));
		}
	}
}

/// <inheritdoc cref="RefusalTiesCap.Run"/>
/// <remarks>Below the cap; a class of its own, the next beside it, since a class's cases run one after another and each takes minutes.</remarks>
public sealed class RefusalTiesCapTests
{
	[Fact]
	public void A_call_refused_over_a_long_list_of_ties_is_cut_at_the_cap_and_not_before()
	{
		RefusalTiesCap.Run(12);
	}
}

/// <inheritdoc cref="RefusalTiesCap.Run"/>
/// <remarks>Past the cap.</remarks>
public sealed class RefusalTiesPastCapTests
{
	[Fact]
	public void A_call_refused_over_a_long_list_of_ties_is_cut_at_the_cap_and_not_before()
	{
		RefusalTiesCap.Run(13);
	}
}
