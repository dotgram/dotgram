using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The places of one parser class's grammar as its readers by methods record refusals at them: the code a site passes
/// the recorder (a place, or a set of places recorded as one), and the tables the class keeps to say them
/// (<see cref="CSharpEmitter.RefusalTablesSupport"/>).
/// </summary>
/// <remarks>
/// <para>
/// A code below the number of places is a place's identity (<see cref="RefusalPlace.ID"/>); a code past them is a set,
/// numbered in the order sites first asked for it. A set is the places a site that merges several alternatives would
/// name, kept as one record: one comparison where the recorder keeps it, and its places said where a refusal is said.
/// </para>
/// <para>
/// The tables are text, each number a few characters of a 64-letter alphabet, five bits a character and the sixth
/// saying another follows: the items as indices into one list of strings, each said once for the class; what each
/// place is; the sets; and the walk that numbers each publication's places, each body once, as differences from the
/// place before. A parser reads them where one of its refusals is first recorded or said, and never otherwise.
/// </para>
/// </remarks>
sealed class SaidTables
{
	/// <summary>The class nested in the parser class that holds the tables.</summary>
	public const string Holder = "RefusalPlaces_DotGram";

	/// <summary>The tables, as a site or an entry names them.</summary>
	public const string Tables = Holder + ".Tables";

	/// <summary>The facts the codes are identities of, told by the first machine that asks for a code.</summary>
	public RefusalPlaces? Facts { get; set; }

	/// <summary>Whether some reader wrote a call that names the tables, so that they are written.</summary>
	public bool Used { get; set; }

	readonly Dictionary<string, int> _setsByKey = new(StringComparer.Ordinal);

	readonly List<IReadOnlyList<int>> _sets = [];

	/// <summary>The code a site that names <paramref name="places"/> passes the recorder; -1 where it names none.</summary>
	public int Code(IReadOnlyList<int>? places)
	{
		if (places is null || places.Count == 0)
			return -1;

		var distinct = places.Distinct().ToList();

		if (distinct.Count == 1)
			return distinct[0];

		var key = string.Join(",", distinct.Select(static one => one.ToString(CultureInfo.InvariantCulture)));

		if (!_setsByKey.TryGetValue(key, out var set))
		{
			set = _sets.Count;
			_sets.Add(distinct);
			_setsByKey[key] = set;
		}

		return Facts!.Places.Count + set;
	}

	/// <summary>Where <paramref name="publication"/> stands among the publications the tables number places for.</summary>
	public int IndexOf(Publication publication)
	{
		var order = Facts!.Walks.Order;

		for (var i = 0; i < order.Count; i++)
			if (order[i].Equals(publication))
				return i;

		throw new InvalidOperationException($"'{publication.MethodName}' is no publication of the grammar the refusal tables are for.");
	}

	/// <summary>The tables as the parser class holds them, with <paramref name="said"/> saying each place's items as a message does.</summary>
	public string Render(Func<string, string> said)
	{
		var facts  = Facts ?? throw new InvalidOperationException("No machine asked for the refusal tables.");
		var places = facts.Places;
		var pool   = new List<string>();
		var pooled = new Dictionary<string, int>(StringComparer.Ordinal);
		var items  = new StringBuilder();
		var kinds  = new StringBuilder();

		foreach (var place in places)
		{
			Put(items, place.Items.Count);

			foreach (var display in place.Items)
			{
				var item = said(display);

				if (!pooled.TryGetValue(item, out var index))
				{
					index = pool.Count;
					pool.Add(item);
					pooled[item] = index;
				}

				Put(items, index);
			}

			Put(kinds,
				(place.Spacing ? 1 : 0) |
				(place.Kind == RefusalPlaceKind.Guard ? 2 : 0) |
				(place.Kind == RefusalPlaceKind.Words ? 4 : 0) |
				(place.Kind == RefusalPlaceKind.End ? 8 : 0) |
				(place.Trivia ? 16 : 0));
		}

		var sets = new StringBuilder();

		foreach (var set in _sets)
		{
			Put(sets, set.Count);

			var last = 0;

			foreach (var place in set)
			{
				Put(sets, Signed(place - last));
				last = place;
			}
		}

		var walks = facts.Walks;
		var steps = new StringBuilder();

		foreach (var body in walks.Bodies)
		{
			Put(steps, body.Count);

			var last = 0;

			foreach (var (place, called) in body)
			{
				Put(steps, (Signed(place - last) << 1) | (called >= 0 ? 1 : 0));

				if (called >= 0)
					Put(steps, called + 1);

				last = place;
			}
		}

		var publications = new StringBuilder();

		foreach (var (trivia, rule, top) in walks.Publications)
		{
			Put(publications, trivia + 1);
			Put(publications, rule);
			Put(publications, top + 1);
		}

		var file = new Writer(0);

		file.Line("// The places of the grammar a refusal is recorded at, what each says and how each publication numbers them:");
		file.Line("// read the first time a refusal is recorded or said, and never by a parse that succeeds.");

		using (file.Block($"private static class {Holder}"))
		{
			file.Line("internal static readonly RefusalTables_DotGram Tables = new RefusalTables_DotGram(");

			using (file.Indent())
			{
				file.Line("Pool,");
				file.Line($"\"{items}\",");
				file.Line($"\"{kinds}\",");
				file.Line($"\"{sets}\",");
				file.Line($"\"{steps}\",");
				file.Line($"\"{publications}\");");
			}

			file.Line();

			using (file.Block("private static string[] Pool()"))
			{
				file.Line("return new string[]");
				file.Line("{");

				using (file.Indent())
					foreach (var item in pool)
						file.Line($"\"{item}\",");

				file.Line("};");
			}
		}

		return file.ToString();
	}

	/// <summary>A difference kept with its sign in the lowest bit, so that a small one is a small number either way.</summary>
	static int Signed(int value)
	{
		return (value << 1) ^ (value >> 31);
	}

	/// <summary>One number in the tables' alphabet: five bits a character, lowest first, the sixth saying another follows.</summary>
	static void Put(StringBuilder text, int value)
	{
		if (value < 0)
			throw new ArgumentOutOfRangeException(nameof(value), value, "The refusal tables hold no negative number.");

		do
		{
			var digit = value & 31;

			value >>= 5;

			if (value != 0)
				digit |= 32;

			text.Append(digit switch
			{
				< 10 => (char)('0' + digit),
				< 36 => (char)('A' + digit - 10),
				< 62 => (char)('a' + digit - 36),
				62   => '-',
				_    => '_',
			});
		}
		while (value != 0);
	}
}
