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
[Collection(typeof(RefusalParityTests.WebGraphReaders))]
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
			"ParseRow", "\"ab", "starved@3 Expected ['a'..'z'] or '\"'."),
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

		// A repetition that must take five turns or more begins something: the model once took it for a rule that can
		// begin nothing, and refused what it read.
		["five turns at least"] = new(RefusalParity.NeverNamed,
			"""
			Five = ['a'..'z']{5}
			Row  = Five & ';'
			parse Row
			""",
			"ParseRow", "abcdx", "starved@5 Expected ';'."),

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
			"ParseRow", "a ", "starved@2 Expected 'b' or [' ']."),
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
			"ParseRow", "q=\"0.9", "starved@6 Expected Qd, '\\\\' or '\"'."),

		// ── Rules with words of their own, one inside the other at one place ─────
		["words G0 on z"] = new("words",
			"""
			trivia = none
			Start on fail "outer." = B & 'x'
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "z", "no@0 outer."),
		["words G0 on nothing"] = new("words",
			"""
			trivia = none
			Start on fail "outer." = B & 'x'
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "", "starved@0 outer."),
		["words G1 on z"] = new("words",
			"""
			trivia = none
			Start = A
			A on fail "outer." = B & 'x'
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "z", "no@0 outer."),
		["words G2 on z"] = new("words",
			"""
			trivia = none
			Start = A & 'y' | 'q'
			A on fail "outer." = B & 'x'
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "z", "no@0 outer."),
		["words G2 on nothing"] = new("words",
			"""
			trivia = none
			Start = A & 'y' | 'q'
			A on fail "outer." = B & 'x'
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "", "starved@0 outer."),
		["words G4 on z"] = new("words",
			"""
			trivia = none
			Start on fail "outer." = B & 'x'
			B on fail "inner." = C
			C on fail "deep." = 'b'
			parse Start
			""",
			"ParseStart", "z", "no@0 outer."),
		["words G5 on z"] = new("words",
			"""
			trivia = none
			Start = A
			A on fail "outer." = B & 'x' | 'c'
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "z", "no@0 outer."),
		["words G5 on nothing"] = new("words",
			"""
			trivia = none
			Start = A
			A on fail "outer." = B & 'x' | 'c'
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "", "starved@0 outer."),
		["words G6 on z"] = new("words",
			"""
			trivia = none
			Start = A
			A on fail "outer." = A & '+' & B | B
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "z", "no@0 outer."),
		["words G6 on nothing"] = new("words",
			"""
			trivia = none
			Start = A
			A on fail "outer." = A & '+' & B | B
			B on fail "inner." = 'b'
			parse Start
			""",
			"ParseStart", "", "starved@0 outer."),
		["words G7 on z"] = new("words",
			"""
			trivia = none
			Start = 'a' & R | V | R
			R = B & 'x'
			B on fail "inner." = 'b'
			V on fail "v." = 'c'
			parse Start
			""",
			"ParseStart", "z", "no@0 v."),
		["words G8 on z"] = new("words",
			"""
			trivia = none
			Start = V | A
			A on fail "outer." = B & 'x'
			B on fail "inner." = 'b'
			V on fail "v." = 'c'
			parse Start
			""",
			"ParseStart", "z", "no@0 v."),
		["words G8 on nothing"] = new("words",
			"""
			trivia = none
			Start = V | A
			A on fail "outer." = B & 'x'
			B on fail "inner." = 'b'
			V on fail "v." = 'c'
			parse Start
			""",
			"ParseStart", "", "starved@0 v."),
	};

	/// <summary>
	/// The rows of the web package that the rule was drawn from, re-derived by the model: the publication, the input, and
	/// what the model says; read with the package's guards taken to hold where it says so.
	/// </summary>
	public sealed record WebRow(string Shape, Type Host, string Method, string Input, string Said, bool GuardsHold = false);

	public static readonly Dictionary<string, WebRow> WebRows = new(StringComparer.Ordinal)
	{
		["cookie value begun"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc6265), "ParseCookies", "a=\"bc",
			"starved@5 Expected CookieOctet or '\"'."),
		["port"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc3986), "ParseReference",
			"https://@ser:pa%20ss@example.com:8080/a/b%2Fc/d;p=1?x=1&y=%41#frag/x?y",
			"no@13 Expected Digit, '/', '?', '#' or end of input."),
		["path segment"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc3986), "ParseReference", "http://h/a\"",
			"no@10 Expected '/', Unreserved, PctEncoded, SubDelims, [':' | '@'], '?', '#' or end of input."),
		["optional spacing"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc9110), "ParseContentType", "text/html@",
			"no@9 Expected ';', ['\\t' | ' '] or end of input."),
		["future address"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc3986), "ParseReference", "http://[v1",
			"starved@10 Expected Hexdig or '.'."),
		["future address read on"] = new(RefusalParity.LexemeEnd, typeof(DotGram.Web.Rfc3986), "ParseReference", "http://[v1.f",
			"starved@12 Expected ']'."),
		["quoted file name"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc6266), "ParseContentDisposition", "attachment; filename=\"ab",
			"starved@24 Expected ['\\t' | ' '..'!' | '#'..'[' | ']'..'~' | '\u0080'..'\u00ff'], '\\\\' or '\"'.", GuardsHold: true),
		["quoted weight"] = new(RefusalParity.StopInside, typeof(DotGram.Web.Rfc9110), "ParseAccept", "text/html;q=\"0.9",
			"starved@16 Expected ['\\t' | ' '..'!' | '#'..'[' | ']'..'~' | '\u0080'..'\u00ff'], '\\\\' or '\"'.", GuardsHold: true),
		["variant read on"] = new(RefusalParity.StopOutside, typeof(DotGram.Web.Rfc5646), "ParseTag", "sl-Latn-IT-rozaj\"",
			"no@16 Expected '-', Alphanum or end of input."),
		["integer wanted"] = new(RefusalParity.ReadNothing, typeof(DotGram.Web.Rfc9651), "ParseDictionary", "a=@",
			"starved@3 Expected SfInteger."),
		["template literal"] = new(RefusalParity.ReadNothing, typeof(DotGram.Web.Rfc6570), "ParseTemplate", "h\"ttp",
			"no@1 Expected '{', LiteralChar, PctEncoded or end of input."),
		["comment"] = new(RefusalParity.Order, typeof(DotGram.Web.Rfc5322), "ParseAddrSpec", "(ser@example.com",
			"starved@16 Expected '(', CommentText, '\\\\', ObsQp, ')', \"\\r\\n\" or Wsp."),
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
					Skip = Failing.TryGetValue((name, machine), out var why) ? $"{WebRows[name].Shape}: says {why}" : null,
				};
	}

	/// <summary>Every form a machine reads a web row's publication through, in the package compiled for that machine, held to the row.</summary>
	[Theory]
	[MemberData(nameof(WebCases), DisableDiscoveryEnumeration = true)]
	public void Every_form_of_a_machine_says_the_web_row(string name, string machine)
	{
		var row = WebRows[name];

		Held(name, row.Shape, machine, row.Said, Forms(name, machine));
	}

	/// <summary>
	/// What a machine says otherwise today, by row and machine, word for word (each text its forms say once, in the order
	/// first said): a skipped case naming the shape, until the machine says the row.
	/// </summary>
	static readonly Dictionary<(string Row, string Machine), string> Failing = new()
	{
		// The engine says a rule's words where they are its first set's, and the words of a rule entered inside another
		// with words of its own where it reads one there (docs/syntax.md §7.5).
		[("words G0 on z", RefusalParityMatrix.Engine)] = "no@0 inner.",
		[("words G0 on nothing", RefusalParityMatrix.Engine)] = "starved@0 inner.",
		[("words G1 on z", RefusalParityMatrix.Engine)] = "no@0 inner.",
		[("words G4 on z", RefusalParityMatrix.Engine)] = "no@0 deep.",
		[("words G6 on z", RefusalParityMatrix.Engine)] = "no@0 inner.",
		[("words G6 on nothing", RefusalParityMatrix.Engine)] = "starved@0 inner.",
		[("words G2 on z", RefusalParityMatrix.Engine)] = "no@0 Expected A or 'q'.",
		[("words G2 on nothing", RefusalParityMatrix.Engine)] = "starved@0 Expected A or 'q'.",
		[("words G5 on z", RefusalParityMatrix.Engine)] = "no@0 outer.",
		[("words G5 on nothing", RefusalParityMatrix.Engine)] = "starved@0 outer.",
		[("words G7 on z", RefusalParityMatrix.Engine)] = "no@0 Expected 'a', V or R.",
		[("words G8 on z", RefusalParityMatrix.Engine)] = "no@0 Expected V or A.",
		[("words G8 on nothing", RefusalParityMatrix.Engine)] = "starved@0 Expected V or A.",
		[("class run", RefusalParityMatrix.Engine)] = "no@2 Expected ';'.",
		[("class run", RefusalParityMatrix.Flat)] = "no@2 Expected ';'.",
		[("sequence run", RefusalParityMatrix.Engine)] = "no@3 Expected '/' or end of input. / no@3 Expected end of input.",
		[("sequence run", RefusalParityMatrix.Flat)] = "no@3 Expected end of input.",
		[("unclosed quote", RefusalParityMatrix.Engine)] = "starved@3 Expected '\"'.",
		[("unclosed quote", RefusalParityMatrix.Flat)] = "starved@3 Expected '\"'.",
		[("hexdig run before a dot", RefusalParityMatrix.Engine)] = "starved@3 Expected '.'.",
		[("hexdig run before a dot", RefusalParityMatrix.Flat)] = "starved@3 Expected '.'.",
		[("end of a nested lexeme", RefusalParityMatrix.Engine)] = "no@2 Expected '.'.",
		[("end of a nested lexeme", RefusalParityMatrix.Flat)] = "no@2 Expected '.'.",
		[("Never", RefusalParityMatrix.Engine)] = "no@0 Expected 'a' or Never.",
		[("Never", RefusalParityMatrix.Flat)] = "no@0 Input does not match 'Row'.",
		[("trivia stop at the end", RefusalParityMatrix.Engine)] = "starved@2 Expected 'b'.",
		[("trivia stop at the end", RefusalParityMatrix.Flat)] = "starved@2 Expected 'b'.",
		[("positive look in a turn", RefusalParityMatrix.Engine)] = "no@1 Expected ';'.",
		[("positive look in a turn", RefusalParityMatrix.Flat)] = "no@1 Expected ';'.",
		[("quote beside a give-back", RefusalParityMatrix.Engine)] = "starved@6 Expected '\"'.",
		[("quote beside a give-back", RefusalParityMatrix.Flat)] = "starved@6 Expected '\"'.",
		[("port", RefusalParityMatrix.Engine)] = "no@13 Expected '?', '#' or end of input.",
		[("path segment", RefusalParityMatrix.Engine)] = "no@10 Expected '?', '#' or end of input.",
		[("optional spacing", RefusalParityMatrix.Engine)] = "no@9 Expected ';' or end of input.",
		[("future address read on", RefusalParityMatrix.Engine)] = "starved@12 Expected Unreserved, SubDelims, ':' or ']'.",
		[("quoted file name", RefusalParityMatrix.Engine)] = "starved@24 Expected '\"'.",
		[("quoted weight", RefusalParityMatrix.Engine)] = "starved@16 Expected '\"'.",
		[("variant read on", RefusalParityMatrix.Engine)] = "no@16 Expected Alphanum, '-' or end of input.",
		[("integer wanted", RefusalParityMatrix.Engine)] = "starved@3 Expected Digit.",
		[("template literal", RefusalParityMatrix.Engine)] = "no@1 Expected LiteralChar, PctEncoded, '{' or end of input.",
		[("comment", RefusalParityMatrix.Engine)] = "starved@16 Expected \"\\\\r\\\\n\", Wsp, CommentText, '\\\\\\\\', ObsQp, '(' or ')'.",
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
					Skip = Failing.TryGetValue((name, machine), out var why) ? $"{Rows[name].Shape}: says {why}" : null,
				};
	}

	/// <summary>Every form a machine reads the row's grammar through, held to the row.</summary>
	[Theory]
	[MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
	public void Every_form_of_a_machine_says_the_row(string name, string machine)
	{
		var row = Rows[name];

		Held(name, row.Shape, machine, row.Said, Forms(name, machine));
	}

	public static IEnumerable<TheoryDataRow<string, string>> FailingCases()
	{
		foreach (var (name, machine) in Failing.Keys)
			yield return new TheoryDataRow<string, string>(name, machine);
	}

	/// <summary>
	/// Every case <see cref="Failing"/> skips still says what the table records, through every form its machine reads: a
	/// machine changed to say the row, or to say it otherwise again, changes the table in the same change.
	/// </summary>
	[Theory]
	[MemberData(nameof(FailingCases), DisableDiscoveryEnumeration = true)]
	public void A_failing_case_still_says_what_the_table_records(string name, string machine)
	{
		var forms = Forms(name, machine);
		var told  = Told(forms);

		Assert.True(forms.Count > 0, $"{machine} reads no form of the row: it cannot be failing it");
		Assert.True(Failing[(name, machine)] == told, $"{name}, {machine}: says {told}, the table records {Failing[(name, machine)]}");
	}

	/// <summary>
	/// What the forms of a machine say of a row, in the table's words: each text once, in the order first said, escaped
	/// as the rows of a report are and every character past ASCII written as its code, so that the table is plain text.
	/// </summary>
	static string Told(List<(string Form, string Said)> forms)
	{
		var told = new System.Text.StringBuilder();

		foreach (var c in RefusalParity.Escape(string.Join(" / ", forms
			.Where(static one => !one.Said.StartsWith('@'))
			.Select(static one => one.Said)
			.Distinct(StringComparer.Ordinal))))
			told.Append(c > '~' ? "\\u" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) : c.ToString());

		return told.ToString();
	}

	/// <summary>
	/// Every form the plan says <paramref name="machine"/> read of the row named <paramref name="name"/>, a synthetic row or a
	/// web one, with what it said.
	/// </summary>
	static List<(string Form, string Said)> Forms(string name, string machine)
	{
		var forms = new List<(string Form, string Said)>();

		if (Rows.TryGetValue(name, out var row))
		{
			var build = Built(row.Grammar, machine);

			CollectibleContext.Run(nameof(RefusalParityRowsTests), build.Image, assembly =>
			{
				foreach (var cell in RefusalParityMatrix.Ask(assembly, build, row.Input, [null, 1, 2, 3]))
					if (cell.Ran == machine && cell.Read == row.Method)
						forms.Add((cell.Form, Said(cell)));
			});
		}
		else
		{
			var web   = WebRows[name];
			var build = RefusalParityTests.WebBuilds.Value.Single(one => one.Machine == machine);

			CollectibleContext.Run(nameof(RefusalParityRowsTests), build.Image, assembly =>
			{
				var host = assembly.GetType(web.Host.FullName!)!;

				foreach (var cell in RefusalParityMatrix.Ask(host, build.Plans[web.Host.FullName!], web.Input, [null, 1, 2, 3], web.Method))
					if (cell.Ran == machine)
						forms.Add((cell.Form, Said(cell)));
			});
		}

		return forms;
	}

	/// <summary>
	/// The rows a machine reads no form of — a grammar the flat machine cannot lower, a publication the methods leave to the
	/// engine — skipped, and pinned: a machine that stops reading a row, or starts, changes this in the same change.
	/// </summary>
	static readonly HashSet<(string Row, string Machine)> NotRead =
	[
		("comment", RefusalParityMatrix.Flat),
		("cookie value begun", RefusalParityMatrix.Flat),
		("cookie value begun", RefusalParityMatrix.Methods),
		("future address", RefusalParityMatrix.Flat),
		("future address read on", RefusalParityMatrix.Flat),
		("integer wanted", RefusalParityMatrix.Flat),
		("lexeme inside a look that held", RefusalParityMatrix.Flat),
		("negative look in a turn", RefusalParityMatrix.Flat),
		("optional spacing", RefusalParityMatrix.Flat),
		("path segment", RefusalParityMatrix.Flat),
		("port", RefusalParityMatrix.Flat),
		("quoted file name", RefusalParityMatrix.Flat),
		("quoted weight", RefusalParityMatrix.Flat),
		("quoted weight", RefusalParityMatrix.Methods),
		("subtag end", RefusalParityMatrix.Flat),
		("template literal", RefusalParityMatrix.Flat),
		("variant read on", RefusalParityMatrix.Flat),
		("words G0 on z", RefusalParityMatrix.Flat),
		("words G0 on nothing", RefusalParityMatrix.Flat),
		("words G1 on z", RefusalParityMatrix.Flat),
		("words G2 on z", RefusalParityMatrix.Flat),
		("words G2 on nothing", RefusalParityMatrix.Flat),
		("words G4 on z", RefusalParityMatrix.Flat),
		("words G5 on z", RefusalParityMatrix.Flat),
		("words G5 on nothing", RefusalParityMatrix.Flat),
		("words G6 on z", RefusalParityMatrix.Flat),
		("words G6 on nothing", RefusalParityMatrix.Flat),
		("words G7 on z", RefusalParityMatrix.Flat),
		("words G8 on z", RefusalParityMatrix.Flat),
		("words G8 on nothing", RefusalParityMatrix.Flat),
	];

	/// <summary>A row held: skipped where the machine reads no form of it as pinned, failed with what each form said otherwise.</summary>
	static void Held(string name, string shape, string machine, string said, List<(string Form, string Said)> forms)
	{
		TestContext.Current.TestOutputHelper?.WriteLine($"{name} by {machine}: {forms.Count} forms");

		if (forms.Count == 0)
		{
			Assert.True(NotRead.Contains((name, machine)), $"{machine} reads no form of {name}, and the row is not pinned as one it does not read");
			Assert.Skip($"{machine} reads no form of {name}: another machine does wherever it is asked for");
		}

		Assert.False(NotRead.Contains((name, machine)), $"{machine} reads {forms.Count} forms of {name}, which is pinned as one it does not read");

		// A form that throws tells no outcome: it is held to the place and the words.
		var wrong = forms
			.Where(one => one.Said.StartsWith('@') ? one.Said != said[said.IndexOf('@', StringComparison.Ordinal)..] : one.Said != said)
			.ToList();

		Assert.True(wrong.Count == 0, $"{name} ({shape}), {machine}, the model: {said}\n" + string.Join("\n",
			wrong.GroupBy(static one => one.Said, StringComparer.Ordinal)
				.Select(static group => $"  {group.Key} <- {string.Join(", ", group.Select(static one => one.Form))}")));
	}

	/// <summary>A refusal as a row says it; a form that throws tells no outcome, and says only the place and the words.</summary>
	static string Said(RefusalParityMatrix.Cell cell)
	{
		if (cell.Success)
			return "ok";

		var outcome = cell.Outcome switch
		{
			"Incomplete" => "starved",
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
