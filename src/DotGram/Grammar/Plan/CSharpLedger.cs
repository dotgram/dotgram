using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Plan;

/// <summary>How a one-character test reads a call of a rule meant to be written where it is called.</summary>
enum TestSpelling
{
	/// <summary>The rule's body written out where it is called, as the test of its own character.</summary>
	Expanded,

	/// <summary>
	/// The distinct tests the rule reaches, each once: its body written out would pass the ceiling on
	/// what is written in place, though it still reads one character.
	/// </summary>
	Capped,
}

/// <summary>
/// What one machine's readers print that is C# and nothing else: the numbers, names and orders the
/// printed text takes, which a printer of another language never needs.
/// </summary>
/// <remarks>
/// <para>
/// Beside the plan's facts (<see cref="RecordSites"/>, <see cref="WriteDecisions"/>, <see cref="MachinePlan.ReadInPlace"/>),
/// which say what is read, what is recorded and where a reading can fail, and which hold for any
/// target. What is held here only spells those facts the way the C# parser has always spelled them,
/// so that the text printed from the plan is the text printed before it:
/// </para>
/// <list type="bullet">
/// <item>
/// The number of each set of items a refusal names (<c>ExpectedSet_DotGram(n)</c>). Numbered by the
/// list the machine looks its sets up in — one the file's machines share, or one of its own — in the
/// order the sets are first asked for, and a reader's are first asked for by the compilation of the
/// same rules as the engine's, which is never printed: so the numbers follow that compilation. Which
/// places share one set is not a number but the items themselves: within one list the same items are
/// the same set, and the sets of two lists never meet in one refusal, since one parse reads one
/// machine and the machine that reads a token again keeps its refusals to itself.
/// </item>
/// <item>
/// How a one-character test reads a call of a rule meant in place (<see cref="TestSpelling"/>): that
/// the call reads one character is the plan's (<c>ExecutionPlan.OneCharacter</c>), and the two
/// spellings test the same characters.
/// </item>
/// <item>
/// The order of the file's value tables, by which a value is numbered, and the table each type the
/// readers name a value by was found in, or none.
/// </item>
/// <item>The tag that tells this machine's names from its siblings'.</item>
/// <item>The numbers a trace build gives the rules and the guards whose events the readers report.</item>
/// </list>
/// <para>
/// Filled as <see cref="RecordSites"/> is, and complete only once the readers are printed: by the
/// planning stage's pass over the rules, by the numbering of the sets that pass held unnumbered, which is
/// done where the machine is printed, and by what is printed only and holds what it decides as it is
/// printed: each entry's reading, and what is printed after the readers' methods — the entries, the
/// struct, the builder, the walk that builds the values after the parse. The readers' methods read it; a
/// fact they ask for that was not held throws, and so does a fact answered twice otherwise.
/// </para>
/// <para>
/// Not held here: what else the never-printed engine compilation numbers or orders before the readers
/// ask — character class, set and bit tables, the shared helpers each written once, guard methods and
/// the locals a folded comparison is held in — and which sets the file's table of sets writes, and so
/// its order: the calls that compilation wrote into states it never prints count as written. Those are
/// names, orders and dead data too, and the readers' text depends on that compilation through nothing
/// else.
/// </para>
/// </remarks>
sealed class CSharpLedger
{
	readonly Dictionary<string, int> _sets = new(StringComparer.Ordinal);
	readonly List<(string Items, int Number)> _setOrder = [];
	readonly Dictionary<Node, TestSpelling> _tests = new(NodeIdentity.Instance);
	readonly Dictionary<RuleSymbol, int> _traceRules = [];
	readonly Dictionary<Node, int> _traceGuards = new(NodeIdentity.Instance);

	IReadOnlyList<string>? _valueTables;
	readonly Dictionary<string, int> _tables = new(StringComparer.Ordinal);
	(string Variant, string? Id)? _tag;

	/// <summary>How many sets are held.</summary>
	public int SetCount => _sets.Count;

	/// <summary>How many one-character tests of a call are held.</summary>
	public int TestCount => _tests.Count;

	/// <summary>How many rules and guards a trace build's events are numbered for.</summary>
	public int TraceCount => _traceRules.Count + _traceGuards.Count;

	/// <summary>Every set held, by its items as a refusal writes them, with its number, in the order first held.</summary>
	public IReadOnlyList<(string Items, int Number)> Sets => _setOrder;

	/// <summary>Every one-character test of a call held, by the call, with how it is spelled.</summary>
	public IEnumerable<KeyValuePair<Node, TestSpelling>> Tests => _tests;

	/// <summary>Holds the number of a set; the same items numbered otherwise throw.</summary>
	/// <param name="items">The items as the printed set writes them, escaped and joined: the key the machine looks its sets up by.</param>
	public void RecordSet(string items, int number)
	{
		if (_sets.TryGetValue(items, out var held))
		{
			if (held != number)
				throw new InvalidOperationException($"A set was numbered twice, as {held} and as {number}: {items}");

			return;
		}

		_sets.Add(items, number);
		_setOrder.Add((items, number));
	}

	/// <summary>The number of a set.</summary>
	/// <exception cref="InvalidOperationException">The set was never numbered: the planning stage did not ask for it.</exception>
	public int SetOf(string items)
	{
		if (!_sets.TryGetValue(items, out var number))
			throw new InvalidOperationException($"A set is printed that the plan did not number: {items}");

		return number;
	}

	/// <summary>Holds how a one-character test of <paramref name="call"/> is spelled; spelled otherwise before, it throws.</summary>
	public TestSpelling RecordTest(Node call, TestSpelling spelling)
	{
		if (_tests.TryGetValue(call, out var held))
		{
			if (held != spelling)
				throw new InvalidOperationException($"A one-character test of {call} was spelled twice, {held} and {spelling}.");

			return held;
		}

		_tests.Add(call, spelling);

		return spelling;
	}

	/// <summary>How a one-character test of <paramref name="call"/> is spelled.</summary>
	/// <exception cref="InvalidOperationException">The test was never spelled: the planning stage did not read it.</exception>
	public TestSpelling TestOf(Node call)
	{
		if (!_tests.TryGetValue(call, out var spelling))
			throw new InvalidOperationException($"A one-character test of {call} is printed where the plan did not spell it.");

		return spelling;
	}

	/// <summary>The file's value tables, in the order a value is numbered by; set once.</summary>
	/// <exception cref="InvalidOperationException">Read before it was set, or set twice otherwise.</exception>
	public IReadOnlyList<string> ValueTables
	{
		get
		{
			return _valueTables ?? throw new InvalidOperationException("The value tables are printed where the plan did not order them.");
		}
		set
		{
			if (_valueTables is not null && !_valueTables.SequenceEqual(value, StringComparer.Ordinal))
				throw new InvalidOperationException("The value tables of one machine were ordered twice, and otherwise.");

			_valueTables = [.. value];
		}
	}

	/// <summary>
	/// Holds the table a value of <paramref name="type"/> is kept in, by where it stands among
	/// <see cref="ValueTables"/>, or -1 where the type has none; answered otherwise before, or other than
	/// the held order says, it throws.
	/// </summary>
	public int RecordTable(string type, int table)
	{
		var listed = ValueTables.Count;
		var at     = -1;

		for (var i = 0; i < listed; i++)
			if (ValueTables[i] == type)
				at = i;

		if (at != table)
			throw new InvalidOperationException($"The value table of {type} is {table}, where the ordered tables say {at}.");

		if (_tables.TryGetValue(type, out var held) && held != table)
			throw new InvalidOperationException($"The value table of {type} was given twice, as {held} and as {table}.");

		_tables[type] = table;

		return table;
	}

	/// <summary>The table a value of <paramref name="type"/> is kept in, or -1 where it has none, as it was held.</summary>
	/// <exception cref="InvalidOperationException">Never asked while the readers were settled: the planning stage did not read it.</exception>
	public int TableOf(string type)
	{
		if (!_tables.TryGetValue(type, out var table))
			throw new InvalidOperationException($"A value of {type} is printed where the plan did not say which table holds it.");

		return table;
	}

	/// <summary>What tells this machine's names from its siblings': the variant and the author's name; set once.</summary>
	/// <exception cref="InvalidOperationException">Read before it was set, or set twice otherwise.</exception>
	public (string Variant, string? Id) Tag
	{
		get
		{
			return _tag ?? throw new InvalidOperationException("The machine's names are printed where the plan did not tag them.");
		}
		set
		{
			if (_tag is { } held && held != value)
				throw new InvalidOperationException("One machine was tagged twice, and otherwise.");

			_tag = value;
		}
	}

	/// <summary>Whether the tag and the value tables are held.</summary>
	public bool Named => _tag is not null && _valueTables is not null;

	/// <summary>Holds the number a trace build's events of <paramref name="rule"/> carry; numbered otherwise before, it throws.</summary>
	public int RecordTrace(RuleSymbol rule, int number)
	{
		return Recorded(_traceRules, rule, number, rule.Name);
	}

	/// <summary>The number a trace build's events of <paramref name="rule"/> carry.</summary>
	/// <exception cref="InvalidOperationException">Never numbered: the planning stage did not report it.</exception>
	public int TraceOf(RuleSymbol rule)
	{
		return _traceRules.TryGetValue(rule, out var number)
			? number
			: throw new InvalidOperationException($"A trace event of '{rule.Name}' is printed where the plan did not number it.");
	}

	/// <summary>Holds the number a trace build's events of <paramref name="guard"/> carry; numbered otherwise before, it throws.</summary>
	public int RecordTrace(Node.Guard guard, int number)
	{
		return Recorded(_traceGuards, guard, number, guard.Text);
	}

	/// <summary>The number a trace build's events of <paramref name="guard"/> carry.</summary>
	/// <exception cref="InvalidOperationException">Never numbered: the planning stage did not report it.</exception>
	public int TraceOf(Node.Guard guard)
	{
		return _traceGuards.TryGetValue(guard, out var number)
			? number
			: throw new InvalidOperationException($"A trace event of the guard @{guard.Text} is printed where the plan did not number it.");
	}

	static int Recorded<T>(Dictionary<T, int> held, T key, int number, string said)
		where T : notnull
	{
		if (held.TryGetValue(key, out var already))
		{
			if (already != number)
				throw new InvalidOperationException($"A trace event of {said} was numbered twice, as {already} and as {number}.");

			return already;
		}

		held.Add(key, number);

		return number;
	}
}
