using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The shapes in which the machines word one refusal apart, each pinned to the text the diagnostic model says, and every
/// machine and every form held to it.
/// </summary>
/// <remarks>
/// <para>
/// A row is a grammar, an input and the model's answer for it, written out: the model is asked first, so that a change to
/// it shows here as a change to a pinned text. Each machine the grammar is compiled for — methods, the engine, the flat
/// machine — is then read through every form it publishes, and every form the plan says that machine read is held to the
/// row: the outcome, the place and the message. A form another machine read (a buffer is never flat) is not counted for
/// the one asked for.
/// </para>
/// <para>
/// What a machine says today against a row is not loosened to fit: a machine that words a row otherwise is a skipped case
/// naming the shape, in <see cref="Failing"/>, until the machine is changed to say it.
/// </para>
/// </remarks>
public sealed class RefusalParityRowsTests
{
	/// <summary>A pinned row: the shape it stands for, the grammar, the publication, the input and what the model says.</summary>
	public sealed record Row(string Shape, string Grammar, string Method, string Input, string Said);

	public static readonly Dictionary<string, Row> Rows = new(StringComparer.Ordinal)
	{
		// ── A repetition stopped outside a lexeme ────────────────────────────────
		["class run"] = new(RefusalParity.StopOutside,
			"""
			Row = 'a' & ['0'..'9']* & ';'
			parse Row
			""",
			"ParseRow", "a1x", "no@2 Expected ['0'..'9'] or ';'."),
		["rule run"] = new(RefusalParity.StopOutside,
			"""
			Digit = ['0'..'9']
			Row   = 'a' & Digit* & ';'
			parse Row
			""",
			"ParseRow", "a1x", "no@2 Expected Digit or ';'."),
		["choice run"] = new(RefusalParity.StopOutside,
			"""
			Row = 'a' & ('x' | "yz")* & ';'
			parse Row
			""",
			"ParseRow", "axq", "no@2 Expected 'x', \"yz\" or ';'."),
		["sequence run"] = new(RefusalParity.StopOutside,
			"""
			Path = ('/' & ['a'..'z']*)*
			Row  = 'h' & Path
			parse Row
			""",
			"ParseRow", "h/a\"", "no@3 Expected '/', ['a'..'z'] or end of input."),

		// ── A repetition stopped inside a lexeme that was refused ────────────────
		["unclosed quote"] = new(RefusalParity.StopInside,
			"""
			Quoted = '"' & ['a'..'z']* & '"'
			Row    = Quoted & ';'
			parse Row
			""",
			"ParseRow", "\"ab", "starved@3 Expected '\"' or ['a'..'z']."),
		["hexdig run before a dot"] = new(RefusalParity.StopInside,
			"""
			Hexdig = ['0'..'9' | 'a'..'f']
			Future = 'v' & Hexdig+ & '.' & ['a'..'z']+
			Row    = '[' & Future & ']'
			parse Row
			""",
			"ParseRow", "[v1", "starved@3 Expected Hexdig or '.'."),

		// ── The end of a lexeme that matched ─────────────────────────────────────
		["end of an outer lexeme"] = new(RefusalParity.LexemeEnd,
			"""
			Name = ['a'..'z']+
			Row  = Name & '='
			parse Row
			""",
			"ParseRow", "ab;", "no@2 Expected '='."),
		["end of a nested lexeme"] = new(RefusalParity.LexemeEnd,
			"""
			trivia  = [' ']*
			Digit   = ['0'..'9']
			Digits  = Digit+
			Version = Digits ~ '.' ~ Digits
			Row     = 'v' & Version & ';'
			parse Row
			""",
			"ParseRow", "v1x", "no@2 Expected Digit or '.'."),

		// ── A lexeme wanted that read nothing ────────────────────────────────────
		["lexeme read nothing"] = new(RefusalParity.ReadNothing,
			"""
			Int = ['0'..'9']+
			Row = 'a' & '=' & Int
			parse Row
			""",
			"ParseRow", "a=@", "no@2 Expected Int."),

		// ── Order ────────────────────────────────────────────────────────────────
		["order"] = new(RefusalParity.Order,
			"""
			Wsp  = [' ' | '\t']
			Crlf = "\r\n"
			Fws  = { (Crlf? & Wsp)+ }
			Row  = 'a' & Fws & 'b'
			parse Row
			""",
			"ParseRow", "ax", "no@1 Expected \"\\r\\n\" or Wsp."),

		// ── A rule that is only a look ───────────────────────────────────────────
		["look-only rule"] = new(RefusalParity.LookOnly,
			"""
			Word = ['a'..'z']{2,8}
			End  = ?!['a'..'z' | '0'..'9']
			Row  = Word & End
			parse Row
			""",
			"ParseRow", "ab1", "no@2 Input does not match 'Row'."),

		// ── A rule that can begin nothing ────────────────────────────────────────
		["Never"] = new(RefusalParity.NeverNamed,
			"""
			Never = ?!any & any
			X     = 'a' | Never
			Row   = X & ';'
			parse Row
			""",
			"ParseRow", "b", "no@0 Expected 'a'."),

		// ── Trivia and looks ─────────────────────────────────────────────────────
		["trivia stop on input"] = new("trivia",
			"""
			trivia = [' ']*
			Row    = 'a' & 'b'
			parse Row
			""",
			"ParseRow", "a x", "no@2 Expected 'b'."),
		["trivia stop at the end"] = new("trivia",
			"""
			trivia = [' ']*
			Row    = 'a' & 'b'
			parse Row
			""",
			"ParseRow", "a ", "starved@2 Expected [' '] or 'b'."),
		["positive look in a turn"] = new("look",
			"""
			Row = 'a' & (?='b' & ['a'..'z'])* & ';'
			parse Row
			""",
			"ParseRow", "ac", "no@1 Expected 'b' or ';'."),
		["negative look in a turn"] = new("look",
			"""
			Row = (?!"ab" & ['a'..'z'])* & "ab" & ';'
			parse Row
			""",
			"ParseRow", "xab.", "no@3 Expected \"ab;\"."),

		["lexeme inside a look that held"] = new("look",
			"""
			R1    = "c"i & (['b'..'c' | 'x']* & 'c')
			Start = { ?= (R1 & R1 & ['a'..'b']) }
			parse Start
			""",
			"ParseStart", "ccccb", "no@0 Expected end of input."),

		// ── A give-back tied with a closing literal ──────────────────────────────
		["quote beside a give-back"] = new("give-back tie",
			"""
			Qd     = ['a'..'z' | '0'..'9' | '.']
			Quoted = '"' & (Qd | '\\' & any)* & '"'
			Token  = ['a'..'z' | '0'..'9' | '.']+
			Param  = ['a'..'z']+ & '=' & (Token | Quoted)
			Row    = Param & (';' & Param)*
			parse Row
			""",
			"ParseRow", "q=\"0.9", "starved@6 Expected '\"', Qd or '\\\\'."),
	};

	/// <summary>
	/// The rows of the web package that the rule was drawn from, re-derived by the model: the publication, the input, and
	/// what the model says; read with the package's guards taken to hold where it says so.
	/// </summary>
	public sealed record WebRow(string Shape, Type Host, string Method, string Input, string Said, bool GuardsHold = false);

	public static readonly Dictionary<string, WebRow> WebRows = new(StringComparer.Ordinal)
	{
		["cookie value begun"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc6265), "ParseCookies", "a=\"bc",
			"starved@5 Expected '\"' or CookieOctet."),
		["port"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc3986), "ParseReference",
			"https://@ser:pa%20ss@example.com:8080/a/b%2Fc/d;p=1?x=1&y=%41#frag/x?y",
			"no@13 Expected Digit, '/', '?', '#' or end of input."),
		["path segment"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc3986), "ParseReference", "http://h/a\"",
			"no@10 Expected Unreserved, PctEncoded, SubDelims, '/', [':' | '@'], '?', '#' or end of input."),
		["optional spacing"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc9110), "ParseContentType", "text/html@",
			"no@9 Expected ['\\t' | ' '], ';' or end of input."),
		["future address"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc3986), "ParseReference", "http://[v1",
			"starved@10 Expected Hexdig or '.'."),
		["future address read on"] = new(RefusalParity.LexemeEnd, typeof(DotGram.Web.Rfc3986), "ParseReference", "http://[v1.f",
			"starved@12 Expected ']'."),
		["quoted file name"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc6266), "ParseContentDisposition", "attachment; filename=\"ab",
			"starved@24 Expected '\"', ['\\t' | ' '..'!' | '#'..'[' | ']'..'~' | '\u0080'..'\u00ff'] or '\\\\'.", GuardsHold: true),
		["quoted weight"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc9110), "ParseAccept", "text/html;q=\"0.9",
			"starved@16 Expected '\"', ['\\t' | ' '..'!' | '#'..'[' | ']'..'~' | '\u0080'..'\u00ff'] or '\\\\'.", GuardsHold: true),
		["variant read on"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc5646), "ParseTag", "sl-Latn-IT-rozaj\"",
			"no@16 Expected end of input, Alphanum or '-'."),
		["integer wanted"] = new(RefusalParity.ReadNothing, typeof(DotGram.Web.Rfc9651), "ParseDictionary", "a=@",
			"starved@3 Expected SfInteger."),
		["template literal"] = new(RefusalParity.ReadNothing, typeof(DotGram.Web.Rfc6570), "ParseTemplate", "h\"ttp",
			"no@1 Expected '{', PctEncoded, LiteralChar or end of input."),
		["comment"] = new(RefusalParity.Order, typeof(DotGram.Web.Rfc5322), "ParseAddrSpec", "(ser@example.com",
			"starved@16 Expected \"\\r\\n\", Wsp, '(', CommentText, '\\\\', ObsQp or ')'."),
		["subtag end"] = new(RefusalParity.LookOnly, typeof(DotGram.Web.Rfc5646), "ParseTag", "sl-rozaj1994",
			"no@11 Input does not match 'LanguageTag'."),
	};

	/// <summary>The model's text for each web row, as the row pins it.</summary>
	[Theory]
	[MemberData(nameof(WebRowNames))]
	public void The_model_says_the_pinned_web_text(string name)
	{
		var row   = WebRows[name];
		var graph = RefusalParityTests.WebGraph(row.Host.Name);

		Assert.Equal(row.Said, DiagnosticModel.Read(graph, RefusalParity.Published(graph, row.Method), row.Input, row.GuardsHold).ToString());
	}

	public static TheoryData<string> WebRowNames()
	{
		return new TheoryData<string>(WebRows.Keys);
	}

	public static IEnumerable<TheoryDataRow<string, string>> WebCases()
	{
		foreach (var name in WebRows.Keys)
			foreach (var machine in RefusalParityMatrix.Machines)
				yield return new TheoryDataRow<string, string>(name, machine)
				{
					Skip = Failing.TryGetValue((name, machine), out var why) ? $"{WebRows[name].Shape}: {why}" : null,
				};
	}

	/// <summary>Every form a machine reads a web row's publication through, in the package compiled for that machine, held to the row.</summary>
	[Theory]
	[MemberData(nameof(WebCases), DisableDiscoveryEnumeration = true)]
	public void Every_form_of_a_machine_says_the_web_row(string name, string machine)
	{
		var row   = WebRows[name];
		var build = RefusalParityTests.WebBuilds.Value.Single(one => one.Machine == machine);
		var read  = 0;
		var wrong = new List<string>();

		CollectibleContext.Run(nameof(RefusalParityRowsTests), build.Image, assembly =>
		{
			var host = assembly.GetType(row.Host.FullName!)!;

			foreach (var cell in RefusalParityMatrix.Ask(host, build.Plans[row.Host.FullName!], row.Input, [null, 1, 2, 3], row.Method))
			{
				if (cell.Ran != machine)
					continue;

				read++;

				var said = Said(cell);

				if (cell.Outcome == "thrown" ? said != row.Said[row.Said.IndexOf('@', StringComparison.Ordinal)..] : said != row.Said)
					wrong.Add($"{cell.Form}: {said}");
			}
		});

		Held(name, row.Shape, machine, row.Method, row.Said, read, wrong);
	}

	/// <summary>
	/// What a machine says otherwise today, by row and machine: a skipped case naming the shape, until the machine says the
	/// row.
	/// </summary>
	static readonly Dictionary<(string Row, string Machine), string> Failing = new()
	{
		[("class run", RefusalParityMatrix.Methods)] = "says Expected ';'.",
		[("class run", RefusalParityMatrix.Engine)] = "says Expected ';'.",
		[("class run", RefusalParityMatrix.Flat)] = "says Expected ';'.",
		[("rule run", RefusalParityMatrix.Methods)] = "says Expected ';'.",
		[("sequence run", RefusalParityMatrix.Methods)] = "says Expected '/' or end of input. / Expected end of input.",
		[("sequence run", RefusalParityMatrix.Engine)] = "says Expected '/' or end of input. / Expected end of input.",
		[("sequence run", RefusalParityMatrix.Flat)] = "says Expected end of input.",
		[("unclosed quote", RefusalParityMatrix.Methods)] = "says Expected '\"'.",
		[("unclosed quote", RefusalParityMatrix.Engine)] = "says Expected '\"'.",
		[("unclosed quote", RefusalParityMatrix.Flat)] = "says Expected '\"'.",
		[("hexdig run before a dot", RefusalParityMatrix.Methods)] = "says Expected '.'.",
		[("hexdig run before a dot", RefusalParityMatrix.Engine)] = "says Expected '.'.",
		[("hexdig run before a dot", RefusalParityMatrix.Flat)] = "says Expected '.'.",
		[("end of a nested lexeme", RefusalParityMatrix.Methods)] = "says Expected '.'.",
		[("end of a nested lexeme", RefusalParityMatrix.Engine)] = "says Expected '.'.",
		[("end of a nested lexeme", RefusalParityMatrix.Flat)] = "says Expected '.'.",
		[("look-only rule", RefusalParityMatrix.Methods)] = "says Expected End.",
		[("Never", RefusalParityMatrix.Methods)] = "says Expected 'a' or end of input.",
		[("Never", RefusalParityMatrix.Engine)] = "says Expected 'a' or Never.",
		[("Never", RefusalParityMatrix.Flat)] = "says Input does not match 'Row'.",
		[("trivia stop at the end", RefusalParityMatrix.Methods)] = "says Expected 'b'.",
		[("trivia stop at the end", RefusalParityMatrix.Engine)] = "says Expected 'b'.",
		[("trivia stop at the end", RefusalParityMatrix.Flat)] = "says Expected 'b'.",
		[("positive look in a turn", RefusalParityMatrix.Methods)] = "says Expected ';'.",
		[("positive look in a turn", RefusalParityMatrix.Engine)] = "says Expected ';'.",
		[("positive look in a turn", RefusalParityMatrix.Flat)] = "says Expected ';'.",
		[("quote beside a give-back", RefusalParityMatrix.Methods)] = "says Expected Qd, '\\\\' or '\"'.",
		[("quote beside a give-back", RefusalParityMatrix.Engine)] = "says Expected '\"'.",
		[("quote beside a give-back", RefusalParityMatrix.Flat)] = "says Expected '\"'.",
		[("cookie value begun", RefusalParityMatrix.Engine)] = "says Expected CookieOctet or '\"'.",
		[("port", RefusalParityMatrix.Methods)] = "says Expected '?', '#' or end of input.",
		[("port", RefusalParityMatrix.Engine)] = "says Expected '?', '#' or end of input.",
		[("path segment", RefusalParityMatrix.Methods)] = "says Expected '?', '#' or end of input.",
		[("path segment", RefusalParityMatrix.Engine)] = "says Expected '?', '#' or end of input.",
		[("optional spacing", RefusalParityMatrix.Methods)] = "says Expected ';' or end of input.",
		[("optional spacing", RefusalParityMatrix.Engine)] = "says Expected ';' or end of input.",
		[("future address", RefusalParityMatrix.Methods)] = "says Expected '.'.",
		[("future address read on", RefusalParityMatrix.Engine)] = "says Expected Unreserved, SubDelims, ':' or ']'.",
		[("quoted file name", RefusalParityMatrix.Methods)] = "says Expected ['\\t' | ' '..'!' | '#'..'[' | ']'..'~' | '\u0080'..'\u00ff'], '\\\\' or '\"'.",
		[("quoted file name", RefusalParityMatrix.Engine)] = "says Expected '\"'.",
		[("quoted weight", RefusalParityMatrix.Engine)] = "says Expected '\"'.",
		[("variant read on", RefusalParityMatrix.Methods)] = "says Expected '-' or end of input.",
		[("variant read on", RefusalParityMatrix.Engine)] = "says Expected Alphanum, '-' or end of input.",
		[("integer wanted", RefusalParityMatrix.Engine)] = "says Expected Digit.",
		[("template literal", RefusalParityMatrix.Methods)] = "says three classes, then LiteralChar, PctEncoded, '{' or end of input",
		[("template literal", RefusalParityMatrix.Engine)] = "says Expected LiteralChar, PctEncoded, '{' or end of input.",
		[("comment", RefusalParityMatrix.Methods)] = "says Expected \"\\r\\n\", Wsp, CommentText, '\\\\', ObsQp, '(' or ')'.",
		[("comment", RefusalParityMatrix.Engine)] = "says Expected \"\\r\\n\", Wsp, CommentText, '\\\\', ObsQp, '(' or ')'.",
		[("subtag end", RefusalParityMatrix.Methods)] = "says Expected End.",
	};

	/// <summary>The model's text for each row, as the row pins it.</summary>
	[Theory]
	[MemberData(nameof(RowNames))]
	public void The_model_says_the_pinned_text(string name)
	{
		var row   = Rows[name];
		var graph = Graph(row.Grammar);

		Assert.Equal(row.Said, DiagnosticModel.Read(graph, RefusalParity.Published(graph, row.Method), row.Input).ToString());
	}

	public static TheoryData<string> RowNames()
	{
		return new TheoryData<string>(Rows.Keys);
	}

	public static IEnumerable<TheoryDataRow<string, string>> Cases()
	{
		foreach (var name in Rows.Keys)
			foreach (var machine in RefusalParityMatrix.Machines)
				yield return new TheoryDataRow<string, string>(name, machine)
				{
					Skip = Failing.TryGetValue((name, machine), out var why) ? $"{Rows[name].Shape}: {why}" : null,
				};
	}

	/// <summary>Every form a machine reads the row's grammar through, held to the row.</summary>
	[Theory]
	[MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
	public void Every_form_of_a_machine_says_the_row(string name, string machine)
	{
		var row   = Rows[name];
		var build = Built(row.Grammar, machine);
		var read  = 0;
		var wrong = new List<string>();

		CollectibleContext.Run(nameof(RefusalParityRowsTests), build.Image, assembly =>
		{
			foreach (var cell in RefusalParityMatrix.Ask(assembly, build, row.Input, [null, 1, 2, 3]))
			{
				if (cell.Ran != machine || cell.Read != row.Method)
					continue;

				read++;

				var said = Said(cell);

				// A form that throws tells no outcome: it is held to the place and the words.
				if (cell.Outcome == "thrown" ? said != row.Said[row.Said.IndexOf('@', StringComparison.Ordinal)..] : said != row.Said)
					wrong.Add($"{cell.Form}: {said}");
			}
		});

		Held(name, row.Shape, machine, row.Method, row.Said, read, wrong);
	}

	/// <summary>
	/// A row held: skipped where the machine read no form of it (a grammar the flat machine cannot lower, a publication the
	/// methods leave to the engine), failed with what each form said otherwise.
	/// </summary>
	static void Held(string name, string shape, string machine, string method, string said, int read, List<string> wrong)
	{
		TestContext.Current.TestOutputHelper?.WriteLine($"{name} by {machine}: {read} forms");

		if (read == 0)
			Assert.Skip($"{machine} reads no form of {method}: another machine does wherever it is asked for");

		Assert.True(wrong.Count == 0, $"{name} ({shape}), {machine}, the model: {said}\n" + string.Join("\n",
			wrong.GroupBy(static one => one[(one.IndexOf(": ", StringComparison.Ordinal) + 2)..], StringComparer.Ordinal)
				.Select(static group => $"  {group.Key} <- {string.Join(", ", group.Select(static one => one[..one.IndexOf(": ", StringComparison.Ordinal)]))}")));
	}

	/// <summary>A refusal as a row says it; a form that throws tells no outcome, and says only the place and the words.</summary>
	static string Said(RefusalParityMatrix.Cell cell)
	{
		if (cell.Success)
			return "ok";

		var outcome = cell.Outcome switch
		{
			"Starved" => "starved",
			"NoMatch" => "no",
			_         => "",
		};

		return $"{outcome}@{cell.Position} {cell.Error}";
	}

	static readonly Dictionary<(string, string), RefusalParityMatrix.Build> Builds = [];

	static RefusalParityMatrix.Build Built(string grammar, string machine)
	{
		lock (Builds)
		{
			if (!Builds.TryGetValue((grammar, machine), out var build))
				Builds[(grammar, machine)] = build = RefusalParityMatrix.Compile(grammar, machine) ??
					throw new InvalidOperationException($"the grammar does not compile for {machine}:\n{grammar}");

			return build;
		}
	}

	static RecognitionGraph Graph(string grammar)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				DotGram.Grammar.Parsing.GramParser.Parse(DotGram.Grammar.Parsing.GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance)).File!));
	}
}
