using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RegexEt;

// A set of UTF-16 code units, as a .NET character class means one: ranges and categories, a
// negation of the whole, and a class subtracted from it. It is flattened into a bitmap of all
// 65 536 units once, when the matcher is compiled.
public sealed class CharSet
{
	readonly List<(char Low, char High)>           _ranges = [];
	readonly List<(string Key, Func<char, bool> Test, bool Negated)> _tests = [];

	// The bitmap of one test, made once a process: a test is named by its key.
	static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ulong[]> TestBits = new();

	readonly List<(string Text, bool Negated)> _gram = [];
	bool                                       _gramUnknown;

	public bool     Negated     { get; set; }
	public CharSet? Subtraction { get; set; }

	// The set as a .Gram element set, where it can be written as one (variant B).
	public string? GramText
	{
		get
		{
			if (_gramUnknown || Subtraction != null)
				return null;

			var positive = _gram.FindAll(p => !p.Negated).ConvertAll(p => p.Text);
			var negative = _gram.FindAll(p => p.Negated).ConvertAll(p => p.Text);

			if (negative.Count == 0 && positive.Count > 0)
				return (Negated ? "[^ " : "[") + string.Join(" | ", positive) + "]";

			if (negative.Count == 1 && positive.Count == 0 && !Negated)
				return "[^ " + negative[0] + "]";

			return null;
		}
	}

	public void AddGram(string text, bool negated)
	{
		_gram.Add((text, negated));
	}

	public void AddUnknownGram()
	{
		_gramUnknown = true;
	}

	public static CharSet Of(char c)
	{
		var set = new CharSet();

		set.AddRange(c, c);

		return set;
	}

	public void AddRange(char low, char high)
	{
		_ranges.Add((low, high));
		_gram.Add((GramChar(low) + (low == high ? "" : ".." + GramChar(high)), false));
	}

	static string GramChar(char c)
	{
		if (c >= ' ' && c <= '~' && c != '\'' && c != '\\')
			return "'" + c + "'";

		return "'\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture) + "'";
	}

	public void AddTest(string key, Func<char, bool> test, bool negated)
	{
		_tests.Add((key, test, negated));
	}

	// RegexCharClass.AddCaseEquivalences: every character of the ranges brings the characters
	// that are its case equivalents. Categories are left as they are.
	public void AddCaseEquivalences()
	{
		var count = _ranges.Count;

		for (var i = 0; i < count; i++)
		{
			var (low, high) = _ranges[i];

			for (int c = low; c <= high; c++)
			{
				foreach (var other in CaseEquivalence.Of((char)c))
				{
					if (other != c)
						AddRange(other, other);
				}
			}
		}
	}

	bool BaseContains(char c)
	{
		foreach (var (low, high) in _ranges)
		{
			if (c >= low && c <= high)
				return true;
		}

		foreach (var (_, test, negated) in _tests)
		{
			if (test(c) != negated)
				return true;
		}

		return false;
	}

	public bool Contains(char c)
	{
		if (BaseContains(c) == Negated)
			return false;

		return Subtraction == null || !Subtraction.Contains(c);
	}

	ulong[]? _bits;

	// Made word by word: ranges set directly, each test's bitmap or'd in, the negation and the
	// subtraction applied to whole words.
	public ulong[] Bits
	{
		get
		{
			if (_bits != null)
				return _bits;

			var bits = new ulong[1024];

			foreach (var (low, high) in _ranges)
			{
				for (int c = low; c <= high; c++)
					bits[c >> 6] |= 1UL << (c & 63);
			}

			foreach (var (key, test, negated) in _tests)
			{
				var testBits = TestBits.GetOrAdd(key, _ =>
				{
					var made = new ulong[1024];

					for (var c = 0; c < 65536; c++)
					{
						if (test((char)c))
							made[c >> 6] |= 1UL << (c & 63);
					}

					return made;
				});

				for (var i = 0; i < bits.Length; i++)
					bits[i] |= negated ? ~testBits[i] : testBits[i];
			}

			if (Negated)
			{
				for (var i = 0; i < bits.Length; i++)
					bits[i] = ~bits[i];
			}

			if (Subtraction != null)
			{
				var subtract = Subtraction.Bits;

				for (var i = 0; i < bits.Length; i++)
					bits[i] &= ~subtract[i];
			}

			return _bits = bits;
		}
	}

	List<(char Low, char High)>? _rangeList;

	// The set as a list of ranges, for the compiler to test with comparisons; whole words of
	// zeros or ones are passed over at once.
	public List<(char Low, char High)> Ranges()
	{
		if (_rangeList != null)
			return _rangeList;

		var bits   = Bits;
		var result = new List<(char Low, char High)>();
		var start  = -1;
		var c      = 0;

		while (c < 65536)
		{
			var word = bits[c >> 6];

			if ((c & 63) == 0 && (word == 0 || word == ulong.MaxValue))
			{
				var inWord = word != 0;

				if (inWord && start < 0)
					start = c;
				else if (!inWord && start >= 0)
				{
					result.Add(((char)start, (char)(c - 1)));
					start = -1;
				}

				c += 64;
				continue;
			}

			var inSet = (word & (1UL << (c & 63))) != 0;

			if (inSet && start < 0)
				start = c;
			else if (!inSet && start >= 0)
			{
				result.Add(((char)start, (char)(c - 1)));
				start = -1;
			}

			c++;
		}

		if (start >= 0)
			result.Add(((char)start, '\uFFFF'));

		return _rangeList = result;
	}
}

// Characters that match each other under IgnoreCase: those with the same invariant lower case,
// which is the relation the self check finds .NET's own table to be.
public static class CaseEquivalence
{
	static readonly char[][] Classes = Build();

	// Wider candidates: every class of the simple mappings joined, for the self check to search.
	public static readonly char[][] Candidates = BuildCandidates();

	static char[][] Build()
	{
		var members = new Dictionary<char, List<char>>();

		for (var c = 0; c < 65536; c++)
		{
			var lower = char.ToLowerInvariant((char)c);

			if (!members.TryGetValue(lower, out var list))
				members[lower] = list = [];

			list.Add((char)c);
		}

		var classes = new char[65536][];

		foreach (var list in members.Values)
		{
			var array = list.ToArray();

			foreach (var c in array)
				classes[c] = array;
		}

		return classes;
	}

	static char[][] BuildCandidates()
	{
		var parent = new int[65536];

		for (var i = 0; i < parent.Length; i++)
			parent[i] = i;

		int Find(int x)
		{
			while (parent[x] != x)
			{
				parent[x] = parent[parent[x]];
				x         = parent[x];
			}

			return x;
		}

		for (var c = 0; c < 65536; c++)
		{
			parent[Find(c)]                           = Find(char.ToLowerInvariant((char)c));
			parent[Find(char.ToUpperInvariant((char)c))] = Find(c);
		}

		var members = new Dictionary<int, List<char>>();

		for (var c = 0; c < 65536; c++)
		{
			var root = Find(c);

			if (!members.TryGetValue(root, out var list))
				members[root] = list = [];

			list.Add((char)c);
		}

		var classes = new char[65536][];

		foreach (var list in members.Values)
		{
			var array = list.ToArray();

			foreach (var c in array)
				classes[c] = array;
		}

		return classes;
	}

	public static char[] Of(char c)
	{
		return Classes[c];
	}

	public static bool Equal(char a, char b)
	{
		return a == b || ReferenceEquals(Classes[a], Classes[b]);
	}
}

// Shorthands and `\p{…}` names.
public static class CharClasses
{
	public static bool IsWord(char c)
	{
		return Build.IsWordChar(c) && c != '\u200C' && c != '\u200D';
	}

	public static bool IsBoundaryWord(char c)
	{
		return Build.IsWordChar(c);
	}

	public static bool IsDigit(char c)
	{
		return char.GetUnicodeCategory(c) == UnicodeCategory.DecimalDigitNumber;
	}

	public static bool IsSpace(char c)
	{
		return char.IsWhiteSpace(c);
	}

	public static void AddShorthand(CharSet set, char kind)
	{
		switch (kind)
		{
			case 'w': set.AddTest("w", IsWord,  false); break;
			case 'W': set.AddTest("w", IsWord,  true);  break;
			case 'd': set.AddTest("d", IsDigit, false); break;
			case 'D': set.AddTest("d", IsDigit, true);  break;
			case 's': set.AddTest("s", IsSpace, false); break;
			case 'S': set.AddTest("s", IsSpace, true);  break;
			default:  throw new InvalidOperationException(kind.ToString());
		}

		var text = char.ToLowerInvariant(kind) switch
		{
			'w' => @"\p{L} | \p{Mn} | \p{Nd} | \p{Pc}",
			'd' => @"\p{Nd}",
			_   => @"'\t'..'\r' | '\u0085' | \p{Z}",
		};

		set.AddGram(text, char.IsUpper(kind));
	}

	static readonly Dictionary<string, UnicodeCategory[]> Categories = new(StringComparer.Ordinal)
	{
		["Lu"] = [UnicodeCategory.UppercaseLetter],
		["Ll"] = [UnicodeCategory.LowercaseLetter],
		["Lt"] = [UnicodeCategory.TitlecaseLetter],
		["Lm"] = [UnicodeCategory.ModifierLetter],
		["Lo"] = [UnicodeCategory.OtherLetter],
		["LuLlLt"] = [UnicodeCategory.UppercaseLetter, UnicodeCategory.LowercaseLetter, UnicodeCategory.TitlecaseLetter],
		["L"]  = [UnicodeCategory.UppercaseLetter, UnicodeCategory.LowercaseLetter, UnicodeCategory.TitlecaseLetter,
		          UnicodeCategory.ModifierLetter, UnicodeCategory.OtherLetter],
		["Mn"] = [UnicodeCategory.NonSpacingMark],
		["Mc"] = [UnicodeCategory.SpacingCombiningMark],
		["Me"] = [UnicodeCategory.EnclosingMark],
		["M"]  = [UnicodeCategory.NonSpacingMark, UnicodeCategory.SpacingCombiningMark, UnicodeCategory.EnclosingMark],
		["Nd"] = [UnicodeCategory.DecimalDigitNumber],
		["Nl"] = [UnicodeCategory.LetterNumber],
		["No"] = [UnicodeCategory.OtherNumber],
		["N"]  = [UnicodeCategory.DecimalDigitNumber, UnicodeCategory.LetterNumber, UnicodeCategory.OtherNumber],
		["Pc"] = [UnicodeCategory.ConnectorPunctuation],
		["Pd"] = [UnicodeCategory.DashPunctuation],
		["Ps"] = [UnicodeCategory.OpenPunctuation],
		["Pe"] = [UnicodeCategory.ClosePunctuation],
		["Pi"] = [UnicodeCategory.InitialQuotePunctuation],
		["Pf"] = [UnicodeCategory.FinalQuotePunctuation],
		["Po"] = [UnicodeCategory.OtherPunctuation],
		["P"]  = [UnicodeCategory.ConnectorPunctuation, UnicodeCategory.DashPunctuation, UnicodeCategory.OpenPunctuation,
		          UnicodeCategory.ClosePunctuation, UnicodeCategory.InitialQuotePunctuation,
		          UnicodeCategory.FinalQuotePunctuation, UnicodeCategory.OtherPunctuation],
		["Sm"] = [UnicodeCategory.MathSymbol],
		["Sc"] = [UnicodeCategory.CurrencySymbol],
		["Sk"] = [UnicodeCategory.ModifierSymbol],
		["So"] = [UnicodeCategory.OtherSymbol],
		["S"]  = [UnicodeCategory.MathSymbol, UnicodeCategory.CurrencySymbol, UnicodeCategory.ModifierSymbol,
		          UnicodeCategory.OtherSymbol],
		["Zs"] = [UnicodeCategory.SpaceSeparator],
		["Zl"] = [UnicodeCategory.LineSeparator],
		["Zp"] = [UnicodeCategory.ParagraphSeparator],
		["Z"]  = [UnicodeCategory.SpaceSeparator, UnicodeCategory.LineSeparator, UnicodeCategory.ParagraphSeparator],
		["Cc"] = [UnicodeCategory.Control],
		["Cf"] = [UnicodeCategory.Format],
		["Cs"] = [UnicodeCategory.Surrogate],
		["Co"] = [UnicodeCategory.PrivateUse],
		["Cn"] = [UnicodeCategory.OtherNotAssigned],
		["C"]  = [UnicodeCategory.Control, UnicodeCategory.Format, UnicodeCategory.Surrogate, UnicodeCategory.PrivateUse,
		          UnicodeCategory.OtherNotAssigned],
	};

	// The named blocks (`IsGreek`, `IsBasicLatin`, …) are read from the runtime's own table: the
	// names and ranges are data, and copying 120 of them by hand would only add typos.
	static readonly Dictionary<string, (char Low, char High)[]> Blocks = ReadBlocks();

	static Dictionary<string, (char Low, char High)[]> ReadBlocks()
	{
		var result = new Dictionary<string, (char Low, char High)[]>(StringComparer.Ordinal);
		var type   = typeof(Regex).Assembly.GetType("System.Text.RegularExpressions.RegexCharClass");

		foreach (var field in type!.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
		{
			if (field.GetValue(null) is not string[][] table)
				continue;

			foreach (var row in table)
			{
				if (row.Length != 2 || !row[0].StartsWith("Is", StringComparison.Ordinal))
					continue;

				var ranges = new List<(char Low, char High)>();
				var text   = row[1];

				for (var i = 0; i < text.Length; i += 2)
				{
					var high = i + 1 < text.Length ? (char)(text[i + 1] - 1) : '\uFFFF';

					ranges.Add((text[i], high));
				}

				result[row[0]] = ranges.ToArray();
			}
		}

		return result;
	}

	public static int BlockCount => Blocks.Count;

	// Under IgnoreCase, .NET reads each of Ll, Lu and Lt as all three.
	public static bool TryAddProperty(CharSet set, string name, bool negated, bool ignoreCase)
	{
		if (ignoreCase && name is "Ll" or "Lu" or "Lt")
			name = "LuLlLt";

		if (Categories.TryGetValue(name, out var categories))
		{
			var mask = 0;

			foreach (var category in categories)
				mask |= 1 << (int)category;

			set.AddTest("category " + mask, c => (mask & (1 << (int)char.GetUnicodeCategory(c))) != 0, negated);
			set.AddGram(name == "LuLlLt" ? @"\p{Lu} | \p{Ll} | \p{Lt}" : @"\p{" + name + "}", negated);

			return true;
		}

		// A block is ranges, as in .NET, so IgnoreCase adds the case equivalents of its characters.
		if (Blocks.TryGetValue(name, out var ranges))
		{
			set.AddUnknownGram();

			if (!negated)
			{
				foreach (var (low, high) in ranges)
					set.AddRange(low, high);
			}
			else
			{
				var next = 0;

				foreach (var (low, high) in ranges)
				{
					if (low > next)
						set.AddRange((char)next, (char)(low - 1));

					next = high + 1;
				}

				if (next <= 0xFFFF)
					set.AddRange((char)next, '\uFFFF');
			}

			return true;
		}

		return false;
	}
}
