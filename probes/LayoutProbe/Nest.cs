using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LayoutProbe;

/// <summary>
/// A nest of atomic groups that keep what they read, with no containers and no support type in it: n lines
/// that each open a group around the lines after it, then n lines. What the two renderings do on it is
/// counted, to tell what the line containers cost from what the shape under them costs by itself.
/// </summary>
static class Nest
{
	/// <summary>The shape the emulation wraps a container's construct in, with guards that say nothing.</summary>
	const string Guarded = """
		trivia = none

		Doc     = Blocks & eol? & eof
		Blocks  = Entry & (eol & ?!eof & Entry)*
		Entry   = Section | Line
		Section = '#' & eol & Scoped(Blocks)
		Line    = ['a'..'z']+

		Scoped(body)     : body = { ScopedTry(body) | ScopedFail(body) }
		ScopedTry(body)  : body = when @(Yes()) & v: body & when @(Yes()) => v
		ScopedFail(body) : body = when @(No()) & v: body => v

		parse Doc
		""";

	/// <summary>The same nest with nothing but the atomic group and a capture in it.</summary>
	const string Bare = """
		trivia = none

		Doc     = Blocks & eol? & eof
		Blocks  = Entry & (eol & ?!eof & Entry)*
		Entry   = Section | Line
		Section : @string = '#' & eol & v: { Blocks } => @(v)
		Line    = ['a'..'z']+

		parse Doc
		""";

	/// <summary>And with no atomic group: a rule that calls itself n deep.</summary>
	const string Open = """
		trivia = none

		Doc     = Blocks & eol? & eof
		Blocks  = Entry & (eol & ?!eof & Entry)*
		Entry   = Section | Line
		Section = '#' & eol & Blocks
		Line    = ['a'..'z']+

		parse Doc
		""";

	/// <summary>Variants of the first, each with one thing taken out, to see which of them it takes.</summary>
	static readonly (string Name, string Rules)[] Variants =
	[
		("the choice without its second alternative", """
			Section = '#' & eol & Scoped(Blocks)

			Scoped(body)    : body = { ScopedTry(body) }
			ScopedTry(body) : body = when @(Yes()) & v: body & when @(Yes()) => v
			"""),
		("no guard after the body", """
			Section = '#' & eol & Scoped(Blocks)

			Scoped(body)     : body = { ScopedTry(body) | ScopedFail(body) }
			ScopedTry(body)  : body = when @(Yes()) & v: body => v
			ScopedFail(body) : body = when @(No()) & v: body => v
			"""),
		("no guard before the body", """
			Section = '#' & eol & Scoped(Blocks)

			Scoped(body)     : body = { ScopedTry(body) | ScopedFail(body) }
			ScopedTry(body)  : body = v: body & when @(Yes()) => v
			ScopedFail(body) : body = when @(No()) & v: body => v
			"""),
		("no guards at all", """
			Section = '#' & eol & Scoped(Blocks)

			Scoped(body)     : body = { ScopedTry(body) | ScopedFail(body) }
			ScopedTry(body)  : body = v: body => v
			ScopedFail(body) : body = '!' & v: body => v
			"""),
		("rules that take no rule", """
			Section = '#' & eol & { Try | Fail }

			Try  : @string = when @(Yes()) & v: Blocks & when @(Yes()) => @(v)
			Fail : @string = when @(No()) & v: Blocks => @(v)
			"""),
		("the guards without the atomic group", """
			Section = '#' & eol & (Try | Fail)

			Try  : @string = when @(Yes()) & v: Blocks & when @(Yes()) => @(v)
			Fail : @string = when @(No()) & v: Blocks => @(v)
			"""),
	];

	/// <summary>The least of them: the text of a rule that reaches itself, captured.</summary>
	const string Captured = """
		trivia = none

		Doc     = Blocks & eol? & eof
		Blocks  = Entry & (eol & ?!eof & Entry)*
		Entry   = Section | Line
		Section : @string = '#' & eol & v: Blocks => @(v)
		Line    = ['a'..'z']+

		parse Doc
		""";

	static string Variant(string rules)
	{
		return "trivia = none\n\nDoc     = Blocks & eol? & eof\nBlocks  = Entry & (eol & ?!eof & Entry)*\nEntry   = Section | Line\nLine    = ['a'..'z']+\n\n" + rules + "\n\nparse Doc\n";
	}

	const string Members = """
		static bool Yes()
		{
			return true;
		}

		static bool No()
		{
			return false;
		}

		public static bool Run(string text)
		{
			return TryParseDoc(text).IsSuccess;
		}
		""";

	public static int Run()
	{
		int[] sizes = [250, 500, 1000, 2000, 4000, 8000];

		var shapes = new List<(string Name, string Grammar)>
		{
			("guarded choice in an atomic group, a capture inside", Guarded),
			("an atomic group captured", Bare),
			("no atomic group", Open),
			("the text of a rule that reaches itself, captured", Captured),
		};

		shapes.AddRange(Variants.Select(static one => (one.Name, Variant(one.Rules))));

		foreach (var (name, grammar) in shapes)
		{
			Console.WriteLine();
			Console.WriteLine($"## {name}: n lines '#' that each open a group around what follows, then n lines");
			Console.WriteLine($"{"",-36}" + string.Concat(sizes.Select(static size => $"{"n=" + size,18}")));

			foreach (var reading in new[] { new Reading(true, DotGram.Grammar.CarrierKind.Immediate), new Reading(false, DotGram.Grammar.CarrierKind.Deferred) })
			{
				var compiled = Compiled.Of(grammar, "NestGrammar", Members, reading, counts: true);
				var run      = compiled.Method<Func<string, bool>>("Run");
				var counts   = new StringBuilder($"{reading + ": counted",-36}");
				var times    = new StringBuilder($"{reading + ": ms",-36}");
				double before = 0;
				var which     = "";

				foreach (var size in sizes)
				{
					var text = new StringBuilder().Insert(0, "#\n", size).Insert(2 * size, "x\n", size).ToString();

					compiled.Counters();

					var accepted = Ladders.Deeply(() => run(text));
					var counters = compiled.Counters();
					double total = counters.Sum(static pair => pair.Value);

					// Which of the generator's counters it is, at the last rung.
					if (size == sizes[^1] && !reading.Direct)
						which = "   " + string.Join(", ", counters.Where(static pair => pair.Value > 0).OrderByDescending(static pair => pair.Value).Take(3).Select(static pair => $"{pair.Key}={pair.Value}"));
					var best     = double.MaxValue;

					for (var again = 0; again < 3; again++)
					{
						var watch = Stopwatch.StartNew();

						Ladders.Deeply(() => run(text));

						best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
					}

					var cell = total.ToString("0", CultureInfo.InvariantCulture) + (before > 0 ? " x" + (total / before).ToString("0.00", CultureInfo.InvariantCulture) : "") + (accepted ? "" : " REFUSED");

					counts.Append(CultureInfo.InvariantCulture, $"{cell,18}");
					times.Append(CultureInfo.InvariantCulture, $"{best.ToString("0.00", CultureInfo.InvariantCulture),18}");

					before = total;
				}

				Console.WriteLine(counts.ToString());
				Console.WriteLine(times.ToString());

				if (which.Length > 0)
					Console.WriteLine(which);
			}
		}

		return 0;
	}
}
