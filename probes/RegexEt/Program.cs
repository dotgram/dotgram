using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RegexEt;

public static partial class Program
{
	public static int Main(string[] args)
	{
		CultureInfo.CurrentCulture   = CultureInfo.InvariantCulture;
		CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

		switch (args.Length > 0 ? args[0] : "")
		{
			case "selfcheck":
				return SelfCheck();
			case "parse-diff":
				return ParseDiff(args[1], args[2]);
			case "match-diff":
				return MatchDiff(args[1], args[2]);
			case "bench":
				return Bench(args.Skip(1).ToArray());
			case "emit-gram":
				return EmitGram(args[1]);
			case "net":
				return Net(args.Skip(1).ToArray());
			case "parse-speed":
				return ParseSpeed(args[1]);
			case "phases":
				return Phases(args[1]);
			case "try":
				return Try(args[1], args.Length > 2 ? args[2] : "", args.Length > 3 ? (RegexOptions)int.Parse(args[3], CultureInfo.InvariantCulture) : RegexOptions.None);
			default:
				Console.WriteLine("selfcheck | parse-diff <corpus> <out> | match-diff <corpus> <out> | bench | emit-gram <dir> | try <pattern> [input] [options]");
				return 2;
		}
	}

	// What .NET says about each pattern: refused, or what it matches in each of a few inputs.
	static int Net(string[] patterns)
	{
		string[] inputs = ["", "a", "-", "[", "]", ":", "b", "z", "ab", "[:a:]", "x", "\\"];

		foreach (var pattern in patterns)
		{
			var error = NetError(pattern, RegexOptions.None);

			if (error != null)
			{
				Console.WriteLine($"{pattern,-20} refused: {error}");
				continue;
			}

			var regex   = new Regex(pattern);
			var matched = inputs.Where(i => regex.IsMatch(i)).Select(i => i.Length == 0 ? "<empty>" : i);

			Console.WriteLine($"{pattern,-20} matches: {string.Join(" ", matched)}");
		}

		return 0;
	}

	// Reading speed over the mined corpus: Regex.gram + resolver against new Regex(p), which
	// parses and also writes the interpreter's code; the medians of 5 passes.
	static int ParseSpeed(string corpusPath)
	{
		var patterns = ReadCorpus(corpusPath).SelectMany(l => l.Strings).Distinct().Where(p => NetError(p, RegexOptions.None) == null).ToList();
		var chars    = patterns.Sum(p => p.Length);
		var ours     = new List<double>();
		var net      = new List<double>();
		var grammar  = new List<double>();

		for (var round = 0; round < 5; round++)
		{
			var clock = System.Diagnostics.Stopwatch.StartNew();

			foreach (var p in patterns)
				RegexSyntax.TryParsePatternPlain(p);

			grammar.Add(clock.Elapsed.TotalMilliseconds);
			clock.Restart();

			foreach (var p in patterns)
			{
				try
				{
					Resolver.Parse(p, RegexOptions.None);
				}
				catch (PatternException)
				{
				}
			}

			ours.Add(clock.Elapsed.TotalMilliseconds);
			clock.Restart();

			foreach (var p in patterns)
				_ = new Regex(p);

			net.Add(clock.Elapsed.TotalMilliseconds);
		}

		grammar.Sort();
		ours.Sort();
		net.Sort();
		Console.WriteLine($"{patterns.Count} patterns, {chars} chars: Regex.gram alone {grammar[2]:F1} ms, Regex.gram + resolver {ours[2]:F1} ms, new Regex(p) {net[2]:F1} ms");

		return 0;
	}

	static int Phases(string pattern)
	{
		for (var round = 0; round < 5; round++)
		{
			var clock    = System.Diagnostics.Stopwatch.StartNew();
			var resolved = Resolver.Parse(pattern, RegexOptions.None);
			var t1       = clock.Elapsed.TotalMilliseconds;
			var program  = MatcherCompiler.Compile(resolved);
			var t2       = clock.Elapsed.TotalMilliseconds;
			var lambda   = Emitter.Build(program);
			var t3       = clock.Elapsed.TotalMilliseconds;
			var matcher  = lambda.Compile();
			var t4       = clock.Elapsed.TotalMilliseconds;
			var first    = matcher("aaa", 0, new int[program.Slots * 2], new Runner { Registers = new int[program.Registers] });
			var t5       = clock.Elapsed.TotalMilliseconds;

			Console.WriteLine($"parse {t1:F2} ms, program {t2 - t1:F2} ({program.Code.Count} instructions), tree {t3 - t2:F2}, Compile() {t4 - t3:F2}, first call {t5 - t4:F2} ms ({first})");
		}

		return 0;
	}

	static int Try(string pattern, string input, RegexOptions options)
	{
		var regex  = EtRegex.Create(pattern, options);
		var result = regex.Match(input);
		var net    = new Regex(pattern, options).Match(input);

		Console.WriteLine($"ours: {Describe(regex.GroupNumbers, result)}");
		Console.WriteLine($"net:  {Describe(net)}");

		return 0;
	}

	// ---- the tables the parser and the matcher take from Unicode, held against the runtime ----

	static int SelfCheck()
	{
		var word = new Regex(@"\w");
		var dig  = new Regex(@"\d");
		var spc  = new Regex(@"\s");
		var bad  = 0;

		for (var c = 0; c < 65536; c++)
		{
			var s = ((char)c).ToString();

			if (word.IsMatch(s) != CharClasses.IsWord((char)c))
			{
				if (bad++ < 10)
					Console.WriteLine($"\\w differs at U+{c:X4} {char.GetUnicodeCategory((char)c)}");
			}

			if (dig.IsMatch(s) != CharClasses.IsDigit((char)c))
				bad++;

			if (spc.IsMatch(s) != CharClasses.IsSpace((char)c))
				bad++;
		}

		Console.WriteLine($"shorthands: {bad} differences; blocks read from the runtime: {CharClasses.BlockCount}");

		// Case equivalence: a character under IgnoreCase against its own class.
		var caseBad = 0;

		for (var c = 0; c < 65536; c++)
		{
			if (c >= 0xD800 && c <= 0xDFFF)
				continue;

			var regex = new Regex("^" + Regex.Escape(((char)c).ToString()) + "$", RegexOptions.IgnoreCase);

			foreach (var other in CaseEquivalence.Candidates[c])
			{
				var ours = CaseEquivalence.Equal((char)c, other);

				if (regex.IsMatch(other.ToString()) != ours)
				{
					if (caseBad++ < 10)
						Console.WriteLine($"ignore case: U+{c:X4} ~ U+{(int)other:X4}: .NET {!ours}, ours {ours}");
				}
			}
		}

		Console.WriteLine($"case classes: {caseBad} pairs that differ");

		var boundary    = new Regex(@"^\b");
		var boundaryBad = 0;

		for (var c = 0; c < 65536; c++)
		{
			if (boundary.IsMatch(((char)c).ToString()) != CharClasses.IsBoundaryWord((char)c))
				boundaryBad++;
		}

		Console.WriteLine($"word boundary characters: {boundaryBad} differences");

		return 0;
	}

	// ---- the corpus ----------------------------------------------------------------------------

	static string Units(string hex)
	{
		var chars = new char[hex.Length / 4];

		for (var i = 0; i < chars.Length; i++)
			chars[i] = (char)int.Parse(hex.AsSpan(i * 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

		return new string(chars);
	}

	static List<(string[] Strings, string Source)> ReadCorpus(string path)
	{
		var result = new List<(string[] Strings, string Source)>();

		foreach (var line in File.ReadLines(path))
		{
			using var doc     = JsonDocument.Parse(line);
			var       strings = doc.RootElement.GetProperty("strings").EnumerateArray().Select(e => Units(e.GetString()!)).ToArray();
			var       source  = doc.RootElement.GetProperty("file").GetString() + ":" + doc.RootElement.GetProperty("line").GetInt32();

			result.Add((strings, source));
		}

		return result;
	}

	static readonly string[] Tokens =
	[
		"(", ")", "(?:", "(?=", "(?!", "(?<=", "(?<!", "(?>", "(?<a>", "(?'b'", "(?<1>", "(?<a-b>", "(?<-a>", "(?#c)",
		"(?(", "(?(a)", "(?(1)", "(?i)", "(?x)", "(?-x)", "(?n)", "(?s:", "(?x:", "(?-i:", "(?m)", "(?)", "(?i-x)",
		"[", "]", "[^", "-", "^", "$", ".", "|", "*", "+", "?", "*?", "{", "}", "{2}", "{1,3}", "{2,}", "{,2}", "{3,1}",
		",", "1", "2", "0", "a", "b", "c", "A", "B", "_", " ", "  ", "\t", "\n", "#", "#x\n", "\\", "\\\\", "\\d", "\\w",
		"\\s", "\\D", "\\W", "\\S", "\\b", "\\B", "\\A", "\\Z", "\\z", "\\G", "\\p{L}", "\\P{Lu}", "\\p{IsGreek}",
		"\\p{Q}", "\\p", "\\k<a>", "\\k<1>", "\\k'b'", "\\k", "\\<a>", "\\1", "\\2", "\\12", "\\19", "\\8", "\\0",
		"\\012", "\\x41", "\\x4", "\\u0041", "\\cA", "\\c", "\\c1", "\\e", "\\q", "\\-", "\\[", "\\]", "\\{", "\\.",
		"[:a:]", "[[:a:]]", "-[", "a-z", "z-a", "\\d-z", "a-\\d", "a-\\-", "\u00e9", "\u212a", "\u200d", "&&",
		"\\p{IsLatin-1Supplement}", "\u0903", "(?<\u0903>", "(?<a\u0903>", "(?<a\u200d>", "\\k<a\u0903>", "{99999999999}",
		"\\99999999999", "(?<99999999999>", "(?((a)", "(?(?#", "(?(?'", "(?(?<x>", "(?(?i)", "(?(?i:", "(?(a)(?i)", "(?((?i)",
		"\\p{L", "\\p{}", "\\P{IsGreek}", "\\x4G", "\\u00", "\\cZ", "\\c[", "\\c@", "\\c?", "\\x2D", "{2,1}",
		"(?<0>", "(?<01>", "(?<1a>", "(?<a-1>", "(?<-1>", "(?<a->", "(?<->", "\\k<0>", "\\k<-1>", "\\'a'", "(?(0)",
		"(?(a1)", "(?(1a)", "(?( a)", "(?(?=a)", "(?(?<!a)", "(?(?>a)", "(?(?:a)", "\\377", "\\400", "\\08", "(?X)",
		"(?r)", "(?e)", "(?I-S:", "\\N", "\\R", "\\K", "\\Q", "\\E", "\\h", "\\X", "\\i", "\\o", "\\y",
	];

	// Short random token strings: a cheap, wide net for what the grammar refuses or accepts.
	static List<string> GeneratedPatterns(int count, int seed)
	{
		var random = new Random(seed);
		var result = new List<string>(count);

		for (var i = 0; i < count; i++)
		{
			var builder = new StringBuilder();
			var length  = random.Next(1, 9);

			for (var j = 0; j < length; j++)
				builder.Append(Tokens[random.Next(Tokens.Length)]);

			result.Add(builder.ToString());
		}

		return result;
	}

	static readonly RegexOptions[] ParseOptions =
	[
		RegexOptions.None,
		RegexOptions.IgnorePatternWhitespace,
		RegexOptions.ExplicitCapture,
		RegexOptions.IgnorePatternWhitespace | RegexOptions.ExplicitCapture,
	];

	static string? NetError(string pattern, RegexOptions options)
	{
		try
		{
			_ = new Regex(pattern, options);

			return null;
		}
		catch (ArgumentException e)
		{
			return e is RegexParseException parse ? parse.Error.ToString() : e.GetType().Name;
		}
	}

	static string? OurError(string pattern, RegexOptions options)
	{
		try
		{
			_ = Resolver.Parse(pattern, options);

			return null;
		}
		catch (PatternException e)
		{
			return e.Message;
		}
	}

	static int ParseDiff(string corpusPath, string outPath)
	{
		var patterns = new HashSet<string>(StringComparer.Ordinal);

		foreach (var (strings, _) in ReadCorpus(corpusPath))
		{
			foreach (var s in strings)
				patterns.Add(s);
		}

		var mined     = patterns.Count;
		var generated = GeneratedPatterns(200_000, 20261209).Concat(GeneratedPatterns(300_000, 31)).ToList();

		foreach (var p in generated)
			patterns.Add(p);

		using var output = new StreamWriter(outPath);
		var counts       = new Dictionary<string, int>();
		var total        = 0;
		var accepted     = 0;
		var clock        = System.Diagnostics.Stopwatch.StartNew();

		foreach (var pattern in patterns)
		{
			foreach (var options in ParseOptions)
			{
				total++;

				var net  = NetError(pattern, options);
				var ours = OurError(pattern, options);

				if (net == null)
					accepted++;

				if ((net == null) == (ours == null))
					continue;

				var key = net == null ? "we refuse, .NET accepts" : "we accept, .NET refuses: " + net;

				counts[key] = counts.GetValueOrDefault(key) + 1;
				output.WriteLine($"{options}\t{JsonSerializer.Serialize(pattern)}\tnet={net ?? "ok"}\tours={ours ?? "ok"}");
			}
		}

		Console.WriteLine($"patterns: {patterns.Count} ({mined} mined, {generated.Count} generated), checks: {total}, .NET accepts {accepted}, {clock.Elapsed.TotalSeconds:F1} s");

		foreach (var (key, count) in counts.OrderByDescending(p => p.Value))
			Console.WriteLine($"  {count,7}  {key}");

		Console.WriteLine($"differences: {counts.Values.Sum()}");

		return 0;
	}

	// ---- matching ------------------------------------------------------------------------------

	static readonly RegexOptions[] MatchOptions =
	[
		RegexOptions.None,
		RegexOptions.IgnoreCase,
		RegexOptions.Multiline,
		RegexOptions.Singleline,
		RegexOptions.ExplicitCapture,
		RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline,
		RegexOptions.IgnorePatternWhitespace,
	];

	static string Describe(Match match)
	{
		if (!match.Success)
			return "no match";

		var builder = new StringBuilder($"{match.Index}+{match.Length}");

		for (var i = 1; i < match.Groups.Count; i++)
		{
			var group = match.Groups[i];

			builder.Append(group.Success ? $" [{group.Name}]{group.Index}+{group.Length}" : $" [{group.Name}]-");
		}

		return builder.ToString();
	}

	static string Describe(int[] numbers, MatchResult result)
	{
		if (!result.Success)
			return "no match";

		var builder = new StringBuilder($"{result.Index}+{result.Length}");

		for (var i = 1; i < numbers.Length; i++)
		{
			var start = result.Captures[2 * i];
			var end   = result.Captures[2 * i + 1];

			builder.Append(end >= 0 ? $" [{numbers[i]}]{start}+{end - start}" : $" [{numbers[i]}]-");
		}

		return builder.ToString();
	}

	static string DescribeNumbered(Regex regex, Match match)
	{
		if (!match.Success)
			return "no match";

		var builder = new StringBuilder($"{match.Index}+{match.Length}");
		var numbers = regex.GetGroupNumbers();

		for (var i = 1; i < numbers.Length; i++)
		{
			var group = match.Groups[numbers[i]];

			builder.Append(group.Success ? $" [{numbers[i]}]{group.Index}+{group.Length}" : $" [{numbers[i]}]-");
		}

		return builder.ToString();
	}

	static List<string> Inputs(string pattern, string[] lineStrings, Random random)
	{
		var inputs   = new List<string>(lineStrings) { "", "\n" };
		var alphabet = new List<char>();

		foreach (var c in pattern)
		{
			if (!alphabet.Contains(c))
				alphabet.Add(c);
		}

		alphabet.AddRange("aA0 \n_-.\u00e9");

		for (var i = 0; i < 12; i++)
		{
			var builder = new StringBuilder();
			var length  = random.Next(0, 16);

			for (var j = 0; j < length; j++)
				builder.Append(alphabet[random.Next(alphabet.Count)]);

			inputs.Add(builder.ToString());
		}

		return inputs;
	}

	static int MatchDiff(string corpusPath, string outPath)
	{
		var corpus  = ReadCorpus(corpusPath);
		var random  = new Random(7);
		var seen    = new HashSet<string>(StringComparer.Ordinal);
		var counts  = new Dictionary<string, int>();
		var checks  = 0;
		var compared = 0;
		var clock   = System.Diagnostics.Stopwatch.StartNew();

		using var output = new StreamWriter(outPath);

		void Count(string key)
		{
			counts[key] = counts.GetValueOrDefault(key) + 1;
		}

		var generated = GeneratedPatterns(60_000, 99).Select(p => (new[] { p }, "generated"));

		foreach (var (strings, source) in corpus.Concat(generated))
		{
			foreach (var pattern in strings)
			{
				if (!seen.Add(pattern) || pattern.Length > 2000)
					continue;

				var inputs = Inputs(pattern, strings, random);

				foreach (var options in MatchOptions)
				{
					Regex net;

					try
					{
						net = new Regex(pattern, options, TimeSpan.FromMilliseconds(200));
					}
					catch (ArgumentException)
					{
						continue;
					}

					EtRegex ours;

					try
					{
						ours = EtRegex.Create(pattern, options);
					}
					catch (NotSupportedException)
					{
						Count("not compiled: balancing group");
						continue;
					}
					catch (Exception e)
					{
						Count("we refuse a pattern .NET accepts: " + e.GetType().Name);
						output.WriteLine($"REFUSE\t{options}\t{JsonSerializer.Serialize(pattern)}\t{e.Message}");
						continue;
					}

					compared++;

					foreach (var input in inputs)
					{
						checks++;

						string expected;

						try
						{
							expected = DescribeNumbered(net, net.Match(input));
						}
						catch (RegexMatchTimeoutException)
						{
							Count(".NET timed out");
							continue;
						}
						catch (Exception e)
						{
							Count(".NET threw " + e.GetType().Name);
							output.WriteLine($"NETTHROW\t{options}\t{JsonSerializer.Serialize(pattern)}\t{JsonSerializer.Serialize(input)}\t{e.GetType().Name}");
							continue;
						}

						string actual;

						try
						{
							actual = Describe(ours.GroupNumbers, ours.Match(input, 0, 5_000_000));
						}
						catch (BudgetExceededException)
						{
							Count("our step budget spent");
							continue;
						}

						if (expected == actual)
							continue;

						Count("different answer");
						output.WriteLine($"DIFF\t{options}\t{JsonSerializer.Serialize(pattern)}\t{JsonSerializer.Serialize(input)}\tnet={expected}\tours={actual}\t{source}");
					}
				}
			}
		}

		Console.WriteLine($"patterns compiled: {compared}, (pattern, options, input) checks: {checks}, {clock.Elapsed.TotalSeconds:F1} s");

		foreach (var (key, count) in counts.OrderByDescending(p => p.Value))
			Console.WriteLine($"  {count,7}  {key}");

		return 0;
	}
}
