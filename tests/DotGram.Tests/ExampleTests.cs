using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

using DotGram.Examples.Expressions;
using DotGram.Examples.Feeds;
using DotGram.Examples.Formats;
using DotGram.Examples.Languages;

using Linq = System.Linq.Expressions;
// The API's own namespace under a name of its own: this file already sees an
// `Expression`, the examples' record tree, and importing the other would make every
// existing mention of it ambiguous. `ExtensionNodeExample` explains the collision.
using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Runs the examples in <c>examples/DotGram.Examples</c>.
/// </summary>
/// <remarks>
/// The examples are a project of their own with no test framework in it, so that they
/// can be copied as they stand. This is the only thing that runs them, and it is where
/// the assertions live — an example that stopped working would otherwise be found by
/// whoever copied it.
/// <para>
/// The generator runs over that project during this build, so a member it stopped
/// producing fails the build rather than a test.
/// </para>
/// </remarks>
public sealed class ExampleTests
{
	// ── The colour of the repository README ──────────────────────────────────────────

	/// <summary>The README's two calls, with what the README says they print.</summary>
	[Fact]
	public void The_readme_colour_reads_its_six_digits_and_refuses_three_letters()
	{
		Assert.Equal("12aBcF", CssColor.DigitsOf("#12aBcF"));
		Assert.False(CssColor.IsColor("#xyz"));
	}

	[Theory]
	[InlineData("#000000", true)]
	[InlineData("#12aBcF", true)]
	[InlineData("#12aBc", false)]     // five digits
	[InlineData("#12aBcF0", false)]     // seven: the whole input must be a colour
	[InlineData("12aBcF", false)]
	public void Is_color(string text, bool expected)
	{
		Assert.Equal(expected, CssColor.IsColor(text));
	}

	// ── The URL parser ───────────────────────────────────────────────────────────

	[Theory]
	[InlineData("https://example.com", true)]
	[InlineData("https://user@example.com:8080/a", true)]
	[InlineData("http://192.168.0.1/x?q=1#top", true)]
	[InlineData("example.com", false)]
	[InlineData("gopher://example.com", false)]
	[InlineData("https://exa mple.com", false)]
	[InlineData("ht tps://example.com", false)]
	[InlineData("HTTPS://example.com", true)]     // RFC 3986 §3.1: the scheme
	[InlineData("Http://example.com", true)]     // is case-insensitive
	public void Is_url(string text, bool expected)
	{
		Assert.Equal(expected, Links.IsUrl(text));
	}

	// ── The grammar of `.gram` itself ─────────────────────────────────────────────

	/// <summary>
	/// Every grammar this repository has, read by the parser this repository generates
	/// from a grammar of its own notation.
	/// </summary>
	/// <remarks>
	/// The corpus is taken rather than written: the four snapshots on disk, and the text
	/// of every <c>[Gram]</c> in the examples assembly. A grammar added anywhere joins it
	/// without anyone remembering to add it here, which is the point — a notation that
	/// cannot read its own corpus should say so on the day the corpus grows.
	/// </remarks>
	public static TheoryData<string, string> Corpus
	{
		get
		{
			var corpus = new TheoryData<string, string>();

			foreach (var path in Directory.GetFiles(Snapshots, "*.gram"))
				corpus.Add(Path.GetFileName(path), File.ReadAllText(path));

			// Both assemblies: the examples, and this one. A grammar written here to be
			// held against another spelling of itself is still a grammar the notation
			// has to be able to read.
			foreach (var type in new[] { typeof(Links).Assembly, typeof(ExampleTests).Assembly }
				.SelectMany(one => one.GetTypes()))
			{
				var attribute = type
					.GetCustomAttributesData()
					.FirstOrDefault(data => data.AttributeType.Name == "GramAttribute");

				if (attribute?.ConstructorArguments is not [{ Value: string source }] ||
					source.EndsWith(".gram", StringComparison.Ordinal))
				{
					continue;
				}

				corpus.Add(type.Name, source);
			}

			return corpus;
		}
	}

	[Theory]
	[MemberData(nameof(Corpus))]
	public void The_notation_reads_its_own_corpus(string name, string text)
	{
		Assert.True(GramGrammar.ParseFile(text) is not null, $"{name} was not read as a grammar.");
	}

	/// <summary>The checked-in grammars, found the way <c>SnapshotTests</c> finds them.</summary>
	static string Snapshots =>
		Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(ThisFile)!)!, "Snapshots");

	static string ThisFile { get; } = FilePath();

	static string FilePath([CallerFilePath] string path = "")
	{
		return path;
	}

	/// <summary>
	/// Every C# file of the examples project is a demo a reader copies, and the README that
	/// introduces them links each one; a grammar that is not a demo belongs under the tests
	/// or the benchmarks instead.
	/// </summary>
	[Fact]
	public void Every_example_file_is_listed_in_the_README()
	{
		var repository = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(ThisFile)))!;
		var examples   = Path.Combine(repository, "examples");
		var project    = Path.Combine(examples, "DotGram.Examples");
		var readme     = File.ReadAllText(Path.Combine(examples, "README.md"));

		var missing = Directory
			.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
			.Select(path => Path.GetRelativePath(project, path).Replace('\\', '/'))
			.Where(path => !path.StartsWith("obj/", StringComparison.Ordinal) && !path.StartsWith("bin/", StringComparison.Ordinal))
			.Where(path => !readme.Contains($"(DotGram.Examples/{path})", StringComparison.Ordinal))
			.OrderBy(static path => path, StringComparer.Ordinal)
			.ToList();

		Assert.True(missing.Count == 0, "Not linked from examples/README.md: " + string.Join(", ", missing));
	}

	[Theory]
	[InlineData("https://example.com:8080", 8080)]
	[InlineData("https://example.com", 443)]
	[InlineData("http://example.com", 80)]
	[InlineData("ftp://example.com", 80)]
	[InlineData("HTTPS://example.com", 443)]
	public void Port_of(string url, int expected)
	{
		Assert.Equal(expected, Links.PortOf(url));
	}

	[Fact]
	public void Hosts_in_prose()
	{
		Assert.Equal(
			["a.io", "b.io"],
			Links.HostsIn("see http://a.io and https://b.io/c and http://a.io/again"));
	}

	[Fact]
	public void Describe_names_every_part_and_marks_the_missing_ones()
	{
		Assert.Equal(
			"""
			scheme   https
			user     bob
			host     example.com
			port     8080
			path     /a/b
			query    q=1
			fragment top

			""".Replace("\r\n", "\n"),
			Links.Describe("https://bob@example.com:8080/a/b?q=1#top"));

		Assert.Contains("port     —", Links.Describe("http://example.com"));
	}

	[Fact]
	public void Describe_throws_the_type_int_Parse_throws()
	{
		Assert.Throws<FormatException>(static () => Links.Describe("not a url"));
	}

	[Fact]
	public void Parse_demands_the_whole_input_and_says_where_it_stopped()
	{
		const string text = "https://a.io and then some prose";

		// `parse` is the rule with end-of-input on the end of it, compiled into one
		// machine — so failing to reach the end sends the match back for another way
		// through the rule, and only then gives up.
		var match = Links.TryParseUrl(text);

		Assert.False(match.IsSuccess);
		Assert.NotNull(match.Error);
		Assert.Equal(12, match.Position);         // the space, where it stopped being a URL

		// Scanning for one inside other text is what `find` is for.
		Assert.Equal(["a.io"], Links.AllUrls(text).Select(m => m.Value!.Authority.Host));
	}

	// ── The calculator ───────────────────────────────────────────────────────────

	[Theory]
	[InlineData("1+2+3", 6)]
	[InlineData("1-2-3", -4)]     // (1-2)-3, because `<< 1` reads the right side tighter
	[InlineData("2+3*4", 14)]
	[InlineData("(2+3)*4", 20)]
	[InlineData("100/5/2", 10)]
	[InlineData("-3*-4", 12)]
	[InlineData("2^3^2", 512)]     // 2^(3^2), because `>> 3` reads it at its own strength
	[InlineData("-2^2", -4)]     // and a prefix is a base, so this is -(2^2)
	[InlineData(" 1 + 2 * 3 ", 7)]     // trivia is shadowed, so spaces do not matter
	public void The_calculator_computes(string expression, int expected)
	{
		Assert.Equal(expected, Calculator.EvaluateInt(expression));
	}

	/// <summary>The same rule published over decimal, and over a tree.</summary>
	/// <remarks>
	/// One substitution apart: `parse Whole with (Value = …)`. The arithmetic is written
	/// once and its `=&gt;` bodies name no type, so `left + right` is C#'s `+` on whichever
	/// number arrived — and over `Node` it is the operator that type declares, which builds
	/// a node instead of adding anything.
	/// </remarks>
	[Theory]
	[InlineData("7/2", "3.5")]      // the int parser says 3 for this one
	[InlineData("1.5*2", "3.0")]      // decimal keeps the scale its operands had
	[InlineData("1+2*3", "7")]
	public void And_the_same_rule_over_decimal(string expression, string expected)
	{
		Assert.Equal(
			expected,
			Calculator.EvaluateDecimal(expression).ToString(CultureInfo.InvariantCulture));
	}

	[Fact]
	public void And_the_same_rule_as_a_tree()
	{
		// Left-associative in the tree exactly as it is in the numbers: one grammar.
		Assert.Equal(
			"(1 - 2) - 3",
			Written(Calculator.BuildTree("1 - 2 - 3")));

		Assert.Equal("-(1 + 2) * 3", Written(Calculator.BuildTree("-(1 + 2) * 3")));

		// And the exception: `^` cannot be an operator over three types, so it is a method
		// — and the tree is what says the method was reached at the right strength.
		Assert.Equal("2 ^ (3 ^ 2)", Written(Calculator.BuildTree("2 ^ 3 ^ 2")));
	}

	/// <summary>A tree back as text, bracketed everywhere, so a shape is readable.</summary>
	static string Written(Calculator.Node node)
	{
		return node switch
		{
			Calculator.Node.Number number => number.Of.ToString(CultureInfo.InvariantCulture),
			Calculator.Node.Negate negate => "-" + Held(negate.Of),
			Calculator.Node.Binary binary => Held(binary.Left) + " " + binary.Op + " " + Held(binary.Right),
			_ => throw new InvalidOperationException(),
		};
	}

	/// <summary>An operand, in brackets where it is itself an operation.</summary>
	static string Held(Calculator.Node node)
	{
		return node is Calculator.Node.Binary ? "(" + Written(node) + ")" : Written(node);
	}

	/// <summary>Each publication hands back its own type, not one with a conversion.</summary>
	[Fact]
	public void And_each_publication_hands_back_its_own_type()
	{
		Assert.IsType<int>(Calculator.EvaluateInt("1"));
		Assert.IsType<decimal>(Calculator.EvaluateDecimal("1"));

		// The int one has never heard of a decimal point: `Value` is `IntNumber` there.
		Assert.False(Calculator.TryEvaluateInt("1.5").IsSuccess);
		Assert.True(Calculator.TryEvaluateDecimal("1.5").IsSuccess);
	}

	[Fact]
	public void And_says_where_an_expression_stops_being_one()
	{
		Assert.Equal("2*3 = 6", Calculator.Explain("2*3"));

		// Every alternative that could follow `*` is out of input to try, at that same
		// furthest position — a predictive dispatch, and its display is the union of what
		// each alternative could have begun with (docs/status.md), and the spacing the input ran
		// out in.
		Assert.StartsWith("Expected '-', '(', IntNumber or ['\\t'..'\\n' | '\\r' | ' '].", Calculator.Explain("2*"));
		Assert.Throws<FormatException>(static () => Calculator.EvaluateInt("2*"));
	}

	/// <summary>
	/// One corpus, used by every test that says two of these examples agree.
	/// </summary>
	/// <remarks>
	/// Written once because the claim is only worth as much as the expressions it is made
	/// over, and a claim made over three of them is not worth much.
	/// </remarks>
	public static TheoryData<string> Expressions =>
	[
		"1+2+3",
		"1-2-3",        // (1-2)-3 — `<< 1` reads its right operand at 2
		"2+3*4",
		"2*3+4",
		"(2+3)*4",
		"100/5/2",
		"2^3^2",        // 2^(3^2) — `>> 3` reads it at 3
		"(2^3)^2",
		"1/8",
		"1.5*2",
		" 1 + 2 * 3 ",
		"-1-2",         // -(1) - 2: unary minus is stronger than binary
		"-1*2",
		"-(1-2)",
		"--1",
		"-2*3",
		"2*3^2",
		"(2+3)*-4",
		"-2^2",         // -(2^2): `^` is stronger than unary minus on its left
		"2^-2",         // 2^(-2): and weaker on its right
	];

	// ── A number read under two decimal points ───────────────────────────────────

	[Theory]
	[InlineData("1.5", "1.5")]
	[InlineData("42", "42")]
	[InlineData("0.125", "0.125")]
	public void ParseNumber_reads_a_point(string text, string expected)
	{
		Assert.Equal(expected, LocaleNumber.ParseNumber(text).ToString(CultureInfo.InvariantCulture));
	}

	[Theory]
	[InlineData("1,5", "1.5")]
	[InlineData("42", "42")]
	[InlineData("0,125", "0.125")]
	public void ParseEuropeanNumber_reads_the_same_grammar_under_a_comma(string text, string expected)
	{
		Assert.Equal(expected, LocaleNumber.ParseEuropeanNumber(text).ToString(CultureInfo.InvariantCulture));
	}

	[Fact]
	public void Each_publication_only_accepts_its_own_separator()
	{
		// Proof that the namespace specializes this one use of `Number` rather than
		// mutating it globally — the same rule, published twice, disagrees with itself
		// about which character is `Point`.
		Assert.False(LocaleNumber.TryParseNumber("1,5").IsSuccess);
		Assert.False(LocaleNumber.TryParseEuropeanNumber("1.5").IsSuccess);
	}

	// ── One grammar, three dialects ──────────────────────────────────────────────

	[Fact]
	public void Each_dialect_reads_its_own_comparison_and_refuses_the_other()
	{
		// `*=` was taken out of the language and `is distinct from` put in. The two parsers
		// that name a version each lack one of them — not by testing anything while they
		// run, but because the alternative was never generated into them.
		Assert.Equal("a left-joined to b", SqlDialect.ParseOld("a *= b"));
		Assert.False(SqlDialect.TryParseOld("a is distinct from b").IsSuccess);

		Assert.Equal("a differs from b", SqlDialect.ParseNew("a is distinct from b"));
		Assert.False(SqlDialect.TryParseNew("a *= b").IsSuccess);
	}

	[Fact]
	public void The_parser_that_names_no_version_reads_them_all()
	{
		// No `with`, so the grammar's own `Version` stands — the choice of every version —
		// and the permissive parser is the widest argument rather than a mode of its own.
		Assert.Equal("a left-joined to b", SqlDialect.ParseAny("a *= b"));
		Assert.Equal("a differs from b",   SqlDialect.ParseAny("a is distinct from b"));
		Assert.Equal("a equals b",         SqlDialect.ParseAny("a = b"));
	}

	[Fact]
	public void What_every_dialect_has_is_in_every_parser()
	{
		Assert.Equal("a equals b", SqlDialect.ParseOld("a = b"));
		Assert.Equal("a equals b", SqlDialect.ParseNew("a = b"));
	}

	// ── The calculator that builds a tree instead ────────────────────────────────

	[Fact]
	public void An_expression_comes_back_as_a_tree_C_sharp_can_read()
	{
		// The point of the example: what comes back is data, and a pattern is how it is
		// asked what it is. Nothing here knows anything about the parser.
		var tree = ArithmeticTree.Read("1 + 2 * 3");

		// The node type is the operation, so this is `is Add` and not a string compared
		// against "+".
		var (left, right) = Assert.IsType<Add>(tree);

		Assert.Equal(new Number(1m), left);

		// `*` binds tighter, so it is the one nested inside — precedence read off the
		// shape rather than trusted.
		var (two, three) = Assert.IsType<Mul>(right);

		Assert.Equal(new Number(2m), two);
		Assert.Equal(new Number(3m), three);
	}

	[Fact]
	public void And_records_make_a_whole_tree_one_assertion()
	{
		// Value equality all the way down, which is the other half of "it is ordinary C#
		// data": no walker, no visitor, one `==`.
		Assert.Equal(
			new Sub(
				new Add(new Number(1m), new Number(2m)),
				new Negate(new Number(3m))),
			ArithmeticTree.Read("1 + 2 - -3"));
	}

	[Fact]
	public void And_every_operator_has_a_node_of_its_own()
	{
		Assert.Equal(
			new Add(
				new Number(1m),
				new Div(
					new Mul(new Number(2m), new Pow(new Number(3m), new Number(4m))),
					new Negate(new Number(5m)))),
			ArithmeticTree.Read("1 + 2 * 3 ^ 4 / -5"));
	}

	[Theory]
	[InlineData("1-2-3", "((1 - 2) - 3)")]      // Sum's left operand is at Sum's level
	[InlineData("2^3^2", "(2 ^ (3 ^ 2))")]      // Power's right operand is at Power's
	[InlineData("-2^2", "-(2 ^ 2)")]           // `^` binds tighter than unary minus
	[InlineData("2*3+4", "((2 * 3) + 4)")]
	[InlineData("2*(3+4)", "(2 * (3 + 4))")]
	public void And_the_shape_is_the_grouping(string expression, string expected)
	{
		Assert.Equal(expected, ArithmeticTree.Read(expression).Print());
	}

	[Fact]
	public void And_a_tree_can_be_rewritten_before_it_is_walked()
	{
		// What the tree is for, and what stays with patterns: `Evaluate` and `Print` are on
		// the nodes because every tree needs them, and everything else — this — is written
		// where it is wanted, over records the tree knows nothing about.
		Assert.Equal(6m, Double(ArithmeticTree.Read("1 + 2")).Evaluate());

		static Expression Double(Expression node)
		{
			return node switch
			{
				Number(var value) => new Number(value * 2),
				Negate(var operand) => new Negate(Double(operand)),

				Add(var left, var right) => new Add(Double(left), Double(right)),
				Sub(var left, var right) => new Sub(Double(left), Double(right)),
				Mul(var left, var right) => new Mul(Double(left), Double(right)),
				Div(var left, var right) => new Div(Double(left), Double(right)),
				Pow(var left, var right) => new Pow(Double(left), Double(right)),

				_ => node,
			};
		}
	}

	// ── The feed reader ──────────────────────────────────────────────────────────

	const string Text =
		"H|2026-08-13|ACME\n" +
		"R|AAPL|100|2026-08-12\n" +
		"R|MSFT|250|2026-08-12\n" +
		"R|NVDA|75|2026-08-11\n" +
		"T|3\n";

	[Fact]
	public void A_feed_is_read_whole()
	{
		var feed = FeedReader.Read(Text);

		Assert.Equal(new DateOnly(2026, 8, 13), feed.Date);
		Assert.Equal("ACME", feed.Source);

		Assert.Equal(
			[
				new Trade("AAPL", 100, new DateOnly(2026, 8, 12)),
				new Trade("MSFT", 250, new DateOnly(2026, 8, 12)),
				new Trade("NVDA",  75, new DateOnly(2026, 8, 11)),
			],
			feed.Trades);
	}

	[Theory]
	[InlineData("H|2026-08-13|ACME\n", "no trailer")]
	[InlineData("R|AAPL|100|2026-08-12\nT|1\n", "no header")]
	[InlineData("H|2026-08-13|ACME\nT|0\nR|AAPL|1|2026-08-12\n", "a record after the trailer")]
	[InlineData("H|2026-08-13|ACME\nR|AAPL|x|2026-08-12\nT|1\n", "a quantity that is not a number")]
	[InlineData("H|2026-08-13|ACME\nR|AAPL|1|2026-8-12\nT|1\n", "a date that is not four-two-two")]
	[InlineData("H|2026-08-13|ACME\nR|AAPL|1|2026-08-12\nT|9\n", "a count that disagrees")]
	public void And_refused_when_it_is_not_whole(string text, string why)
	{
		Assert.True(
			Record.Exception(() => FeedReader.Read(text)) is FormatException,
			$"A feed with {why} should have been refused.");
	}

	// ── The feed reader that recovers ────────────────────────────────────────────

	const string Broken =
		"H|2026-08-13|ACME\n" +
		"R|AAPL|100|2026-08-12\n" +
		"R|MSFT|two hundred|2026-08-12\n" +
		"R|NVDA|75|2026-08-11\n" +
		"T|3\n";

	[Fact]
	public void A_bad_record_does_not_cost_the_feed()
	{
		var lines = RecoveringFeedReader.Read(Broken);

		Assert.Equal(
			[
				new TradeLine("AAPL", 100, new DateOnly(2026, 8, 12)),
				new RejectedLine(1, 3, "R|MSFT|two hundred|2026-08-12", "Expected Digit at 3:8."),
				new TradeLine("NVDA",  75, new DateOnly(2026, 8, 11)),
			],
			lines);
	}

	[Fact]
	public void And_the_rejection_says_which_record_it_was()
	{
		// The ordinal counts rejected records too, so it is the record's place in the file
		// and not the place it happened to end up in among the good ones.
		Assert.Equal([1], Array.ConvertAll([.. RecoveringFeedReader.Rejected(Broken)], line => line.Ordinal));
	}

	[Fact]
	public void But_the_frame_around_the_records_still_has_to_be_there()
	{
		Assert.Throws<FormatException>(
			static () => RecoveringFeedReader.Read("R|AAPL|100|2026-08-12\n"));
	}

	// ── The stock count whose closing line begins like an item ────────────────────

	[Fact]
	public void A_count_reads_its_items_and_its_total()
	{
		var count = StockCountReader.Read("apples: 12\npears: 7\nEND 2\n");

		Assert.Equal([new Stocked("apples", 12), new Stocked("pears", 7)], count.Lines);
		Assert.Equal(2, count.Total);
		Assert.True(count.Balances);
	}

	[Fact]
	public void A_broken_line_costs_itself_and_the_closing_line_is_still_the_total()
	{
		// "END 1" begins as an item would, and a recovering repetition could have taken it for
		// one more broken line; it is the total because the file ends with it.
		var count = StockCountReader.Read("apples: 12\na 1\nEND 1");

		Assert.Equal([new Stocked("apples", 12), new Unreadable(2, "a 1")], count.Lines);
		Assert.Equal(1, count.Total);
	}

	[Fact]
	public void A_closing_line_written_twice_is_a_broken_line_and_then_the_total()
	{
		Assert.Equal([new Unreadable(1, "END 3")], StockCountReader.Read("END 3\nEND 3\n").Lines);
	}

	[Theory]
	[InlineData("apples: 12\npears: 7\n", "no closing line")]
	[InlineData("apples: 12\na: 1END 3\n", "a last item with no line end, running into the closing line")]
	public void But_a_count_without_its_closing_line_is_refused(string text, string why)
	{
		Assert.True(
			Record.Exception(() => StockCountReader.Read(text)) is FormatException,
			$"A count with {why} should have been refused.");
	}

	[Fact]
	public void And_a_reader_through_a_small_buffer_reads_the_same_count()
	{
		const string Text = "apples: 12\na 1\npears: 7\nEND 2\n";

		Assert.Equal(StockCountReader.Read(Text).Lines, StockCountReader.Read(new StringReader(Text), bufferSize: 4).Lines);
	}

	// ── The same count on eos, as a feed is read ──────────────────────────────────

	[Theory]
	[InlineData("apples: 12\npears: 7\nEND 2\n")]
	[InlineData("apples: 12\na 1\npears: 7\nEND 2\n")]
	[InlineData("apples: 12\na 1\nEND 1")]
	[InlineData("END 3\nEND 3\n")]
	[InlineData("apples: 12\r\npears: 7\rEND 1\r\n")]
	public void And_the_count_on_eos_reads_what_the_count_on_eol_reads(string text)
	{
		var before = StockCountReader.Read(text);
		var after  = StockCountSegments.Read(new StringReader(text));

		Assert.Equal(before.Lines, after.Lines);
		Assert.Equal(before.Total, after.Total);
	}

	[Theory]
	[InlineData("apples: 12\npears: 7\n")]
	[InlineData("apples: 12\na: 1END 3\n")]
	[InlineData("")]
	public void But_a_count_on_eos_without_its_closing_line_is_refused(string text)
	{
		Assert.Throws<FormatException>(() => StockCountSegments.Read(new StringReader(text)));
	}

	// ── Feeds written by people ──────────────────────────────────────────────────

	const string Prices =
		"Espresso       2.40\n" +
		"Cappuccino     3.10\n" +
		"Flat white     3,20\n" +
		"Croissant      2.1O\n" +
		"Muffin         2.80\n";

	[Fact]
	public void A_price_list_reads_its_prices_and_keeps_its_typos_in_their_place()
	{
		using var reader = new StringReader(Prices);

		Assert.Equal(
			[
				new Price("Espresso",   2.40m),
				new Price("Cappuccino", 3.10m),
				new Typo(3, "Flat white     3,20", "Expected '.' at 3:17."),
				new Typo(4, "Croissant      2.1O", "Expected ['0'..'9'] at 4:19."),
				new Price("Muffin",     2.80m),
			],
			PriceList.Read(reader));
	}

	[Fact]
	public void And_hands_over_a_line_before_it_has_read_the_rest()
	{
		using var reader = new StringReader(Prices + string.Concat(Enumerable.Repeat("Tea            1.50\n", 5000)));
		using var lines  = PriceList.Read(reader).GetEnumerator();

		Assert.True(lines.MoveNext());
		Assert.Equal(new Price("Espresso", 2.40m), lines.Current);

		// The tea is still in the reader: the list is read as it is walked.
		Assert.Contains("Tea", reader.ReadToEnd(), StringComparison.Ordinal);
	}

	[Fact]
	public void And_a_price_too_long_to_be_a_decimal_is_a_typo_rather_than_an_overflow()
	{
		var lines = PriceList.Read(new StringReader("Gold  " + new string('9', 29) + ".00\nTea   1.50\n"));

		Assert.Collection(
			lines,
			static line => Assert.IsType<Typo>(line),
			static line => Assert.Equal(new Price("Tea", 1.50m), line));
	}

	[Fact]
	public void And_a_quantity_too_long_to_be_an_int_is_unclear_rather_than_an_overflow()
	{
		var lines = OrderSheet.ParseSheet(new StringReader(
			"Order for: A\nDeliver: B\n2147483648 x milk\n4 x butter\n"));

		Assert.Collection(
			lines,
			static line => Assert.IsType<Customer>(line),
			static line => Assert.IsType<Delivery>(line),
			static line => Assert.Equal(3, Assert.IsType<Unclear>(line).Line),
			static line => Assert.Equal(new Ordered(4, "butter"), line));
	}

	[Fact]
	public void An_order_sheet_reads_its_header_and_its_lines_in_order()
	{
		const string Text =
			"Order for: Hill Street Cafe\n" +
			"Deliver: Monday, before 8\n" +
			"12 x milk 1l\n" +
			"# ask about the croissants\n" +
			"x2 sugar\n" +
			"4 x butter\n";

		Assert.Equal(
			[
				new Customer("Hill Street Cafe"),
				new Delivery("Monday, before 8"),
				new Ordered(12, "milk 1l"),
				new Remark("ask about the croissants"),
				new Unclear(5, "x2 sugar", "Expected end of input, Digit or '#' at 5:1."),
				new Ordered(4, "butter"),
			],
			OrderSheet.ParseSheet(new StringReader(Text)));
	}

	[Fact]
	public void But_a_sheet_without_its_header_is_refused_where_it_is_walked()
	{
		// Asking for the sequence reads nothing; walking it reads the first line and refuses it.
		var lines = OrderSheet.ParseSheet(new StringReader("12 x milk 1l\n"));

		Assert.Throws<FormatException>(() => lines.ToArray());
	}

	[Fact]
	public void A_logbook_reads_its_entries_and_reports_a_bad_line_when_it_reaches_it()
	{
		const string Text =
			"2026-10-01 07:55 press-4 oil topped up\n" +
			"2026-10-1 11:30 press-4 noise from the bearing\n" +
			"2026-10-01 14:05 lathe-1 calibrated\n";

		using var rejected = new StringWriter();

		Logbook.Rejected = rejected;

		try
		{
			using var entries = Logbook.Read(new StringReader(Text)).GetEnumerator();

			Assert.True(entries.MoveNext());
			Assert.Equal(new LogEntry(new DateTime(2026, 10, 1, 7, 55, 0), "press-4", "oil topped up"), entries.Current);
			Assert.Equal("", rejected.ToString());

			Assert.True(entries.MoveNext());
			Assert.Equal(new LogEntry(new DateTime(2026, 10, 1, 14, 5, 0), "lathe-1", "calibrated"), entries.Current);
			Assert.Equal(
				"line 2: Expected Digit at 2:10. (2026-10-1 11:30 press-4 noise from the bearing)",
				rejected.ToString().TrimEnd());

			Assert.False(entries.MoveNext());
		}
		finally
		{
			Logbook.Rejected = null;
		}
	}

	[Theory]
	[InlineData("2026-02-30 09:10")]
	[InlineData("2026-10-32 09:10")]
	[InlineData("2026-10-01 24:00")]
	public void And_a_logbook_stamp_that_is_no_time_is_reported_and_the_next_entry_still_read(string stamp)
	{
		using var rejected = new StringWriter();

		Logbook.Rejected = rejected;

		try
		{
			var entries = Logbook.Read(new StringReader(
				stamp + " press-4 oil topped up\n" +
				"2026-10-01 14:05 lathe-1 calibrated\n")).ToArray();

			Assert.Equal([new LogEntry(new DateTime(2026, 10, 1, 14, 5, 0), "lathe-1", "calibrated")], entries);
			Assert.StartsWith("line 1: ", rejected.ToString(), StringComparison.Ordinal);
		}
		finally
		{
			Logbook.Rejected = null;
		}
	}

	// ── Trading feeds: pipes, CSV, fixed width ───────────────────────────────────

	const string EodText =
		"H|EOD-TRADES|2026-10-02|NORTHBRIDGE SECURITIES\n" +
		"D|T-0101|2026-10-02|2026-10-05|US0378331005|BUY|1200|227.52|USD\n" +
		"D|T-0103|2026-10-02|2026-10-06|GB0002634946|BUY|1,500|7.384|GBP\n" +
		"D|T-0104|2026-10-02|2026-10-05|US5949181045|SELL|800|USD\n" +
		"D|T-0105|2026-1O-02|2026-10-06|NL0010273215|BUY|40|612.10|EUR\n" +
		"D|T-0106|2026-10-02|2026-10-05|US88160R1014|SELL|600|243.85|USD|X\n" +
		"T|5|4140\n";

	[Fact]
	public void An_end_of_day_file_reads_its_trades_and_names_the_field_a_bad_line_broke_in()
	{
		Assert.Equal(
			[
				new EodHeader("EOD-TRADES", "2026-10-02", "NORTHBRIDGE SECURITIES"),
				new EodTrade("T-0101", "2026-10-02", "2026-10-05", "US0378331005", Side.Buy, 1200, 227.52m, "USD"),
				new EodReject(3, 50, "Quantity",  "D|T-0103|2026-10-02|2026-10-06|GB0002634946|BUY|1,500|7.384|GBP",     "Expected '|' at 3:50."),
				new EodReject(4, 54, "Price",     "D|T-0104|2026-10-02|2026-10-05|US5949181045|SELL|800|USD",            "Expected Digit at 4:54."),
				new EodReject(5, 16, "TradeDate", "D|T-0105|2026-1O-02|2026-10-06|NL0010273215|BUY|40|612.10|EUR",       "Expected Digit at 5:16."),
				new EodReject(6, 64, "(extra)",   "D|T-0106|2026-10-02|2026-10-05|US88160R1014|SELL|600|243.85|USD|X", "Expected end of segment at 6:64."),
				new EodTrailer(5, 4140),
			],
			EodTrades.Read(new StringReader(EodText)));
	}

	[Fact]
	public void And_hands_over_the_header_before_it_has_read_the_trades()
	{
		using var writer = new StringWriter();

		TradingFeedGenerator.Write(writer, FeedFormat.Pipe, 5_000, 0, seed: 1);

		var text = writer.ToString();

		using var reader = new StringReader(text);
		using var lines  = EodTrades.Read(reader).GetEnumerator();

		Assert.True(lines.MoveNext());
		Assert.IsType<EodHeader>(lines.Current);

		// Most of the file is still in the reader: the trades are read as they are walked.
		Assert.True(reader.ReadToEnd().Length > text.Length / 2);
	}

	[Fact]
	public void A_corporate_actions_file_unquotes_its_fields_and_loses_one_line_to_an_open_quote()
	{
		const string Text =
			"H,CORPORATE ACTIONS,2026-10-02,Meridian Data Services\n" +
			"D,CA-88121,DE0007236101,\"Siemens AG, Reg.\",DIV,2027-02-06,2027-02-10,5.20,EUR\n" +
			"D,CA-88122,US02079K3059,\"Alphabet Inc. \"\"Class A\"\"\",SPLIT,2026-11-03,2026-11-03,20,\n" +
			"D,CA-88123,GB00BP6MXD84,\"Shell plc,DIV,2026-11-13,2026-12-22,0.358,USD\n" +
			"D,CA-88124,NL0010273215,ASML Holding,DIV,2026-10-28,2026-11-05,1.6O,EUR\n" +
			"D,CA-88126,US0378331005,Apple Inc.,DIV,2026-11-10,2026-11-13,0.26,USD\n" +
			"T,5\n";

		Assert.Equal(
			[
				new ActionHeader("CORPORATE ACTIONS", "2026-10-02", "Meridian Data Services"),
				new CorporateAction("CA-88121", "DE0007236101", "Siemens AG, Reg.", ActionKind.Dividend, "2027-02-06", "2027-02-10", 5.20m, "EUR"),
				new CorporateAction("CA-88122", "US02079K3059", "Alphabet Inc. \"Class A\"", ActionKind.Split, "2026-11-03", "2026-11-03", 20m, ""),
				new ActionReject(4, 71, "Issuer", "D,CA-88123,GB00BP6MXD84,\"Shell plc,DIV,2026-11-13,2026-12-22,0.358,USD", "Expected Character or '\"' at 4:71."),
				new ActionReject(5, 67, "Rate",   "D,CA-88124,NL0010273215,ASML Holding,DIV,2026-10-28,2026-11-05,1.6O,EUR",     "Expected ',' at 5:67."),
				new CorporateAction("CA-88126", "US0378331005", "Apple Inc.", ActionKind.Dividend, "2026-11-10", "2026-11-13", 0.26m, "USD"),
				new ActionTrailer(5),
			],
			CorporateActions.Read(new StringReader(Text)));
	}

	[Fact]
	public void A_confirmation_file_reads_its_columns_and_refuses_a_line_of_the_wrong_length()
	{
		const string Text =
			"HSETTLCONF 20261002NORTH HARBOUR CUSTODY SERVICES\n" +
			"DT-0101      US037833100520261005R000000001200000000027302400USDS\n" +
			"DT-0102      DE000716460020261006D000000000350000000007434000EURP\n" +
			"DT-0104      US594918104520261005D000000000800000000041625600USD\n" +
			"DT-0105      NL001027321520261006R000000000040000000002448400EURSS\n" +
			"T000000004000000000078810400\n";

		var lines = Confirmations.Read(new StringReader(Text)).ToList();

		Assert.Equal(
			[
				new ConfirmHeader("SETTLCONF", "20261002", "NORTH HARBOUR CUSTODY SERVICES"),
				new Confirmation("T-0101", "US0378331005", "20261005", Direction.Receive, 1200, 273024.00m, "USD", SettlementStatus.Settled),
				new Confirmation("T-0102", "DE0007164600", "20261006", Direction.Deliver, 350,  74340.00m,  "EUR", SettlementStatus.Pending),
				new ConfirmReject(4, 65, "Status",  "DT-0104      US594918104520261005D000000000800000000041625600USD",   "Expected 'S', 'P' or 'F' at 4:65."),
				new ConfirmReject(5, 66, "(extra)", "DT-0105      NL001027321520261006R000000000040000000002448400EURSS", "Expected end of segment at 5:66."),
				new ConfirmTrailer(4, 788104.00m),
			],
			lines);

		// The implied decimals are kept: 273024.00, not 273024.
		Assert.Equal("273024.00", ((Confirmation)lines[1]).Amount.ToString(CultureInfo.InvariantCulture));
	}

	[Theory]
	[InlineData(FeedFormat.Pipe)]
	[InlineData(FeedFormat.Csv)]
	[InlineData(FeedFormat.FixedWidth)]
	public void A_generated_feed_reads_back_into_what_was_written(FeedFormat format)
	{
		const int Records = 3_000;
		const int Bad     = 60;

		using var writer = new StringWriter();

		var written = TradingFeedGenerator.Write(writer, format, Records, Bad, seed: 7);
		var lines   = format switch
		{
			FeedFormat.Pipe => EodTrades.Read(new StringReader(writer.ToString())).Cast<object>(),
			FeedFormat.Csv  => CorporateActions.Read(new StringReader(writer.ToString())),
			_               => Confirmations.Read(new StringReader(writer.ToString())),
		};

		var details  = 0L;
		var rejected = new System.Collections.Generic.Dictionary<string, long>(StringComparer.Ordinal);
		var trailer  = -1L;

		foreach (var line in lines)
		{
			switch (line)
			{
				case EodTrade or CorporateAction or Confirmation:
					details++;
					break;

				case EodReject     reject: Count(TradingFeedGenerator.Categorize(reject.Field, reject.Column, reject.Text)); break;
				case ActionReject  reject: Count(TradingFeedGenerator.Categorize(reject.Field, reject.Column, reject.Text)); break;
				case ConfirmReject reject: Count(TradingFeedGenerator.Categorize(reject.Field, reject.Column, reject.Text)); break;

				case EodTrailer     end: trailer = end.Count; Assert.Equal(written.Quantity, end.Quantity); break;
				case ActionTrailer  end: trailer = end.Count;                                               break;
				case ConfirmTrailer end: trailer = end.Count; Assert.Equal(written.Amount, end.Amount);     break;
			}
		}

		void Count(string category)
		{
			rejected[category] = rejected.GetValueOrDefault(category) + 1;
		}

		Assert.Equal(Records, trailer);
		Assert.Equal(Records, details + rejected.Values.Sum());
		Assert.Equal(Bad,     rejected.Values.Sum());
		Assert.Equal(written.BadByCategory.OrderBy(static one => one.Key), rejected.OrderBy(static one => one.Key));
	}

	[Fact]
	public void And_the_same_seed_writes_the_same_file()
	{
		using var first  = new StringWriter();
		using var second = new StringWriter();

		TradingFeedGenerator.Write(first,  FeedFormat.Csv, 500, 10, seed: 3);
		TradingFeedGenerator.Write(second, FeedFormat.Csv, 500, 10, seed: 3);

		Assert.Equal(first.ToString(), second.ToString());
	}

	// ── The feed that logs its rejections instead ────────────────────────────────

	[Fact]
	public void A_rejection_can_leave_by_another_door()
	{
		// §8.3's fourth row: only the good records come back, and the bad ones went to the
		// hook. The array holds `Row` and nothing else — no caller has to filter.
		var (rows, rejected) = LoggingFeedReader.Read(Broken);

		Assert.Equal(["AAPL", "NVDA"], Array.ConvertAll([.. rows], row => row.Symbol));

		var one = Assert.Single(rejected);

		Assert.Equal("Row", one.Rule);
		Assert.Equal(3,     one.Line);
		Assert.Equal("R|MSFT|two hundred|2026-08-12", one.Text);
		Assert.Equal("Expected Digit at 3:8.", one.Message);
	}

	[Fact]
	public void And_a_whole_feed_reports_nothing()
	{
		Assert.Empty(LoggingFeedReader.Read(Text).Rejected);
	}

	// ── The feed read from a reader ──────────────────────────────────────────────

	[Fact]
	public void A_feed_can_be_read_from_a_reader_a_part_at_a_time()
	{
		// The envelope and the records in one sequence, in the order they were read —
		// which is what makes the trailer checkable at all without holding the file.
		Assert.Equal(
			["FeedOpening", "FeedTrade", "FeedTrade", "FeedTrade", "FeedClosing"],
			[.. StreamingFeedReader.Read(new StringReader(Text))
				.Select(part => part.GetType().Name)]);
	}

	[Fact]
	public void And_adds_up_without_ever_holding_it()
	{
		Assert.Equal((3, 425L), StreamingFeedReader.Total(new StringReader(Text)));
	}

	[Fact]
	public void And_the_trailer_is_checked_against_what_came_before_it()
	{
		Assert.True(StreamingFeedReader.Balances(new StringReader(Text)));

		Assert.False(StreamingFeedReader.Balances(new StringReader(
			Text.Replace("T|3", "T|9", StringComparison.Ordinal))));
	}

	[Fact]
	public void And_records_of_differing_lengths_are_not_lost_at_the_edge()
	{
		// Records all one length keep every window boundary at the same offset inside a
		// record; varying them walks the boundary through every offset there is. That is
		// what a real feed does, and what every fixed-width test here could not reach — a
		// record straddling the end of the buffer was read as a broken one and stepped
		// over, silently, one per window.
		var records = string.Concat(Enumerable.Range(0, 20_000)
			.Select(i => "R|AAPL|" + (i % 1000).ToString(CultureInfo.InvariantCulture) + "|2026-08-12\n"));

		Assert.Equal(
			20_000,
			StreamingFeedReader.Total(new StringReader(
				"H|2026-08-13|ACME\n" + records + "T|20000\n")).Trades);
	}

	[Fact]
	public void And_reads_more_records_than_it_could_hold()
	{
		// The claim streaming exists to make, at a size where holding the input would be a
		// choice rather than an accident: a megabyte of records through a 4 KB window.
		var records = string.Concat(Enumerable.Repeat("R|AAPL|2|2026-08-12\n", 50_000));

		Assert.Equal(
			(50_000, 100_000L),
			StreamingFeedReader.Total(new StringReader(
				"H|2026-08-13|ACME\n" + records + "T|50000\n")));
	}

	[Fact]
	public void A_feed_can_also_be_read_from_a_sequence_of_lines()
	{
		// §6.3 lists `IEnumerable<string>` beside `TextReader`, and the difference between
		// them is one character: a reader carries its terminators and a sequence of lines
		// has had them taken off, so they are put back.
		var lines = new[] { "H|2026-08-13|ACME", "R|AAPL|100|2026-08-12", "T|1" };

		Assert.Equal(
			["FeedOpening", "FeedTrade", "FeedClosing"],
			[.. StreamingFeedReader.Read(lines).Select(part => part.GetType().Name)]);
	}

	[Fact]
	public void And_reads_the_same_things_a_reader_would()
	{
		// The same feed, given both ways. What comes back may not depend on which door it
		// came in by.
		Assert.Equal(
			[.. StreamingFeedReader.Read(new StringReader(Text)).Select(part => part.ToString())],
			[.. StreamingFeedReader.Read(Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
				.Select(part => part.ToString())]);
	}

	[Fact]
	public void And_the_reader_is_only_read_as_the_sequence_is_walked()
	{
		// Lazy, which is what "the result is walked once" in §6.3 means. Nothing is read
		// until the first `MoveNext`, so a malformed feed does not throw where it was
		// asked for.
		var sequence = StreamingFeedReader.Read(new StringReader("nonsense\n"));

		Assert.Throws<FormatException>(() => sequence.ToArray());
	}

	[Fact]
	public void Records_can_be_read_out_of_a_feed_that_is_not_whole()
	{
		// No header, no trailer, and a line that is not a record at all — `find all`
		// passes over what it cannot match and says nothing about it.
		Assert.Equal(
			["AAPL", "MSFT"],
			Array.ConvertAll(
				[.. FeedReader.ReadRecords(
					"R|AAPL|100|2026-08-12\n" +
					"what is this line\n" +
					"R|MSFT|250|2026-08-12\n")],
				trade => trade.Symbol));
	}

	// ── The JSON parser ──────────────────────────────────────────────────────────

	/// <summary>
	/// A space on the left of a separator, which is where the `List` idiom used to fail.
	/// </summary>
	/// <remarks>
	/// §4.5 inserts trivia between the operands of a sequence and nowhere else, so the
	/// turns of `item & (sep & item)*` are unspaced and only the first one gets its leading
	/// whitespace — from the sequence around the repetition. Written that way the rule reads
	/// `[1, 2, 3]` and refuses `[1, 2 , 3]`, silently and only from the third item on. Both
	/// the specification's example and this parser were written that way until a grammar of
	/// the notation itself was written in it.
	/// </remarks>
	[Theory]
	[InlineData("[1,2,3]")]
	[InlineData("[1, 2, 3]")]
	[InlineData("[1, 2 , 3]")]
	[InlineData("[1 , 2 , 3]")]
	[InlineData("{\"a\": 1, \"b\": 2 , \"c\": 3}")]
	public void Json_reads_a_list_however_it_is_spaced(string text)
	{
		Assert.True(JsonParser.TryParseJson(text).IsSuccess, text);
	}

	[Fact]
	public void Json_reads_a_document_of_every_kind_of_value()
	{
		var read = (JsonObject)JsonParser.Read(
			"""
			{
				"name":    "a \"quoted\" name",
				"count":   42,
				"ratio":   0.25,
				"ok":      true,
				"missing": null,
				"items":   [1, "two", false, {"deep": []}]
			}
			""");

		Assert.Equal("a \\\"quoted\\\" name", ((JsonText)read["name"]!).Text);
		Assert.Equal(42,    ((JsonNumber)read["count"]!).Value);
		Assert.Equal(0.25,  ((JsonNumber)read["ratio"]!).Value);
		Assert.True(((JsonBool)read["ok"]!).Value);
		Assert.IsType<JsonNull>(read["missing"]);

		var items = (JsonArray)read["items"]!;

		Assert.Equal(4, items.Items.Count);
		Assert.Empty(((JsonArray)((JsonObject)items.Items[3])["deep"]!).Items);
	}

	[Fact]
	public void And_an_empty_object_and_array_are_documents_too()
	{
		Assert.Empty(((JsonObject)JsonParser.Read("{}")).Members);
		Assert.Empty(((JsonArray)JsonParser.Read("[ ]")).Items);
	}

	[Fact]
	public void And_what_is_not_JSON_is_refused()
	{
		Assert.Throws<FormatException>(() => JsonParser.Read("{\"a\": }"));
	}

	// ── The CSV with no `=>` in it (§7.3) ────────────────────────────────────────

	[Fact]
	public void A_row_is_built_by_the_constructor_its_captures_cover()
	{
		var trades = TypedCsv.Read(
			"""
			AAPL,100,2026-08-12
			MSFT,250,2026-08-13

			""");

		Assert.Equal(["AAPL", "MSFT"], trades.Select(trade => trade.Symbol));
		Assert.Equal([100, 250],       trades.Select(trade => trade.Size));
		Assert.Equal(new DateOnly(2026, 8, 12), trades[0].On);
	}

	[Fact]
	public void And_the_same_feed_streams_a_record_at_a_time()
	{
		// §6.3 and §7.3 in one place: the window hands back records built by a constructor
		// it knows nothing about. Nothing in the grammar asked for the overload — a rule
		// that reads a bounded amount per record gets one.
		var reader = new StringReader(
			"""
			AAPL,100,2026-08-12
			MSFT,250,2026-08-13

			""");
		var read   = 0;

		foreach (var trade in TypedCsv.Read(reader))
		{
			Assert.Equal(read == 0 ? "AAPL" : "MSFT", trade.Symbol);

			read++;
		}

		Assert.Equal(2, read);
	}

	[Fact]
	public void And_a_type_with_no_constructor_is_written_into()
	{
		var session = TypedCsv.ReadSession(
			"""
			2026-08-12/2026-08-13

			""");

		Assert.Equal(new DateOnly(2026, 8, 12), session.Opened);
		Assert.Equal(new DateOnly(2026, 8, 13), session.Closed);

		// Neither captured nor required, so the type's own default survives.
		Assert.Equal("", session.Note);
	}

	// ── The XML parser ───────────────────────────────────────────────────────────

	[Fact]
	public void Xml_reads_elements_attributes_and_text()
	{
		var root = XmlParser.Read("""<a x="1" y='2'><b>text</b><c/></a>""");

		Assert.Equal("a", root.Name);
		Assert.Equal("1", root["x"]);
		Assert.Equal("2", root["y"]);
		Assert.Equal(["b", "c"], root.Elements.Select(element => element.Name));
		Assert.Equal("text", ((XmlText)root.Elements.First().Children.Single()).Text);
		Assert.Empty(root.Elements.Last().Children);
	}

	[Fact]
	public void And_a_closing_tag_has_to_close_the_element_it_is_in()
	{
		// The `when` doing the one thing no amount of grammar can say. Saying no is an
		// ordinary non-match, so this is not an element at all rather than a wrong one.
		Assert.Throws<FormatException>(static () => XmlParser.Read("<a></b>"));

		// And the same names nested still close in order.
		Assert.Equal("a", XmlParser.Read("<a><a></a></a>").Elements.Single().Name);

		// A space before the closing bracket is XML's to allow, so it is written down.
		Assert.Equal("1", XmlParser.Read("""<a x="1" ></a >""")["x"]);
	}

	[Fact]
	public void And_whitespace_inside_an_element_is_text_because_in_XML_it_is()
	{
		// Not a decision this grammar makes lightly: content is `[^ '<']+`, so the run
		// between two tags is text whatever it holds. XML says the same — whitespace
		// between elements is a text node, and throwing it away is a reader's choice
		// rather than a parser's.
		Assert.Equal(
			["  ", "  "],
			XmlParser.Read("<a>  <b/>  </a>").Children.OfType<XmlText>().Select(text => text.Text));

		Assert.Equal(" a b ", ((XmlText)XmlParser.Read("<a> a b </a>").Children.Single()).Text);
	}

	// ── The Markdown parser ──────────────────────────────────────────────────────

	[Fact]
	public void Markdown_reads_a_document_into_blocks()
	{
		var blocks = MarkdownParser.Blocks(
			"# Title\n" +
			"\n" +
			"some text\n" +
			"- one\n" +
			"- two\n" +
			"\n" +
			"```csharp\n" +
			"var x = 1;\n" +
			"```\n").ToArray();

		var heading = Assert.IsType<MarkdownHeading>(blocks[0]);

		Assert.Equal(1, heading.Level);
		Assert.Equal("Title", heading.Text);

		Assert.Equal("some text", Assert.IsType<MarkdownParagraph>(blocks[1]).Text);
		Assert.Equal(["one", "two"], Assert.IsType<MarkdownList>(blocks[2]).Items);
		Assert.Equal(["var x = 1;"], Assert.IsType<MarkdownCode>(blocks[3]).Lines);
	}

	[Fact]
	public void And_the_level_of_a_heading_is_how_many_hashes_it_had()
	{
		Assert.Equal(
			[1, 3],
			MarkdownParser.Blocks("# a\n### b\n").OfType<MarkdownHeading>().Select(h => h.Level));
	}

	[Fact]
	public void And_a_line_that_is_none_of_the_others_is_a_paragraph()
	{
		// Ordered choice is the whole definition: `#nope` has no space after the hash, so
		// it is not a heading, and nothing else claims it either.
		Assert.Equal(
			"#nope",
			Assert.IsType<MarkdownParagraph>(MarkdownParser.Blocks("#nope\n").Single()).Text);
	}

	[Fact]
	public void And_nesting_goes_as_deep_as_the_stack_allows()
	{
		// Recursion between rules is ordinary C# recursion — `Value` calls `Array` calls
		// `Value` — so depth costs frames rather than heap. docs/status.md puts the ceiling
		// at about 2700 for a single rule; this is well inside it and passes through three
		// rules per level, which is the shape a real document has.
		const int depth = 200;

		var text = new string('[', depth) + "1" + new string(']', depth);
		var read = JsonParser.Read(text);

		for (var i = 0; i < depth; i++)
			read = Assert.IsType<JsonArray>(read).Items.Single();

		Assert.Equal(1, Assert.IsType<JsonNumber>(read).Value);
	}

	[Fact]
	public void And_an_unclosed_document_says_where_it_stopped_being_one()
	{
		// The position is what a reader needs from a format with no recovery in it: the
		// parse ran out of ways through the rule at the end of the input.
		var error = Assert.Throws<FormatException>(static () => JsonParser.Read("""{"a": [1, 2"""));

		Assert.Contains("11", error.Message, StringComparison.Ordinal);
	}

	// ── The read-only SQL guard ──────────────────────────────────────────────────

	[Theory]
	[InlineData("select * from t")]
	[InlineData("SELECT a, b FROM t WHERE x = 1")]
	[InlineData("with c as (select 1) select * from c")]
	[InlineData("select 'a''; drop table t --' from t")]     // the escaped quote
	[InlineData("select \"insert\" from t")]                  // a quoted identifier
	[InlineData("select [delete] from t")]                   // and the other spelling
	[InlineData("select 1 -- drop table t")]                 // inside a line comment
	[InlineData("select 1 /* update t set x = 1 */")]        // and a block one
	[InlineData("select into_stock from t")]                 // `into` is not a word here
	[InlineData("select * from t;")]
	public void Reads_only(string sql)
	{
		Assert.True(SqlReadOnly.IsReadOnly(sql), sql);
	}

	[Theory]
	[InlineData("insert into t values (1)")]
	[InlineData("select * into other from t")]               // the one that hides in a select
	[InlineData("SELECT * INTO other FROM t")]
	[InlineData("select 1; drop table t")]                   // a second statement
	[InlineData("select 1;drop table t")]
	[InlineData("update t set x = 1")]
	[InlineData("delete from t")]
	[InlineData("truncate table t")]
	[InlineData("exec sp_who")]
	[InlineData("execute sp_who")]
	[InlineData("select * from t; -- and then\ndrop table t")]
	[InlineData("drop table t -- select")]
	public void Cannot_be_shown_to_read_only(string sql)
	{
		Assert.False(SqlReadOnly.IsReadOnly(sql), sql);
	}

	[Theory]
	[InlineData("select '/*' from t")]
	[InlineData("select '--' from t")]
	[InlineData("select ';drop table t' from t")]
	[InlineData("select 1 -- it's fine")]
	[InlineData("select 1 /* it's fine */")]
	[InlineData("select '''' from t")]
	[InlineData("select 1 /* unterminated")]
	public void Reads_only_across_the_awkward_ones(string sql)
	{
		Assert.True(SqlReadOnly.IsReadOnly(sql), sql);
	}

	[Theory]
	[InlineData("select/*c*/into other from t")]
	[InlineData("select 1 /* /* */ drop table t */")]
	[InlineData("select 1 /* drop table t")]
	[InlineData("select 'unterminated")]
	public void Refused_when_it_cannot_be_sure(string sql)
	{
		Assert.False(SqlReadOnly.IsReadOnly(sql), sql);
	}

	// ── The INI reader ───────────────────────────────────────────────────────────

	[Fact]
	public void Ini_comes_back_as_the_lookup_a_caller_wants()
	{
		var ini = IniParser.Read(
			"""
			name = global one
			; a comment
			[server]
			host = example.com
			port = 8080

			# another comment
			[client]
			retries = 3
			""".ReplaceLineEndings("\n"));

		Assert.Equal("global one",  ini[""]["name"]);
		Assert.Equal("example.com", ini["server"]["host"]);
		Assert.Equal("8080",        ini["server"]["port"]);
		Assert.Equal("3",           ini["client"]["retries"]);
		Assert.Equal(["server", "client"], ini.Sections);
	}

	[Fact]
	public void And_a_value_keeps_what_INI_has_no_way_to_escape()
	{
		// No escaping in the format, so `;` and `=` inside a value are part of it. A reader
		// that treated `;` as a comment would silently truncate a path list.
		Assert.Equal(
			"C:\a;C:\b",
			IniParser.Read("path = C:\a;C:\b")[""]["path"]);
	}

	[Fact]
	public void And_a_later_key_wins_the_way_every_INI_reader_does()
	{
		Assert.Equal("second", IniParser.Read("k = first\nk = second")[""]["k"]);
	}

	[Fact]
	public void And_a_section_nobody_wrote_is_empty_rather_than_missing()
	{
		Assert.Empty(IniParser.Read("[a]\nx = 1")["absent"]);
	}

	// ── HTTP header fields ───────────────────────────────────────────────────────

	[Fact]
	public void Headers_come_back_as_a_lookup_that_ignores_case()
	{
		var headers = HttpParser.Read(
			"Host: example.com\n"
			+ "Content-Type: text/plain; charset=utf-8\n");

		Assert.Equal("example.com", headers["Host"]);
		Assert.Equal("text/plain; charset=utf-8", headers["content-type"]);
		Assert.Equal(["Host", "Content-Type"], headers.Names);
	}

	[Fact]
	public void And_a_value_may_continue_on_the_next_line()
	{
		// The one thing this format has that the others do not: a line starting with a
		// space is the rest of the field above it, not a field of its own.
		Assert.Equal(
			"a long subject continued here",
			HttpParser.Read("Subject: a long subject\n continued here\n")["Subject"]);
	}

	[Fact]
	public void And_a_repeated_field_is_one_value_with_commas()
	{
		// RFC 7230 says repeats mean a list, which is not the same as the last one winning.
		Assert.Equal(
			"gzip, br",
			HttpParser.Read("Accept-Encoding: gzip\nAccept-Encoding: br\n")["Accept-Encoding"]);
	}

	[Fact]
	public void And_a_field_nobody_sent_is_null_rather_than_empty()
	{
		Assert.Null(HttpParser.Read("Host: a\n")["Absent"]);
	}

	// ── Fixed-width records ─────────────────────────────────────────────────────

	[Fact]
	public void Fixed_width_fields_are_found_by_counting()
	{
		var rows = FixedWidth.Read(
			"000123ACME CORP           20260816USD000001250000|EQ|LDN|ABsettled early\n"
			+ "000124WIDGETS LTD         20260817EUR000000099950|FX|NYC|  \n");

		Assert.Equal(2, rows.Count);
		Assert.Equal("ACME CORP", rows[0].Name);            // padding is not data
		Assert.Equal(123m, rows[0].Id);
		Assert.Equal(new DateOnly(2026, 8, 16), rows[0].On);
		Assert.Equal("USD", rows[0].Currency);
		Assert.Equal(12500.00m, rows[0].Amount);            // minor units, once
		Assert.Equal(999.50m, rows[1].Amount);
	}

	[Fact]
	public void And_a_record_a_column_short_is_refused()
	{
		// The failure this format is prone to: one column missing reads every later field
		// wrong. `{n}` is exact, so it fails at the field that ran out instead.
		Assert.Throws<FormatException>(static () =>
			FixedWidth.Read("000123ACME CORP           2026\n"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void And_a_date_that_does_not_exist_is_a_refusal_at_the_end_of_its_digits(bool onTape)
	{
		// Eight digits that are no date: the line is refused where the guard looked, after the digits,
		// on either carrier, and nothing the grammar constructs throws on the way.
		var (ok, position) = TryFixedWidth(onTape, "000123ACME CORP           20261340USD000001250000|EQ|LDN|ABsettled early\n");

		Assert.False(ok);
		Assert.Equal(34, position);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void And_a_line_that_ends_right_after_its_date_is_a_refusal_at_the_missing_currency(bool onTape)
	{
		var (ok, position) = TryFixedWidth(onTape, "000123ACME CORP           20260816\n");

		Assert.False(ok);
		Assert.Equal(35, position);
	}

	static (bool Ok, long Position) TryFixedWidth(bool onTape, string text)
	{
		if (onTape)
		{
			var match = FixedWidth.Tape.TryParseFeed(text);

			return (match.IsSuccess, match.Position);
		}

		var immediate = FixedWidth.TryParseFeed(text);

		return (immediate.IsSuccess, immediate.Position);
	}

	[Fact]
	public void And_fixed_columns_mix_with_delimited_and_a_ragged_last_one()
	{
		// Nothing in the language knows about columns: a width is `{n}` and a delimiter is
		// a literal, so one record may hold both — and a trailing field that stops where
		// its content stops is `*` rather than `{n}`.
		var rows = FixedWidth.Read("000123ACME CORP           20260816USD000001250000|EQ|LDN|ABsettled early\n" + "000124WIDGETS LTD         20260817EUR000000099950|FX|NYC|  \n");

		Assert.Equal("EQ",  rows[0].Desk);
		Assert.Equal("LDN", rows[0].Book);
		Assert.Equal("AB",  rows[0].Flags);
		Assert.Equal("settled early", rows[0].Note);
		Assert.Equal("",    rows[1].Note);            // the ragged one, absent entirely
	}

	// ── Netstrings: a length that decides how much to read ──────────────────────

	[Fact]
	public void A_frame_says_how_long_it_is()
	{
		// The one shape a grammar cannot express: the count comes from the input rather
		// than from the call site, so §7.1 hands that one step to C# and keeps the rest.
		Assert.Equal(["hello", "goodbye", ""], Netstrings.Read("5:hello,7:goodbye,0:,"));
	}

	[Theory]
	[InlineData("5:hell,")]          // the length overruns what is there
	[InlineData("5:hello")]          // no terminator
	[InlineData("5hello,")]          // no colon
	[InlineData(":hello,")]          // no length
	[InlineData("99:hello,")]        // a length past the end of the input
	public void And_a_frame_that_is_not_one_is_refused(string text)
	{
		Assert.Throws<FormatException>(() => Netstrings.Read(text));
	}

	[Fact]
	public void And_the_payload_is_whatever_the_length_said()
	{
		// Including the characters that would end a frame if the length had not spoken
		// first — which is the whole reason a format counts instead of delimiting.
		Assert.Equal(["a,b:c"], Netstrings.Read("5:a,b:c,"));
	}

	// ── The filter language ─────────────────────────────────────────────────────

	static readonly IReadOnlyDictionary<string, object?> Row =
		new Dictionary<string, object?>
		{
			["Price"]        = 25,
			["Country"]      = "UK",
			["Discontinued"] = false,
			["Note"]         = null,
		};

	[Theory]
	[InlineData("Price > 10", true)]
	[InlineData("Price < 10", false)]
	[InlineData("Price >= 25 AND Country = 'UK'", true)]
	[InlineData("Country IN ('UK', 'DE')", true)]
	[InlineData("Country IN ('FR', 'DE')", false)]
	[InlineData("NOT Discontinued", true)]
	[InlineData("Note = null", true)]
	[InlineData("Note <> null", false)]
	[InlineData("Missing > 1", false)]
	public void A_filter_answers_about_a_row(string text, bool expected)
	{
		Assert.True(expected == Filter.Read(text).Matches(Row), text);
	}

	[Fact]
	public void And_AND_binds_tighter_than_OR()
	{
		// `a OR b AND c` is `a OR (b AND c)`, which the strengths say and the tree shows.
		var any = Assert.IsType<Any>(Filter.Read("Price < 1 OR Price > 10 AND Country = 'UK'"));

		Assert.IsType<All>(any.Right);
		Assert.True(any.Matches(Row));
	}

	[Fact]
	public void And_brackets_say_the_other_grouping()
	{
		Assert.False(Filter.Read("(Price < 1 OR Price > 10) AND Country = 'FR'").Matches(Row));
	}

	[Fact]
	public void And_a_quoted_value_keeps_what_is_inside_it()
	{
		// `''` is one quote, the same convention SQL uses.
		Assert.Equal(
			"it's",
			Assert.IsType<Compare>(Filter.Read("Note = 'it''s'")).Value);
	}

	[Fact]
	public void And_a_name_is_its_characters_without_the_space_after_them()
	{
		// A name of one letter took the space after it, the seam between its first character
		// and the rest standing inside its braces, and a space between letters was part of it.
		Assert.Equal("a", Assert.IsType<Compare>(Filter.Read("a = 1")).Field);
		Assert.Equal("a", Assert.IsType<Truth>(Filter.Read("a ")).Field);
		Assert.ThrowsAny<Exception>(() => Filter.Read("a bc = 1"));
	}

	// ── FIX ──────────────────────────────────────────────────────────────────────

	const string Order = "8=FIX.4.4|9=65|35=D|49=SENDER|56=TARGET|11=ORD1|55=AAPL|54=1|38=100|44=150.25|10=040|";

	[Fact]
	public void A_FIX_message_comes_back_as_fields_and_as_names()
	{
		var order = FixParser.Read(Order);

		Assert.Equal("D",      order.Type);
		Assert.Equal("AAPL",   order.Symbol);
		Assert.Equal("SENDER", order.Sender);
		Assert.Equal(150.25m,  order.Price);
		Assert.Equal(100m,     order.Quantity);

		// In order, because FIX lets a tag repeat and order is what tells them apart.
		Assert.Equal("8", order.Fields[0].Tag);
		Assert.Equal("10", order.Fields[^1].Tag);
	}

	[Fact]
	public void And_the_checksum_is_arithmetic_rather_than_shape()
	{
		// A sum over the bytes before tag 10, which no grammar can express — the extent
		// comes across as text and the sum is taken in C#.
		Assert.True(FixParser.Read(Order).ChecksumHolds);
		Assert.False(FixParser.Read(Order.Replace("10=040", "10=999")).ChecksumHolds);
	}

	[Fact]
	public void And_the_real_separator_is_SOH_rather_than_the_bar()
	{
		// `|` is what logs print; the wire carries 0x01, and the grammar reads both. The
		// escape is written `` rather than pasted in, so the character stays visible
		// to whoever reads the grammar next.
		Assert.Equal(
			"AAPL",
			FixParser.Read("35=D55=AAPL")["55"]);
	}

	[Fact]
	public void And_a_value_may_hold_anything_but_the_separator()
	{
		// Which is why the separator is a control character: `58=a=b c` is one value.
		Assert.Equal("a=b c", FixParser.Read("35=D|58=a=b c|")["58"]);
	}

	// ── YAML by indentation ─────────────────────────────────────────────────────

	[Fact]
	public void Nesting_goes_as_deep_as_the_indentation_does()
	{
		// The grammar reads lines and captures each indent as text; the tree is a stack in
		// C#. Depth is unbounded because nothing in the grammar counts it.
		var root = YamlLite.Read(
			"server:\n"
			+ "  host: example.com\n"
			+ "  ports:\n"
			+ "    http: 80\n"
			+ "    https: 443\n"
			+ "client:\n"
			+ "  retries: 3\n");

		Assert.Equal("example.com", root["server"]["host"].Value);
		Assert.Equal("443", root["server"]["ports"]["https"].Value);
		Assert.Equal("3", root["client"]["retries"].Value);
		Assert.Equal(["server", "client"], root.Children.Keys);
	}

	[Fact]
	public void And_a_level_is_whatever_width_the_file_uses()
	{
		// Nothing decides that a level is two spaces: the tree compares one indent with
		// another, so a file indented by four reads the same way.
		Assert.Equal(
			"1",
			YamlLite.Read("a:\n" + "    b:\n" + "        c: 1\n")["a"]["b"]["c"].Value);
	}

	[Fact]
	public void And_a_missing_key_is_an_empty_node_rather_than_null()
	{
		Assert.Equal("", YamlLite.Read("a: 1\n")["b"]["c"].Value);
	}

	// ── Selectors: postfix chains, which is indirect left recursion ─────────────

	[Theory]
	[InlineData("orders", "orders")]
	[InlineData("orders.total", "orders|.total")]
	[InlineData("orders[2]", "orders|[2]")]
	[InlineData("total(net)", "total|(net)")]
	[InlineData("orders[2].lines.total(net)", "orders|[2]|.lines|.total|(net)")]
	public void A_selector_is_the_chain_of_steps_it_reads_as(string text, string expected)
	{
		// `Applied` reaches itself through `Selector`, which only forwards, so the
		// recursion is made direct and folded — and the steps come back in the order they
		// were written, because a fold is left-associative.
		Assert.Equal(expected, string.Join("|", Selectors.Steps(Selectors.ParseSelector(text))));
	}

	[Fact]
	public void And_reads_the_same_however_it_is_spaced()
	{
		// The steps are the same steps; their text is the extent each matched, and a seam
		// sits inside a step rather than between the two operands of one (§4.5) — so the
		// space after the dot belongs to `.b`, which is what "the text it matched" means.
		Assert.Equal(
			"a|. b|[1]",
			string.Join("|", Selectors.Steps(Selectors.ParseSelector("a . b [1]"))));
	}

	[Fact]
	public void And_writing_it_again_gives_back_what_was_read()
	{
		Assert.Equal("orders[2].lines", Selectors.Written(Selectors.ParseSelector("orders[2].lines")));
	}

	// ── A node the API does not have (ExtensionNodeExample) ──────────────────────

	/// <summary>
	/// The tree holds the node the grammar built, not what it becomes.
	/// </summary>
	/// <remarks>
	/// The claim the example is for: a `=&gt;` may build any <c>Expression</c>, including
	/// one `System.Linq.Expressions` has no factory for — because an extension node is
	/// reached by deriving rather than by calling, and nothing in the notation or the
	/// generator has an opinion about which of those a construction did.
	/// </remarks>
	[Fact]
	public void A_construction_may_build_a_node_the_API_has_no_factory_for()
	{
		var tree = ClampedExample.Read("clamp(x, 0, 10)");

		var clamp = Assert.IsType<ClampExpression>(tree.Body);

		Assert.Equal(Linq.ExpressionType.Extension, clamp.NodeType);
		Assert.True(clamp.CanReduce);
		Assert.Equal("clamp(x, 0, 10)", clamp.ToString());
	}

	[Theory]
	[InlineData(-5, 0)]
	[InlineData(3, 3)]
	[InlineData(15, 10)]
	public void And_it_becomes_ordinary_nodes_where_something_asks(int argument, int expected)
	{
		// `Compile` is the something. Until it ran, nothing had expanded the node — and
		// the test above is what says so.
		Assert.Equal(
			expected,
			ClampedExample.Read("clamp(x, 0, 10)").Compile().DynamicInvoke(argument));
	}

	[Fact]
	public void And_it_is_rewritten_like_any_other_node()
	{
		// What `VisitChildren` is for: a visitor that knows nothing about clamping still
		// replaces the operands inside one, and gets a clamp back rather than a clamp that
		// quietly kept what it had.
		Assert.Equal(
			"clamp(x, 1, 11)",
			new Raise().Visit(ClampedExample.Read("clamp(x, 0, 10)").Body)!.ToString());
	}

	[Fact]
	public void And_it_composes_with_the_nodes_that_do_have_factories()
	{
		Assert.Equal(
			13,
			ClampedExample.Read("clamp(x, 0, 10) + 3").Compile().DynamicInvoke(15));
	}

	/// <summary>Every constant one higher, which knows nothing about clamping.</summary>
	sealed class Raise : Linq.ExpressionVisitor
	{
		protected override Linq.Expression VisitConstant(Linq.ConstantExpression node)
		{
			return Linq.Expression.Constant((int)node.Value! + 1);
		}
	}

	[Fact]
	public void A_parameterized_rule_is_published_without_a_rule_to_wrap_it()
	{
		// `parse (b: Bracketed(Digits, '[', ']') => @(b)) as ParseSubscript : @string`:
		// the directive names the expression, and the type is what makes the `=>` legal.
		Assert.Equal("[42]", Selectors.ParseSubscript("[42]"));
	}

	// ── A query read over tokens ─────────────────────────────────────────────────

	/// <summary>`Lexical = true`: a lexer makes the tokens and the rules read those.</summary>
	[Fact]
	public void A_query_is_read_over_tokens()
	{
		var query = TokenizedQuery.ParseQuery("select a, b from users where a = 1");

		Assert.Equal(["a", "b"], query.Columns);
		Assert.Equal("users", query.Table);
		Assert.Equal(new Comparison("a", "=", "1"), query.Where);
	}

	/// <summary>Keywords fold case, `--` is trivia, and a `where` is optional.</summary>
	[Fact]
	public void And_case_and_comments_are_the_lexers_business()
	{
		var query = TokenizedQuery.ParseQuery("SELECT id FROM t -- a comment");

		Assert.Equal(["id"], query.Columns);
		Assert.Null(query.Where);
	}

	/// <summary>
	/// `&lt;&gt;` is one token because the lexical rules say so — over characters the two
	/// alternatives would have to be ordered, and here their order says nothing.
	/// </summary>
	[Theory]
	[InlineData("select a from t where a <> 1", "<>")]
	[InlineData("select a from t where a < 1", "<")]
	public void And_the_lexer_settles_the_longest_match(string text, string op)
	{
		Assert.Equal(op, TokenizedQuery.ParseQuery(text).Where!.Op);
	}

	/// <summary>A keyword is a whole word (§4.6), so this one is an identifier.</summary>
	[Fact]
	public void And_a_keyword_ends_where_a_word_does()
	{
		Assert.False(TokenizedQuery.TryParseQuery("selectx a from t").IsSuccess);
	}

	// ── One library, two grammars written on it ──────────────────────────────────

	/// <summary>The same lexemes, arriving under the name each includer chose.</summary>
	[Fact]
	public void One_library_serves_two_grammars()
	{
		Assert.Equal(
			[new Setting("name", "\"a b\""), new Setting("port", "8080"), new Setting("mode", "fast")],
			SettingsFile.ParseSettings("name = \"a b\"\nport = 8080\nmode = fast\n"));

		Assert.Equal(
			[new FilterTest("age", ">", "18"), new FilterTest("score", "=", "100")],
			FilterFile.ParseFilter("age > 18 and score = 100"));
	}

	/// <summary>
	/// And `Word` means two things without either grammar having to say which: the
	/// includer's own, and the library's under the name it was included as.
	/// </summary>
	[Fact]
	public void And_a_name_of_its_own_does_not_collide_with_the_librarys()
	{
		// `and` is the filter's `Word`; `age` and `score` are `Token.Word`.
		Assert.Equal(2, FilterFile.ParseFilter("age > 18 and score = 100").Length);

		// The library is also a parser, for anybody who wants one.
		Assert.Equal("hello", Lexemes.ParseWord("hello"));
		Assert.False(Lexemes.TryParseNumber("12x").IsSuccess);
	}

	// ── The standard library, doing the lexical work ─────────────────────────────

	/// <summary>`using Std;` — whitespace, comments and numbers that are numbers.</summary>
	[Fact]
	public void The_standard_library_reads_a_line_of_measurements()
	{
		var readings = MetricsLine.Read("cpu=0.75 mem=2048 host=\"db-1\" up=36000 # sampled");

		Assert.Equal(0.75m, readings["cpu"]);
		Assert.Equal(2048L, readings["mem"]);
		Assert.Equal("db-1", readings["host"]);
		Assert.Equal(36000L, readings["up"]);
	}

	/// <summary>
	/// The point of `Integer`, `Long` and `Decimal`: what comes back is the number, not
	/// text for somebody to parse again in a culture they have to remember.
	/// </summary>
	[Fact]
	public void And_what_comes_back_is_typed()
	{
		var readings = MetricsLine.Read("ratio=1.5 count=7 name=\"x\"");

		Assert.IsType<decimal>(readings["ratio"]);
		Assert.IsType<long>(readings["count"]);
		Assert.IsType<string>(readings["name"]);
	}


	// ── A parse that remembers what it read ──────────────────────────────────────

	/// <summary>`context`: a name has to be declared before it may be used.</summary>
	[Theory]
	[InlineData("let x = 2; let y = x + 3; y * x", 10)]
	[InlineData("1 + 2 * 3", 7)]
	[InlineData("let a = 4; (a + 1) * 2", 10)]
	public void A_scoped_program_works_out(string program, int expected)
	{
		Assert.Equal(expected, Scoped.ParseProgram(program, new Names()));
	}

	/// <summary>
	/// And a name nobody declared is not a parse. Both of these are the same shape of
	/// text as one that works: what refuses them is what the reading had worked out by
	/// the time it reached the name, which is what a `context` is for.
	/// </summary>
	[Theory]
	[InlineData("y + 1")]
	[InlineData("let x = 1; y")]
	public void And_an_undeclared_name_is_not_one(string program)
	{
		Assert.False(Scoped.TryParseProgram(program, new Names()).IsSuccess);
	}

	/// <summary>Each parse gets its own, so two of them cannot see each other's.</summary>
	[Fact]
	public void And_one_parse_does_not_see_anothers_names()
	{
		Assert.Equal(1, Scoped.ParseProgram("let x = 1; x", new Names()));
		Assert.False(Scoped.TryParseProgram("x", new Names()).IsSuccess);
	}

	// ── A set of characters that is data ─────────────────────────────────────────

	/// <summary>`[@M]`: what a name may hold is what the platform allows.</summary>
	[Fact]
	public void A_path_is_split_into_names_the_platform_would_take()
	{
		Assert.Equal(
			["reports", "2026", "september.txt"],
			FileNames.ParseRoute("reports/2026/september.txt"));

		Assert.Equal("a name with spaces.txt", FileNames.ParseSegment("a name with spaces.txt"));
	}

	/// <summary>
	/// A set is asked one character at a time and a guard about what they came to, which
	/// is why the reserved name and the empty segment are refused by different things.
	/// </summary>
	[Theory]
	[InlineData("CON")]          // the guard: a name Windows keeps
	[InlineData("a//b")]         // and a segment may not be empty
	public void And_what_it_refuses_it_refuses_for_a_reason(string path)
	{
		Assert.False(FileNames.IsUsable(path));
	}

	/// <summary>
	/// And the set itself, asked of the platform rather than of this test: `:` is no
	/// filename character on Windows and an ordinary one elsewhere, which is the whole
	/// reason the example asks a method instead of writing ranges out.
	/// </summary>
	[Fact]
	public void And_the_set_is_whatever_this_platform_says_it_is()
	{
		var invalid = System.IO.Path.GetInvalidFileNameChars()
			.First(one => one != '/');

		Assert.False(FileNames.IsUsable("bad" + invalid + "name"));
		Assert.True(FileNames.IsUsable("bad" + '.' + "name"));
	}


	// ── One grammar, read with locations and without ─────────────────────────────

	const string Settings = "# a comment\nhost = localhost\nport = 8080\n";

	/// <summary>Both readings read the same file the same way.</summary>
	[Fact]
	public void A_config_reads_the_same_either_way()
	{
		Assert.Equal(
			[new Entry("host", "localhost"), new Entry("port", "8080")],
			Config.ParseFile(Settings));

		// Not by record equality: an entry that carries where it was is not equal to
		// one built anywhere else, which is the price of putting the location in the
		// value rather than beside it.
		Assert.Equal(
			[("host", "localhost"), ("port", "8080")],
			Config.Located.ParseFile(Settings).Select(one => (one.Key, one.Value)));
	}

	/// <summary>
	/// And only one of them pays for saying where. `LocationType` is what the second
	/// reading was given and the first was not, so the first calls `Locate` never and
	/// the values carry what the record was constructed with.
	/// </summary>
	[Fact]
	public void And_only_the_located_reading_says_where()
	{
		Assert.All(Config.ParseFile(Settings), entry => Assert.Equal(default, entry.Where));

		var located = Config.Located.ParseFile(Settings);

		Assert.Equal(new At(12, 16), located[0].Where);
		Assert.Equal(new At(29, 11), located[1].Where);
	}

	/// <summary>Which is what it is for: telling somebody where to look.</summary>
	[Fact]
	public void And_that_is_what_a_message_needs()
	{
		Assert.Equal(
			["unknown key 'port' at 3:1"],
			Config.Unknown(Settings, "host"));
	}

	/// <summary>`: @SourceSpan` — the same question, asked of one rule and much smaller.</summary>
	[Fact]
	public void And_a_rule_may_simply_be_its_own_extent()
	{
		var span = Config.ParseKeySpan("host");

		Assert.Equal(0, span.Start);
		Assert.Equal(4, span.Length);
	}


	// ── A mark that holds while something is read ────────────────────────────────

	/// <summary>`state`: a region decides what the same rule builds inside it.</summary>
	[Fact]
	public void A_region_changes_what_is_built_and_not_what_is_read()
	{
		var filter = Filters.ParseFilter("""name = "Bob" and ci(city = "berlin")""");

		Assert.Equal(
			[new Match("name", "Bob", StringComparison.Ordinal),
			 new Match("city", "berlin", StringComparison.OrdinalIgnoreCase)],
			filter);
	}

	/// <summary>
	/// `parserState` is the marks outermost first, so the last is the nearest — which is
	/// the whole of what makes a region nestable.
	/// </summary>
	[Theory]
	[InlineData("""kind = "Draft" """, "Ordinal")]
	[InlineData("""ci(kind = "Draft")""", "OrdinalIgnoreCase")]
	[InlineData("""ci(cs(kind = "Draft"))""", "Ordinal")]
	[InlineData("""cs(ci(kind = "Draft"))""", "OrdinalIgnoreCase")]
	public void And_the_nearest_mark_is_the_one_that_decides(string filter, string how)
	{
		Assert.Equal(how, Filters.ParseFilter(filter)[0].How.ToString());
	}

	/// <summary>And the point of it, from a caller that knows nothing about marks.</summary>
	[Fact]
	public void And_a_row_is_matched_by_what_the_region_said()
	{
		static string? Row(string field)
		{
			return field switch
			{
				"city" => "Berlin",
				"name" => "Bob",
				_ => null,
			};
		}

		Assert.True(Filters.Matches("""ci(city = "berlin")""", Row));
		Assert.False(Filters.Matches("""cs(city = "berlin")""", Row));
		Assert.True(Filters.Matches("""name = "Bob" and ci(city = "BERLIN")""", Row));
	}

}
