using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RegexEt;

// [GeneratedRegex] for the patterns of Program.BenchPatterns, written out by hand: the
// attribute needs constants.
public static partial class BenchGenerated
{
	[GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+")]
	private static partial Regex Email();

	[GeneratedRegex(@"https?://[^\s/$.?#][^\s]*")]
	private static partial Regex Url();

	[GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")]
	private static partial Regex Date();

	[GeneratedRegex(@"^(\S+) \S+ (\S+) \[([^\]]+)\] ""(\w+) ([^ ""]*) [^""]*"" (\d{3}) (\d+|-)", RegexOptions.Multiline)]
	private static partial Regex LogLine();

	[GeneratedRegex(@"(?:^|,)(""(?:[^""]|"""")*""|[^,\n]*)", RegexOptions.Multiline)]
	private static partial Regex Csv();

	[GeneratedRegex(@"(a+)+$")]
	private static partial Regex Nested();

	public static Regex Get(string name)
	{
		return name switch
		{
			"Email"   => Email(),
			"Url"     => Url(),
			"Date"    => Date(),
			"LogLine" => LogLine(),
			"Csv"     => Csv(),
			_         => Nested(),
		};
	}
}

// Variant B's parsers, registered by Generated/GramHosts.cs once emit-gram has written them.
public static partial class BenchGram
{
	static readonly Dictionary<string, (Func<string, int> CountAll, Func<string, int> First)> Parsers = Load();

	static Dictionary<string, (Func<string, int> CountAll, Func<string, int> First)> Load()
	{
		var parsers = new Dictionary<string, (Func<string, int> CountAll, Func<string, int> First)>();

		Register(parsers);

		return parsers;
	}

	static partial void Register(Dictionary<string, (Func<string, int> CountAll, Func<string, int> First)> parsers);

	public static (Func<string, int> CountAll, Func<string, int> First)? Get(string name)
	{
		return Parsers.TryGetValue(name, out var parser) ? parser : null;
	}
}

// What .Gram has no word for, as recognizers over the whole text.
public static class GramAnchors
{
	public static bool Beginning(ReadOnlySpan<char> input, ref int pos)
	{
		return pos == 0;
	}

	public static bool Bol(ReadOnlySpan<char> input, ref int pos)
	{
		return pos == 0 || input[pos - 1] == '\n';
	}

	public static bool EndZ(ReadOnlySpan<char> input, ref int pos)
	{
		return pos == input.Length || (pos == input.Length - 1 && input[pos] == '\n');
	}

	public static bool Eol(ReadOnlySpan<char> input, ref int pos)
	{
		return pos == input.Length || input[pos] == '\n';
	}

	public static bool Boundary(ReadOnlySpan<char> input, ref int pos)
	{
		var before = pos > 0 && CharClasses.IsBoundaryWord(input[pos - 1]);
		var after  = pos < input.Length && CharClasses.IsBoundaryWord(input[pos]);

		return before != after;
	}

	public static bool NonBoundary(ReadOnlySpan<char> input, ref int pos)
	{
		return !Boundary(input, ref pos);
	}
}

public static partial class GramSets
{
	static ulong[] Decode(string base64)
	{
		var bytes = Convert.FromBase64String(base64);
		var bits  = new ulong[bytes.Length / 8];

		Buffer.BlockCopy(bytes, 0, bits, 0, bytes.Length);

		return bits;
	}
}
