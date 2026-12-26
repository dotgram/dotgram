using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Tests;

/// <summary>
/// What the refusal-parity tests share: the inputs a grammar is read from, what a refusal's message lists, and the shape a
/// message the model words otherwise is told by.
/// </summary>
/// <remarks>
/// A shape names why a message differs from the model's, by the rule that makes the difference: a repetition that stopped
/// outside a lexeme or inside one (rule 1), the end of a lexeme that matched (rule 3), a lexeme that read nothing (rule
/// 4), a rule that can begin nothing (rule 6), the order alone, and what is left. A message may show several.
/// </remarks>
static class RefusalParity
{
	public const string StopOutside   = "stop outside a lexeme";
	public const string StopInside    = "stop inside a lexeme";
	public const string LexemeEnd     = "end of a matched lexeme";
	public const string ReadNothing   = "lexeme that read nothing";
	public const string Order         = "order";
	public const string NeverNamed    = "Never";
	public const string LookOnly      = "look-only rule";
	public const string OtherAdded    = "other added";
	public const string OtherDropped  = "other dropped";
	public const string OutcomeOrPlace = "outcome or place";

	/// <summary>Every shape, in the order a report lists them.</summary>
	public static readonly string[] Shapes =
		[StopOutside, StopInside, LexemeEnd, ReadNothing, Order, NeverNamed, LookOnly, OtherAdded, OtherDropped, OutcomeOrPlace];

	/// <summary>A publication of the web package and the texts its inputs are made from (the web review's harness).</summary>
	public sealed record WebEntry(string Host, string Method, string[] Seeds)
	{
		/// <summary>The host's name without its namespace, as the grammar's file is called.</summary>
		public string File => Host[(Host.LastIndexOf('.') + 1)..];
	}

	public static readonly WebEntry[] Web =
	[
		new("DotGram.Web.Rfc9110", "ParseAccept", [
			"text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8,application/signed-exchange;v=b3;q=0.7",
			"text/html;level=\"1;x\\\"y\\\\z\";q=0.5, text/*;charset=\"\u00e9t\u00e9\" , */*;q=0.1",
			" , ,text/plain; format=flowed;q=1.0,image/png"]),
		new("DotGram.Web.Rfc6265", "ParseCookies", [
			"_ga=GA1.2.1234567890.1234567890; _gid=GA1.2.987654321.987654321; session_id=abc123def456; theme=dark; lang=en-US; consent=yes",
			"sid=\"abc-123\"; empty=; q=\"\"; x=1"]),
		new("DotGram.Web.Rfc6265", "ParseSetCookie", [
			"id=a3fWa; Expires=Wed, 21 Oct 2015 07:28:00 GMT; Secure; HttpOnly; Path=/; Domain=example.com; SameSite=Lax; Max-Age=3600"]),
		new("DotGram.Web.Rfc9110", "ParseContentType", [
			"multipart/form-data; boundary=\"----abc\\\"123\"; charset=UTF-8",
			"text/html; charset=utf-8"]),
		new("DotGram.Web.Rfc3986", "ParseReference", [
			"https://user:pa%20ss@example.com:8080/a/b%2Fc/d;p=1?x=1&y=%41#frag/x?y",
			"../a/b?c#d",
			"http://[2001:db8::1]:80/p",
			"http://[v1.fe80::a+en1]/x"]),
		new("DotGram.Web.Rfc3986", "ParseUri", [
			"urn:isbn:0451450523",
			"ftp://ftp.is.co.za/rfc/rfc1808.txt"]),
		new("DotGram.Web.Rfc8259", "ParseJson", [
			"{\"a\": \"h\\u00e9llo\\n w\\\"orld\", \"b\": [1, -2.5e3, true, false, null, \"x\"], \"c\": {\"d\": \"\u20ac\ud83d\ude00 text\"}}",
			"[\"long string with spaces and punctuation !#$%&'()*+,-./:;<=>?@[]^_`{|}~ and more\", \"\\\\\\/\\b\\f\\n\\r\\t\"]"]),
		new("DotGram.Web.Rfc6901", "ParsePointer", ["/a~1b/c~0d/0/%20/\u00e9"]),
		new("DotGram.Web.Rfc6901", "ParseFragment", ["#/a%20b/c~1d"]),
		new("DotGram.Web.Rfc6570", "ParseTemplate", ["http://example.com/{path}{?x,y}{#frag}/{+var:3}/{.list*}/%41\u00e9"]),
		new("DotGram.Web.Rfc3339", "ParseTimestamp", ["2026-09-18T12:34:56.789+02:00", "2026-09-18t12:34:56Z"]),
		new("DotGram.Web.Rfc5322", "ParseAddrSpec", ["\"john \\\"doe\"@example.com", "user.name+tag@[192.168.0.1]"]),
		new("DotGram.Web.Rfc5322", "ParseStrictAddrSpec", ["user.name+tag@example.com"]),
		new("DotGram.Web.Rfc5322", "ParseAddressList", [
			"John <john@example.com>, \"Doe, Jane\" <jane@example.org> (a (nested) comment), group: a@b.c, d@e.f;"]),
		new("DotGram.Web.Rfc5646", "ParseTag", ["sl-Latn-IT-rozaj-1994-u-co-phonebk-x-private", "zh-yue-HK"]),
		new("DotGram.Web.Rfc6266", "ParseContentDisposition", [
			"attachment; filename=\"file \\\"name\\\".txt\"; filename*=UTF-8''%e2%82%ac%20rates.txt"]),
		new("DotGram.Web.Rfc7239", "ParseForwarded", [
			"for=192.0.2.60;proto=http;by=203.0.113.43, for=\"[2001:db8:cafe::17]:4711\";host=\"a.b\""]),
		new("DotGram.Web.Rfc8288", "ParseLinks", [
			"<https://example.com/a?b=c>; rel=\"next\"; title=\"x \\\"y\\\" z\", </b>; rel=prev; anchor=\"#c\"; hreflang=en"]),
		new("DotGram.Web.Rfc9651", "ParseItem", ["42;unit=\"s\\\"x\";exact=?1"]),
		new("DotGram.Web.Rfc9651", "ParseList", ["\"foo\", bar;baz=?1, (1 2 3);q=0.5, :aGVsbG8=:, 10.5, @1659578233, %\"caf%c3%a9\""]),
		new("DotGram.Web.Rfc9651", "ParseDictionary", ["a=1, b=?0, c=\"text\", d=:aGVsbG8=:, e=(1 2);f=3"]),
	];

	/// <summary>
	/// A publication of another package of the repository: where its sources are, its host's full name, its method, the
	/// texts its inputs are made from, and, for a grammar with a context, how a fresh one is made in the package's assembly.
	/// </summary>
	/// <param name="Smoke">Read in the main suite too, over a few inputs; the slow suite reads every entry, over more.</param>
	public sealed record PackageEntry(string Directory, string Host, string Method, string[] Seeds, bool Smoke = false)
	{
		public Func<System.Reflection.Assembly, object>? Context { get; init; }

		/// <summary>
		/// Whether a grammar its host asks to be read as tokens is read again compiled over characters, where the model reads
		/// it too (<see cref="RefusalParityCorpus.ReadPackages"/>).
		/// </summary>
		public bool OverCharacters { get; init; } = true;

		/// <summary>The machines the entry is held to: all of them, but where a grammar cannot be read by one as it is written.</summary>
		public IReadOnlyList<string> Machines { get; init; } = RefusalParityMatrix.Machines;
	}

	/// <summary>The SOH a FIX field ends with.</summary>
	const string Soh = "\u0001";

	/// <summary>
	/// The publications of the packages beside the web one: SQL in its four dialects, the expression language, the query
	/// language and FIX. All but FIX ask to be read as tokens: their machines are held to one another, and the model, which
	/// reads characters, is not asked of them (<see cref="RefusalParityMatrix.Build.OverKinds"/>). The expression and the
	/// query languages are read again compiled over characters, where it is
	/// (<see cref="RefusalParityCorpus.ReadPackages"/>); SQL is not: its four grammars over characters take minutes a
	/// machine to compile, twice what they take as they ship, and what the model would hold there (seams, trivia, the ends
	/// of lexemes) the other two already put to it. FIX is read over characters, but its fields are steered by its context (a
	/// <c>switch</c> over what the dictionary says of a tag, and the data of a length-and-data pair read by the host),
	/// which the model cannot ask: what it holds there is counted as a reading it cannot interpret.
	/// </summary>
	public static readonly PackageEntry[] Packages =
	[
		new("src/DotGram.Sql", "DotGram.Sql.Standard.Sql92Parser", "ParseSql", [
			"SELECT a, b AS c FROM t WHERE a = 1 AND b <> 'x''y' ORDER BY c DESC;",
			"INSERT INTO t (a, b) VALUES (1.5E3, N'z'); DELETE FROM t WHERE a IS NULL"])
		{
			OverCharacters = false,
		},
		new("src/DotGram.Sql", "DotGram.Sql.Standard.SqlStandardParser", "ParseSql", [
			"SELECT DISTINCT o.id, SUM(o.total) FROM orders AS o JOIN customers c ON c.id = o.customer WHERE o.total > 10.5 GROUP BY o.id HAVING COUNT(*) > 1",
			"WITH r (n) AS (SELECT 1 FROM t) SELECT CAST(n AS INTEGER), CASE WHEN n BETWEEN 1 AND 2 THEN 'a' ELSE \"b\" END FROM r"])
		{
			OverCharacters = false,
		},
		new("src/DotGram.Sql", "DotGram.Sql.TransactSql.TransactSqlParser", "ParseSyntaxSql", [
			"SELECT TOP (10) [Name], N'x', @id FROM dbo.[Table] WITH (NOLOCK) WHERE Id = @id; -- done",
			"UPDATE t SET a = a + 1 OUTPUT inserted.a WHERE b LIKE 'x%' /* c */"])
		{
			OverCharacters = false,
		},
		new("src/DotGram.Sql", "DotGram.Sql.PostgreSql.PostgreSqlParser", "ParseSql", [
			"SELECT a::int, $1, \"Q\" FROM t WHERE b ILIKE 'x%' ORDER BY 1 LIMIT 5;",
			"INSERT INTO t VALUES (E'a\\n', ARRAY[1,2]) RETURNING *"])
		{
			OverCharacters = false,
		},
		new("src/DotGram.ExpressionLanguage", "DotGram.ExpressionLanguage.ExpressionParser", "ParseLambda", [
			"(int x, int y) => x * y - (x + 1) % 3 >= 2 && !(y == 0)",
			"(string s) => s.Length > 2 ? s.Substring(1) : \"none\""])
		{
			Context = static assembly => Activator.CreateInstance(
				assembly.GetType("DotGram.ExpressionLanguage.ExpressionParser+State", throwOnError: true)!, [assembly])!,
		},
		new("src/DotGram.QueryLanguage", "DotGram.QueryLanguage.QlGrammar", "ParseQuery", [
			"from orders o where o.total > 100 && o.status not like 'test%' order by total desc take 2 select id, total",
			"from o in orders where status = @p or x in (1, 2.5e3) -- c"], Smoke: true),
		new("src/DotGram.Finance", "DotGram.Finance.Fix.FixGrammar", "ParseFields", [
			$"8=FIX.4.4{Soh}9=65{Soh}35=A{Soh}49=SERVER{Soh}56=CLIENT{Soh}34=177{Soh}98=0{Soh}108=30{Soh}10=062{Soh}",
			$"35=D{Soh}95=3{Soh}96=a{Soh}b{Soh}55=END{Soh}"])
		{
			// The engine builds the values after the parse is accepted, whatever the grammar asks; FIX's switch reads what the
			// field before it built (the length of a length-and-data pair), so the engine reads the data of a pair as
			// fields that fail. Its grammar pins the immediate carrier for that reason: held to the machines that keep it.
			Machines = [RefusalParityMatrix.Methods, RefusalParityMatrix.Flat],
			Context = static assembly => Activator.CreateInstance(
				assembly.GetType("DotGram.Finance.Fix.FixGrammar+FixReading", throwOnError: true)!,
				[assembly.GetType("DotGram.Finance.Fix.Fix44.Fix44Context", throwOnError: true)!.GetProperty("Default")!.GetValue(null)])!,
		},
	];

	/// <summary>What the review harness substitutes at every position of a seed.</summary>
	static readonly string[] Substitutes =
	[
		"\"", "\\", ";", ",", "=", " ", "\t", "%", "/", "?", "#", "@", ":", "<", ">", "[", "]", "{", "}", "(", ")",
		"a", "Z", "0", "~", "*", "\0", "\u001f", "\u007f", "\u0080", "\u00e9", "\u00ff", "\u0100", "\u20ac",
		"\ud800", "\udc00", "\ud83d\ude00", "\uffff", "\n", "\r",
	];

	/// <summary>
	/// The inputs of a seed, as the review harness makes them: the seed, every prefix, and at every position a deletion, a
	/// quote put in and each substitute; each once, at most <paramref name="most"/> over all the seeds, in that order.
	/// </summary>
	public static IReadOnlyList<string> Inputs(IEnumerable<string> seeds, int most)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var all  = new List<string>();

		foreach (var seed in seeds)
			foreach (var input in Variants(seed))
				if (all.Count < most && seen.Add(input))
					all.Add(input);

		return all;
	}

	static IEnumerable<string> Variants(string seed)
	{
		yield return seed;

		for (var i = 0; i < seed.Length; i++)
			yield return seed[..i];

		for (var i = 0; i < seed.Length; i++)
		{
			yield return seed.Remove(i, 1);
			yield return seed.Insert(i, "\"");

			foreach (var one in Substitutes)
				yield return seed[..i] + one + seed[(i + 1)..];
		}
	}

	/// <summary>
	/// What a message lists, in its order: the items between <c>Expected</c> and the full stop, each read as the longest of
	/// <paramref name="vocabulary"/> that stands there before a comma, the last <c>or</c> or the end, and as the text up to
	/// the next of those where none does; nothing for a message that lists nothing.
	/// </summary>
	/// <remarks>
	/// A literal is printed between quotes it does not escape (<c>"%""</c>), so a message cannot be cut by its
	/// punctuation alone: the items the grammar can say are what tells where one ends.
	/// </remarks>
	public static IReadOnlyList<string> Items(string? message, IReadOnlyList<string> vocabulary)
	{
		if (message is null || !message.StartsWith("Expected ", StringComparison.Ordinal) || message == "Expected more input.")
			return [];

		var body  = message["Expected ".Length..^1];
		var items = new List<string>();
		var at    = 0;

		while (at < body.Length)
		{
			var best = -1;

			foreach (var item in vocabulary)
				if (item.Length > best && string.CompareOrdinal(body, at, item, 0, item.Length) == 0 && Separator(body, at + item.Length) >= 0)
					best = item.Length;

			if (best < 0)
			{
				best = body.Length - at;

				for (var i = at; i < body.Length; i++)
					if (Separator(body, i) > 0)
					{
						best = i - at;

						break;
					}
			}

			items.Add(body.Substring(at, best));
			at += best;
			at += Math.Max(Separator(body, at), 0);
		}

		return items;

		static int Separator(string body, int at)
		{
			if (at == body.Length)
				return 0;

			if (string.CompareOrdinal(body, at, ", ", 0, 2) == 0)
				return 2;

			if (string.CompareOrdinal(body, at, " or ", 0, 4) == 0)
				return 4;

			return -1;
		}
	}

	/// <summary>
	/// The shapes a machine's refusal shows against the model's, and whether the model's adds spacing it did not name; none
	/// where they say the same.
	/// </summary>
	public static IReadOnlyCollection<string> Differences(
		DiagnosticModel.Answer model, bool success, string outcome, long position, string? message, out bool space)
	{
		space = false;

		var shapes = new SortedSet<string>(StringComparer.Ordinal);

		if (success != model.IsSuccess)
		{
			shapes.Add(OutcomeOrPlace);

			return shapes;
		}

		if (success)
			return shapes;

		if (position != model.Position || !string.Equals(outcome, model.Outcome.ToString(), StringComparison.Ordinal))
			shapes.Add(OutcomeOrPlace);

		if (string.Equals(message, model.Message, StringComparison.Ordinal))
			return shapes;

		var theirs = Items(message, model.Vocabulary);
		List<string> ours = model.Expected.Count == 1 && model.Message == model.Expected[0] ? [] : [.. model.Expected];
		var added  = ours.Except(theirs, StringComparer.Ordinal).ToList();
		var gone   = theirs.Except(ours, StringComparer.Ordinal).ToList();

		if (added.Count == 0 && gone.Count == 0)
		{
			shapes.Add(ours.Count > 0 ? Order : OtherDropped);

			return shapes;
		}

		var standing = model.Standing.ToList();
		var dropped  = model.Dropped.ToList();

		foreach (var item in added)
		{
			var made = standing.Where(one => one.Item == item).ToList();

			if (made.Any(static one => one.Space))
				space = true;

			if (made.Any(static one => one.Stop && one.Lexeme is null))
				shapes.Add(StopOutside);
			else if (made.Any(static one => one.Stop))
				shapes.Add(StopInside);
			else if (made.Any(static one => one.Naming))
				shapes.Add(ReadNothing);
			else
				shapes.Add(OtherAdded);
		}

		foreach (var item in gone)
		{
			var made = dropped.Where(one => one.Item == item).ToList();

			if (made.Any(static one => one.Fate == DiagnosticModel.Fate.Unnamed))
				shapes.Add(LookOnly);
			else if (made.Any(static one => one.Fate == DiagnosticModel.Fate.Never))
				shapes.Add(NeverNamed);
			else if (made.Any(static one => one.Fate == DiagnosticModel.Fate.Named))
				shapes.Add(ReadNothing);
			else if (made.Any(static one => one.Fate == DiagnosticModel.Fate.EndOfLexeme))
				shapes.Add(LexemeEnd);
			else if (ours.Count == 0)
				shapes.Add(LookOnly);
			else
				shapes.Add(OtherDropped);
		}

		return shapes;
	}

	/// <summary>A text on one line, its control characters and backslashes escaped.</summary>
	public static string Escape(string text)
	{
		var built = new StringBuilder(text.Length);

		foreach (var c in text)
			built.Append(c switch
			{
				'\\'  => "\\\\",
				'\t'  => "\\t",
				'\n'  => "\\n",
				'\r'  => "\\r",
				< ' ' or (>= '\u007f' and <= '\u009f') or (>= '\ud800' and <= '\udfff') or '\uffff' =>
					"\\u" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
				_ => c.ToString(),
			});

		return built.ToString();
	}

	/// <summary>The rule a publication of a graph reads, by its method name.</summary>
	public static RuleSymbol Published(RecognitionGraph graph, string method)
	{
		return graph.Publications.First(one => one.MethodName == method).Rule;
	}

	/// <summary>Where a report of the tests goes: <c>CENSUS_REPORT</c>, or null where it is not set.</summary>
	public static string? ReportDirectory()
	{
		var asked = Environment.GetEnvironmentVariable("CENSUS_REPORT");

		if (string.IsNullOrEmpty(asked))
			return null;

		Directory.CreateDirectory(asked);

		return asked;
	}
}
