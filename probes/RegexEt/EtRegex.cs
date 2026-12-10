using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace RegexEt;

// A pattern read by Regex.gram, resolved, and compiled to one expression tree.
public sealed class EtRegex
{
	[ThreadStatic]
	static Runner? _runner;

	readonly Matcher _matcher;
	readonly int     _slots;
	readonly int     _registers;

	public int[] GroupNumbers { get; }

	public TimeSpan ParseTime   { get; }
	public TimeSpan CompileTime { get; }

	EtRegex(Matcher matcher, int slots, int registers, int[] groupNumbers, TimeSpan parse, TimeSpan compile)
	{
		_matcher     = matcher;
		_slots       = slots;
		_registers   = registers;
		GroupNumbers = groupNumbers;
		ParseTime    = parse;
		CompileTime  = compile;
	}

	public static ResolvedPattern Parse(string pattern, RegexOptions options)
	{
		return Resolver.Parse(pattern, options);
	}

	public static EtRegex Create(string pattern, RegexOptions options)
	{
		var clock    = Stopwatch.StartNew();
		var resolved = Resolver.Parse(pattern, options);
		var parse    = clock.Elapsed;
		var program  = MatcherCompiler.Compile(resolved);
		var matcher  = Emitter.Compile(program);
		var compile  = clock.Elapsed - parse;

		return new EtRegex(matcher, program.Slots, program.Registers, resolved.GroupNumbers, parse, compile);
	}

	Runner Rent(long budget)
	{
		var runner = _runner ??= new Runner();

		if (runner.Registers.Length < _registers)
			runner.Registers = new int[_registers];

		runner.Budget = budget;
		runner.Steps  = 0;

		return runner;
	}

	public MatchResult Match(string input, int startat = 0, long budget = long.MaxValue)
	{
		var captures = new int[_slots * 2];
		var index    = _matcher(input, startat, captures, Rent(budget));

		return new MatchResult(index >= 0, captures);
	}

	// The first match from startat into captures (start and end of each group, -1 where
	// none): its index, or -1.
	public int MatchAt(string input, int startat, int[] captures)
	{
		return _matcher(input, startat, captures, Rent(long.MaxValue));
	}

	public bool IsMatch(string input, int[] captures)
	{
		return _matcher(input, 0, captures, Rent(long.MaxValue)) >= 0;
	}

	public int[] NewCaptures()
	{
		return new int[_slots * 2];
	}
}

public readonly struct MatchResult(bool success, int[] captures)
{
	public bool  Success  { get; } = success;
	public int[] Captures { get; } = captures;
	public int   Index    => Captures[0];
	public int   Length   => Captures[1] - Captures[0];
}
