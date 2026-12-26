using System;
using System.Globalization;
using System.Text;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The generator over a precedence table written as a tower of left-recursive rules, one rule a level down to a primary
/// that brackets the top again, held to a polynomial in its depth by a count, never by a clock: the bytes this thread
/// allocates compiling it, on a ladder of depths.
/// </summary>
/// <remarks>
/// <para>
/// Left recursion makes each level a loop: the level below read once in front of it and once inside it. Whether a
/// repetition matches one way was asked of every rule down a path, and a rule left behind on the way back up was asked
/// again by the next caller, so the rule below was asked twice from each level and the whole cycle under it walked again:
/// four times the work a level, twelve levels in minutes, sixteen never. Asked once a continuation in a walk, the tower
/// costs a few megabytes more at twenty-four levels than at four.
/// </para>
/// <para>
/// Alone, as <see cref="DiamondGrowthTests"/> is and for its reason: what this thread allocates moves with what other
/// threads hold of Roslyn's pools.
/// </para>
/// </remarks>
[Collection(typeof(GeneratorCostTests.Alone))]
public sealed class TowerGrowthTests
{
	/// <summary>
	/// A tower <paramref name="depth"/> levels deep: level <c>k</c> is <c>Lk = Lk &amp; op &amp; L(k+1) | L(k+1)</c>, an
	/// operator of its own a level, the last calling the primary, which brackets <c>L0</c> or reads digits.
	/// </summary>
	/// <param name="valued">Whether each level hands back a value, built from its operands.</param>
	static string Tower(int depth, bool valued)
	{
		var text = new StringBuilder("trivia = [' ']*\n");

		for (var level = 0; level < depth; level++)
		{
			var below = level + 1 < depth ? string.Create(CultureInfo.InvariantCulture, $"L{level + 1}") : "P";
			var sign  = (char)('a' + level);

			text.Append(valued
				? string.Create(CultureInfo.InvariantCulture, $"L{level} : @int = l: L{level} & '{sign}' & r: {below} => @(l + r) | v: {below} => @(v)\n")
				: string.Create(CultureInfo.InvariantCulture, $"L{level} = L{level} & '{sign}' & {below} | {below}\n"));
		}

		text.Append(valued
			? "P : @int = '(' & e: L0 & ')' => @(e) | d: ['0'..'9']+ => @(d.Length)\nStart : @int = e: L0 & eof => @(e)\n"
			: "P = '(' & L0 & ')' | ['0'..'9']+\nStart = L0 & eof\n");

		return text.Append("parse Start\n").ToString();
	}

	/// <summary>The bytes this thread allocates compiling a tower, which must compile without an error.</summary>
	static long CompileBytes(int depth, bool valued)
	{
		var grammar = Tower(depth, valued);
		var before  = GC.GetAllocatedBytesForCurrentThread();
		var result  = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Probe",
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});
		var bytes   = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return bytes;
	}

	/// <summary>
	/// The generator's work on a tower grows with its depth within the degree, from four levels to twenty-four. Where a
	/// rule was asked again once a path, the tower that builds no values was past it at the second rung: eight levels
	/// allocated seven times what four did, and every level after four times the one before. The valued tower was never
	/// slow, not before the fix either: its row only guards that spelling against a future regression, and it is not a
	/// test of this fix.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_tower_of_left_recursive_levels_compiles_within_the_degree(bool valued)
	{
		// Once before, so that what the first compile allocates of its own is not read as the work of the smallest.
		CompileBytes(4, valued);

		Assert.Null(DiamondGrowthTests.Climb([4, 8, 12, 16, 20, 24], depth => CompileBytes(depth, valued)));
	}
}
