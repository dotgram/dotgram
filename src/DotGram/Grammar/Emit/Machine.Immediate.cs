using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

sealed partial class Machine
{
	/// <summary>
	/// The longest list a stack's take copies with a loop rather than Array.Copy: below some ten
	/// elements the fixed cost of Array.Copy is more than the copy itself (a percent of the
	/// instructions of a query-language and of a PostgreSQL corpus, measured).
	/// </summary>
	const int ShortCopy = 8;

	/// <summary>One store is shared by all immediate machines in the generated class.</summary>
	internal static void ShareImmediateStacks(IEnumerable<Machine> machines)
	{
		var carriers = machines.Select(machine => machine.Carrier).OfType<ImmediateCarrier>().ToList();
		if (carriers.Count < 2)
			return;

		var stacks = new HashSet<string>(carriers.SelectMany(carrier => carrier.GatheredRequirements), StringComparer.Ordinal);
		var listed = new HashSet<string>(carriers.SelectMany(carrier => carrier.ListedRequirements), StringComparer.Ordinal);
		var handed = new HashSet<string>(carriers.SelectMany(carrier => carrier.HandedRequirements), StringComparer.Ordinal);

		foreach (var carrier in carriers)
		{
			carrier.SharedRequirements = stacks;
			carrier.SharedListed       = listed;
			carrier.SharedHanded       = handed;
		}
	}

	/// <summary>The class an immediate parser rents: only the stacks its readers require.</summary>
	/// <remarks>
	/// <para>
	/// A stack per type for what a rule gathers across turns, and one for pieces of text,
	/// marked and unwound by count like the tape's references and taken as one array when
	/// the record is written — the one allocation a hand-written parser makes for a list.
	/// </para>
	/// <para>
	/// The registers a value is handed through from callee to caller are not here but in the
	/// reader itself (<see cref="ImmediateCarrier.ReaderRegisters"/>): a reader writes one for
	/// every value it builds, and written into this class, on the heap, each went through
	/// the collector's write barrier — a fifth of the parse, measured on the SQL yardstick.
	/// </para>
	/// </remarks>
	/// <param name="isReference">
	/// Whether a value type is a class, which decides how its stack is written to
	/// (<see cref="Machine.IsReferenceType"/>); null treats every type as a struct.
	/// </param>
	/// <param name="listed">
	/// The stacks a list is taken off together with the element read before its mark
	/// (<see cref="ImmediateCarrier.ListedRequirements"/>); null where none is.
	/// </param>
	/// <param name="handed">
	/// The stacks some record takes a run from that a guard was handed straight before it
	/// (<see cref="ImmediateCarrier.Collect"/>): those have a <c>Taken</c> beside their <c>Take</c>.
	/// </param>
	internal static string ImmediateValuesClass(IReadOnlyList<string> valueTypes, IReadOnlyCollection<string> stacks, string? stateType = null, bool markPositions = false, Func<string, bool>? isReference = null, IReadOnlyCollection<string>? listed = null, IReadOnlyCollection<string>? handed = null)
	{
		var text = new StringBuilder();

		text.Append("/// <summary>The stacks used by immediate readers in this class (Machine.Immediate.cs).</summary>\n");
		text.Append("sealed class ImmediateValues_DotGram\n{\n");

		// The stacks the class has, in the order they are written. Where there are many, a
		// stack's place here is its number in the list the store keeps of the ones a parse
		// pushed onto (CSharpEmitter.ListedTables, as the tape's store lists its tables).
		var written = new[] { "Text", "Spans" }.Concat(valueTypes.Select(TableName)).Where(stacks.Contains).ToList();
		var keepsWritten = written.Count >= CSharpEmitter.ListedTables;

		Stack(text, "string", "Text");

		// Where each piece of a gathered run of text began and ended, as one number: the
		// run is joined the way the tape joins it, which needs the positions and not the text.
		Stack(text, "long", "Spans");

		// The marks standing over what is being read (§7.8). An array here rather than in
		// the reader because it grows and is worth keeping between parses; how deep it
		// stands is the reader's own field, being written at every mark.
		if (stateType is not null)
			text.Append("\tinternal ").Append(stateType).Append("[] MarkState = new ")
				.Append(stateType).Append("[8];\n\n");

		// And where each was placed, for a factory that names `parserMarks`.
		if (stateType is not null && markPositions)
			text.Append("\tinternal int[] MarkAt = new int[8];\n\n");

		for (var i = 0; i < valueTypes.Count; i++)
			Stack(text, valueTypes[i], TableName(valueTypes[i]));

		if (stacks.Count != 0 || stateType is not null)
		{
			text.Append('\n');

			// What Return asks of the stacks between them, kept as they are pushed onto and as
			// they grow rather than summed when it is asked: the room they hold and what their
			// high-water marks come to. Summed there, a store of SQL:2023's sixty-four stacks read
			// every stack's mark and every stack's length, twice over, on every return — a sixth of
			// a one-token parse, whatever the parse had pushed. A mark rises a value at a time, so
			// counting the rises is the sum of the marks.
			if (written.Count != 0)
			{
				text.Append("\t/// <summary>The stacks' room between them, carried as they grow rather than counted on every return.</summary>\n");
				text.Append("\tinternal long Room = ").Append(written.Count * 8).Append(";\n\n");
				text.Append("\t/// <summary>What the stacks' high-water marks come to between them: one more each time one of them rises.</summary>\n");
				text.Append("\tint _used;\n\n");
			}

			// And where there are many stacks, a list of the ones this parse pushed onto, so that
			// Return reads nothing of the rest. A stack joins it once a parse, where its mark
			// leaves zero, so the list is as long as the stacks at most.
			if (keepsWritten)
			{
				text.Append("\t/// <summary>The stacks this parse has pushed onto, each once, in the order of their first value.</summary>\n");
				text.Append("\tinternal int[] Written = new int[").Append(written.Count).Append("];\n");
				text.Append("\tinternal int WrittenCount;\n\n");
			}

			CSharpEmitter.Spares(text, "ImmediateValues_DotGram", releases: stacks.Count != 0);

			// A required stack can still be unused by this particular parse. Its high-water
			// mark includes values discarded by backtracking, so every retained reference
			// is cleared before the store is made available to another parse.
			text.Append("\tinternal static void Return(ImmediateValues_DotGram values)\n\t{\n");

			if (written.Count != 0)
			{
				// Taken before the emptying below, which zeroes it.
				text.Append("\t\tvar used = 0L + values._used;\n\n");
			}

			if (keepsWritten)
			{
				// Only the stacks the parse pushed onto, by the list it kept of them.
				text.Append("\t\tfor (var written = 0; written < values.WrittenCount; written++)\n");
				text.Append("\t\t\tswitch (values.Written[written])\n\t\t\t{\n");

				for (var i = 0; i < written.Count; i++)
					text.Append("\t\t\t\tcase ").Append(i).Append(": ").Append(Emptied(written[i])).Append(" break;\n");

				text.Append("\t\t\t}\n\n");
				text.Append("\t\tvalues.WrittenCount = 0;\n");
				text.Append("\t\tvalues._used = 0;\n");
			}
			else if (written.Count != 0)
			{
				// Few stacks: a test of each mark is cheaper than a dispatch per stack pushed onto,
				// and a parse that pushed onto none, which is most short ones, reads no mark at all.
				text.Append("\t\tif (used != 0)\n\t\t{\n");

				foreach (var tag in written)
				{
					text.Append("\t\t\tif (values.High").Append(tag).Append(" > 0)\n\t\t\t{\n");
					text.Append("\t\t\t\t").Append(Emptied(tag).Replace("; ", ";\n\t\t\t\t")).Append('\n');
					text.Append("\t\t\t}\n\n");
				}

				text.Append("\t\t\tvalues._used = 0;\n");
				text.Append("\t\t}\n");
			}

			// The bound comes after the clearing above, because the branch it opens returns:
			// a store kept past the bound reaches no line below it, and one parked with its
			// stacks still full kept every value of the last parse alive for as long as the
			// thread kept the store - which is the sentence above this method, unmet.
			var capacities = new List<string>();

			if (written.Count != 0)
				capacities.Add("values.Room");
			if (stateType is not null)
				capacities.Add("values.MarkState.Length");
			if (stateType is not null && markPositions)
				capacities.Add("values.MarkAt.Length");

			var room = written.Count == 0 ? null : "(0L + " + string.Join(" + ", capacities) + ")";

			text.Append("\n\t\t// Past the bound the store is not thrown away - that was a cliff\n");
			text.Append("\t\t// and not a bound - it is kept while the work keeps wanting it, and handed\n");
			text.Append("\t\t// to the collector once it stops (CSharpEmitter.Outsized). It is emptied\n");
			text.Append("\t\t// first, above: what is kept is the room, never what was built in it.\n");
			text.Append("\t\tif (0L + ").Append(string.Join(" + ", capacities)).Append(" > 1048576)\n");

			CSharpEmitter.Outsized(text, "ImmediateValues_DotGram", "values", room, "used");

			// Room against use, and here the two are the same quantity: every capacity summed
			// above is a stack length, and every term of `used` is that stack's high-water mark.
			// Where a grammar has no stacks at all there is nothing to read a usage from, so the
			// slot is written without a release at all, rather than with one that cannot fire.
			// Four and not two for the reason written beside the direct store: one doubling of
			// room is what a steady workload leaves behind, and two is a workload that changed.
			CSharpEmitter.Spared(text, "ImmediateValues_DotGram", "values", room, "used");
			text.Append("\t}\n\n");
		}

		text.Append("\t/// <summary>Whether a local a record would have been kept in was never written.</summary>\n");
		text.Append("\tinternal static bool IsDefault<T>(T value) => global::System.Collections.Generic.EqualityComparer<T>.Default.Equals(value, default!);\n");
		text.Append("}\n");

		return text.ToString().Replace("\n", Lines.Ending);

		// What empties one stack: to its high-water mark, and the mark and the count with it.
		static string Emptied(string tag)
		{
			return $"global::System.Array.Clear(values.Stack{tag}, 0, values.High{tag}); values.Count{tag} = values.High{tag} = 0;";
		}

		void Stack(StringBuilder text, string type, string tag)
		{
			if (!stacks.Contains(tag))
				return;

			// `new T[8]` where the element type is itself an array is written `new E[8][]`,
			// not `new E[][8]` (CSharpEmitter.NewArray). A rule whose value is a sequence
			// gathered across turns is exactly that type.
			string Made(string count)
			{
				return CSharpEmitter.NewArray(type, count);
			}

			text.Append("\tinternal ").Append(type).Append("[] Stack").Append(tag).Append(" = ").Append(Made("8")).Append(";\n");
			text.Append("\tinternal int Count").Append(tag).Append(";\n");
			text.Append("\tinternal int High").Append(tag).Append(";\n\n");
			text.Append("\tinternal void Push").Append(tag).Append('(').Append(type).Append(" item)\n\t{\n");
			text.Append("\t\tif (Count").Append(tag).Append(" == Stack").Append(tag).Append(".Length)\n\t\t{\n");
			text.Append("\t\t\tglobal::System.Array.Resize(ref Stack").Append(tag).Append(", Count").Append(tag).Append(" * 2);\n");
			text.Append("\t\t\tRoom += Count").Append(tag).Append(";\n");
			text.Append("\t\t}\n\n");

			// A store into an array of a class type is checked on every write against the
			// array's runtime element type - an array of a derived type may stand behind a
			// reference to the base's - and for a type nothing seals the check is a call into
			// the runtime that walks the item's bases: a tenth of a FIX parse, every field of
			// which goes onto the stack of an abstract type. A span over the array checks the
			// array's type once, at its own construction, and writes without the call. Said
			// only of a class: a struct's store was never checked, and a string's the compiler
			// already knows is sealed.
			if (isReference is not null && isReference(type) && type != "string")
			{
				text.Append("\t\t// Through a span and not the array: the array's store checks the item against the\n");
				text.Append("\t\t// array's runtime element type on every write, the span once, at its construction.\n");
				text.Append("\t\tnew global::System.Span<").Append(type).Append(">(Stack").Append(tag).Append(")[Count").Append(tag).Append("++] = item;\n\n");
			}
			else
			{
				text.Append("\t\tStack").Append(tag).Append("[Count").Append(tag).Append("++] = item;\n\n");
			}

			text.Append("\t\tif (Count").Append(tag).Append(" > High").Append(tag).Append(")\n\t\t{\n");

			if (keepsWritten)
			{
				text.Append("\t\t\tif (High").Append(tag).Append(" == 0)\n");
				text.Append("\t\t\t\tWritten[WrittenCount++] = ").Append(written.IndexOf(tag)).Append(";\n\n");
			}

			text.Append("\t\t\tHigh").Append(tag).Append(" = Count").Append(tag).Append(";\n");
			text.Append("\t\t\t_used++;\n");
			text.Append("\t\t}\n\t}\n\n");
			text.Append("\t/// <summary>What was pushed since the mark, as one array, and the stack back at the mark.</summary>\n");
			text.Append("\tinternal ").Append(type).Append("[] Take").Append(tag).Append("(int from)\n\t{\n");
			text.Append("\t\tvar taken = Peek").Append(tag).Append("(from);\n\n");
			text.Append("\t\tCount").Append(tag).Append(" = from;\n\n");
			text.Append("\t\treturn taken;\n\t}\n\n");

			// A list written `X & (sep & X)*` with no `=>`: the element read first and the rest
			// pushed since the mark, in the one array that is the value, rather than the rest
			// taken into an array of its own and copied once more behind the first.
			if (listed is not null && listed.Contains(tag))
			{
				text.Append("\t/// <summary>The value read before the mark, then what was pushed since the mark, as one array, and the stack back at the mark.</summary>\n");
				text.Append("\tinternal ").Append(type).Append("[] TakeAfter").Append(tag).Append('(').Append(type).Append(" first, int from)\n\t{\n");
				text.Append("\t\tvar count = Count").Append(tag).Append(" - from;\n");
				text.Append("\t\tvar taken = ").Append(Made("count + 1")).Append(";\n\n");
				text.Append("\t\ttaken[0] = first;\n\n");
				text.Append("\t\tif (count <= ").Append(ShortCopy).Append(")\n\t\t{\n");
				text.Append("\t\t\tfor (var index = 0; index < count; index++)\n");
				text.Append("\t\t\t\ttaken[index + 1] = Stack").Append(tag).Append("[from + index];\n\t\t}\n");
				text.Append("\t\telse\n");
				text.Append("\t\t\tglobal::System.Array.Copy(Stack").Append(tag).Append(", from, taken, 1, count);\n\n");
				text.Append("\t\tCount").Append(tag).Append(" = from;\n\n");
				text.Append("\t\treturn taken;\n\t}\n\n");
			}

			text.Append("\t/// <summary>What was pushed since the mark, as one array, the stack left as it is.</summary>\n");
			text.Append("\tinternal ").Append(type).Append("[] Peek").Append(tag).Append("(int from)\n\t{\n");
			text.Append("\t\tvar count = Count").Append(tag).Append(" - from;\n\n");
			text.Append("\t\tif (count == 0)\n\t\t\treturn global::System.Array.Empty<").Append(type).Append(">();\n\n");
			text.Append("\t\tvar taken = ").Append(Made("count")).Append(";\n\n");

			// A short list, which most are, is copied by a loop (ShortCopy), as TakeAfter copies one.
			text.Append("\t\tif (count <= ").Append(ShortCopy).Append(")\n\t\t{\n");
			text.Append("\t\t\tfor (var index = 0; index < count; index++)\n");
			text.Append("\t\t\t\ttaken[index] = Stack").Append(tag).Append("[from + index];\n\n");
			text.Append("\t\t\treturn taken;\n\t\t}\n\n");
			text.Append("\t\tglobal::System.Array.Copy(Stack").Append(tag).Append(", from, taken, 0, count);\n\n");
			text.Append("\t\treturn taken;\n\t}\n\n");

			if (handed is null || !handed.Contains(tag))
				return;

			text.Append("\t/// <summary>What was pushed since the mark, in the array a guard was handed of it straight before, and the stack back at the mark.</summary>\n");
			text.Append("\tinternal ").Append(type).Append("[] Taken").Append(tag).Append("(int from, ").Append(type).Append("[] peeked)\n\t{\n");
			text.Append("\t\tCount").Append(tag).Append(" = from;\n\n");
			text.Append("\t\treturn peeked;\n\t}\n\n");
		}
	}

	/// <summary>
	/// Whether the immediate reader builds this list without its factory: a list written
	/// <c>X &amp; (sep &amp; X)*</c> with no <c>=&gt;</c> (§4.1 case 2), whose value is the first
	/// element and then every element of the repetition.
	/// </summary>
	/// <remarks>
	/// The factory counts those into an array of its own and copies in the one the repetition was
	/// taken off the stack into; the reader takes the first and the rest together instead, into the
	/// one array that is the value, filled once (<c>TakeAfter</c>). Only where that is all the
	/// factory does: two members, both gathered, of the element's own type - no call spread in
	/// place, none that may be absent and skipped - the first read once and always, a value or a
	/// text cut where it was read, the second gathered across turns. Asked again where the
	/// factories are written: one no reading calls is not written.
	/// </remarks>
	internal bool TakesListTogether(RuleSymbol rule, int factory)
	{
		if (!CarriesImmediately || factory < 0 || !_factories.TryGetValue(rule, out var factories) ||
			factory >= factories.Count || IsExtent(rule) || IsStep(rule, factory) ||
			_settings.Reread is { } reread && reread.Contains(rule))
		{
			return false;
		}

		var made    = factories[factory];
		var members = DirectMembers(rule, factory);

		if (made.Of is not Node.Construct { How: Construction.Sequence { Taken: var gathered } } ||
			members is not [var first, var rest] ||
			first.Shape is not (MemberShape.Record or MemberShape.Text) || rest.Shape != MemberShape.Records ||
			first.Member is not { IsSequence: false, IsOptional: false, Element: null, Rule: { } single } ||
			rest.Member is not { IsSequence: true, Element: null, Rule: { } repeated })
		{
			return false;
		}

		var element = _results.ValueOf(repeated);

		return (gathered is null || gathered.Contains(first.Member.Name) && gathered.Contains(rest.Member.Name)) &&
			single != rule && repeated != rule &&
			_results.ValueOf(single) == element &&
			_results.QualifiedOf(rule)?.TrimEnd('?') == element + "[]" &&
			DirectArguments(rule, made, members, static () => "", static () => "", static () => "", static _ => "").Count == 2;
	}

	/// <summary>
	/// No deferral: a <c>=&gt;</c> is called the moment its alternative has been read, and
	/// the value is the author's own object from then on.
	/// </summary>
	/// <remarks>
	/// <para>
	/// There is no record. A captured value lives in the reader's local of its own type, a
	/// gathered member is a list, the value so far of a fold is the accumulator itself, and
	/// when the reader reaches the end of an alternative it calls the construction with those
	/// locals as arguments and puts the result in the register for its type. An abandoned
	/// alternative has already called its construction — that is the one thing this carrier
	/// gives up, and <see cref="CarrierKind.Immediate"/> says who is answerable for it — and
	/// leaves nothing to unwind, because nothing it made is anywhere but in locals about to
	/// go out of scope.
	/// </para>
	/// <para>
	/// Where the grammar says its constructions may throw (<see cref="Holds"/>), what one throws
	/// is not let out of an abandoned reading either. The call
	/// stands in a <c>try</c>: on a throw the register is left default and the exception is
	/// held in the reader's journal (<c>Faulted_DotGram</c>), and the reading goes on. A held
	/// exception is thrown where the tape would have built the value it came from — at
	/// acceptance the first of all (<see cref="BuildRoot"/>), and before a guard the first
	/// raised under a value the guard names (<see cref="GuardAsks"/>) — and the journal is cut
	/// back with the marks wherever a reading is given up (<see cref="MarkRecords"/>,
	/// <see cref="UnwindRecords"/>), so one raised in a reading the parse abandons or refuses
	/// never escapes a publication (§7.5). While one is held, a construction whose value nothing
	/// asks for before the answer is not run at all (<see cref="Held"/>), so a refused input pays
	/// for one exception and not for one an element.
	/// </para>
	/// <para>
	/// A guard costs nothing extra here: what it asks for has been built already.
	/// </para>
	/// <para>
	/// <b>What it does not carry yet</b>, and refuses so that the tape does instead:
	/// recovery, and an extent collected across the turns of a repetition — the stack to
	/// collect on would be a stack of spans, and nothing else ever stores one. A single
	/// extent is carried: a <c>SourceSpan</c>-typed rule has no record to be the span of,
	/// and needs none, the two positions being the reader's own locals.
	/// </para>
	/// </remarks>
	sealed class ImmediateCarrier(Machine machine) : ValueCarrier
	{
		// The record under construction: what Begin was told, and the members put since.
		RuleSymbol? _rule;
		int _factory;
		string? _start, _end;
		readonly List<(DirectMember Member, string Value)> _puts = [];

		// What the record would have taken off the stacks, for a reading that does not build:
		// the stacks go back to the rule's marks all the same, or what it pushed is taken by
		// whichever rule collects next.
		readonly List<string> _drops = [];

		// What the record takes off a stack, member by member, and from which mark: a list the
		// reader takes together with its first element is taken from there (TakesListTogether).
		readonly List<(DirectMember Member, string Stack, string From)> _collected = [];
		internal readonly HashSet<string> GatheredRequirements = new(StringComparer.Ordinal);
		internal IReadOnlyCollection<string>? SharedRequirements;

		/// <summary>The stacks a list is taken off together with the element read before its mark.</summary>
		internal readonly HashSet<string> ListedRequirements = new(StringComparer.Ordinal);
		internal IReadOnlyCollection<string>? SharedListed;
		/// <summary>The stacks a record of this machine takes a run from that a guard was handed (<see cref="Collect"/>).</summary>
		internal readonly HashSet<string> HandedRequirements = new(StringComparer.Ordinal);
		internal IReadOnlyCollection<string>? SharedHanded;

		// Requirements are collected while writing the rule bodies, before entries and
		// reader fields. Sharing the generated store must not add needs to this reader.
		bool NeedsStorage => Marks || GatheredRequirements.Count != 0;
		bool _accumulated;

		/// <remarks>
		/// The stacks, and everything a construction called inside a reader may ask for:
		/// the tokens over kinds, since a text member is cut where it is read; the input and
		/// the context where any factory names them.
		/// </remarks>
		public override IEnumerable<(string Type, string Name)> ReaderState
		{
			get
			{
				if (NeedsStorage)
					yield return ("ImmediateValues_DotGram", "values");

				if (machine.OverKinds)
					foreach (var token in Machine.TokenState)
						yield return token;

				if (machine.UsesInput)    yield return ("string",                "parserInput");
				if (machine.UsesContext)  yield return (machine._graph.Context!, "context");
				if (machine.UsesReading)  yield return ("int",                   "parserReading");
				if (machine.UsesLocating) yield return ("int",                   "parserLocating");
			}
		}

		/// <summary>One register per value type, holding the last value built of it.</summary>
		/// <remarks>
		/// The tape hands a value from callee to caller through <c>ways.Last</c>, an index
		/// into a log; this hands it through a field of the value's own type. It is sound for
		/// the same reason the index is: every valued rule writes its own record last, after
		/// everything it captured, so when a reader returns the register of its type holds
		/// its value and nothing has come between. A field of the reader and not of the
		/// store it rents, for the reason <see cref="ValueCarrier.ReaderRegisters"/> gives.
		/// </remarks>
		public override IEnumerable<(string Type, string Name)> ReaderRegisters
		{
			get
			{
				// This machine's own types, not the file's: the tables are numbered over every
				// machine's union, but a register is read only by rules of this machine, and a
				// reader is a struct the entry constructs — and so zeroes — on every parse. With
				// the union, SQL:2023's one-token readers carried three hundred registers,
				// three kilobytes written to nothing on each call.
				foreach (var type in machine.MaterializationTypes)
					yield return (type, "last" + machine.Table(type));

				// A span is not one of the tables — nothing stores one, the tape reading an
				// extent off the record it stands on — so its register is named rather than
				// numbered, and stands only where the grammar has an extent to put in it.
				if (machine._rules.Any(machine.IsExtent))
					yield return ("SourceSpan", "lastSpan");

				// How deep the §7.8 marks stand. A field for the same reason the registers
				// are: it is written at every mark, and a mark is written wherever the
				// grammar puts one — which in a language with `checked(...)` is a hot path.
				if (Marks)
					yield return ("int", "marked");

				// How many calls whose value nobody asks for the reading is inside. Nothing is
				// built while this is above zero (AroundCall). A field for the reason the
				// marks are, and carried where a reading deepens as the registers are. An entry
				// that reads a refused input again for its message begins with it raised
				// (Failure.Unasked, Machine.ReplaysUnasked): that reading hands out no value.
				if (Unbuilding)
					yield return ("int", "unbuilt");

				// How many earlier alternatives of the flagged choices each kept rule answers the reading
				// is inside: a success is stored for a later alternative only while one is (Machine.Memo.cs,
				// KeepsPending).
				if (machine.KeepsPending)
					foreach (var rule in machine.KeptRules)
						yield return ("int", Machine.PendingOf(machine.KeptCell(rule)));

				// The exceptions constructions threw, held in the order they were raised until the
				// reading each was raised in stands or is given up (the class remarks): how many
				// stand, and the journal itself, made on the first throw and never in a reading
				// nothing throws in. Fields for the reason the registers are: every mark copies
				// the count, and every construction may add to it.
				if (Holds)
				{
					yield return ("int", "faults");
					yield return ("global::System.Collections.Generic.List<global::System.Exception>?", "held");
				}

				// How many calls whose value something asks for while reading the reading is inside
				// (Asks): once an exception is held, only a construction under one of them runs (Held).
				if (Asks)
					yield return ("int", "asking");

				// What a loop that reads the attempt that stood once more puts back afterwards:
				// the failure as it was before, and how many ties it held (Stood_DotGram). One
				// of each: a replay follows the ways an attempt decided and fails nowhere, so
				// no loop inside it defers, and a loop around a deferring one is building still. A
				// reader that says its refusals by the rule writes no ties, and keeps no count of them.
				if (machine.Replays)
				{
					yield return (CSharpEmitter.FailureType, "replayed");

					if (!machine.SaysByRule)
						yield return ("int", "replayedMore");
				}

				// Where a recovered element is, counted on from the one before (Located_DotGram): the
				// bad elements are stepped over in the order they are read, as the tape's walk visits
				// them. Over buffered input the buffer counts, and nothing is kept here.
				if (!machine.BufferedInput && machine._recoveryReads.Values.Any(static read =>
					read.Plan.Recovery.Locates || read.Plan.Recovery.Words))
					yield return ("Located_DotGram", "located");
			}
		}

		/// <summary>
		/// Whether some rule of this machine is read where its value is not asked for, so that
		/// the reader has to know whether it is building (<see cref="Demand"/>).
		/// </summary>
		/// <remarks>
		/// The tape builds nothing while it reads, and afterwards only what the answer is made
		/// of and what a guard named. Building as it reads, this carrier has to leave out the
		/// same things, or it runs a construction the tape never would: the expression
		/// language reads an untyped lambda's body only to find its end, and a construction
		/// in that body, run before the lambda's parameters have types, throws.
		/// </remarks>
		internal bool Unbuilding => _unbuilding ??= machine._rules.Any(machine.Demands.ReadUnbuilt);

		bool? _unbuilding;

		/// <summary>
		/// Whether the grammar says its constructions may throw (<see cref="Machine.ConstructionsMayThrow"/>)
		/// and some rule of this machine builds a value, so that a construction can run and throw:
		/// what the reader holds a thrown exception for (the class remarks).
		/// </summary>
		/// <remarks>
		/// A grammar that does not say so, and a machine that builds nothing — no rule valued, or
		/// every valued rule an extent, whose value is two positions — carry no fault field, no
		/// copy at the marks and no <c>try</c>, and their output is what it was. The hold costs
		/// every construction a handler and every mark a copy whether anything throws or not,
		/// which is why a grammar asks for it rather than every grammar paying for it. The option is
		/// read each time rather than remembered with the rest: it is set on a machine after the
		/// machine is made (CSharpEmitter), and an answer asked before that would stand.
		/// </remarks>
		internal bool Holds => machine.ConstructionsMayThrow &&
			(_builds ??= machine._rules.Any(rule => machine.Valued(rule) && !machine.IsExtent(rule)));

		bool? _builds;

		/// <summary>
		/// Whether the reader holds what a construction throws (<see cref="Holds"/>) and some call of
		/// this machine reads a value something asks for while reading — a guard, a <c>switch</c>, the
		/// text of a <c>with state</c> (<see cref="Demand.Kind.Always"/>) — so that it has to know
		/// whether it is inside one: the count <c>asking</c>, raised around such a call
		/// (<see cref="AroundCall"/>) and read where a construction is skipped (<see cref="Held"/>).
		/// </summary>
		/// <remarks>
		/// Where no call is such, nothing a construction builds is asked for before the answer is,
		/// and the reader keeps no count: once an exception is held, no construction runs.
		/// </remarks>
		internal bool Asks => Holds && (_asks ??= machine._rules.Any(rule =>
			machine._graph.Bodies.TryGetValue(rule, out var body) &&
			NodeWalk.Descendants(body).Any(node => node is Node.Call call && machine.Demands.Of(call) == Demand.Kind.Always)));

		bool? _asks;

		/// <summary>
		/// Whether the construction just written moved the fold's value so far inside its own
		/// statement, so that <see cref="Accumulated"/> has nothing left to say for it.
		/// </summary>
		bool _folded;

		const string NoInlining = "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]";

		/// <summary>
		/// What was kept of the demand report, forgotten: the readers were settled, and the report
		/// is asked again with the rules that give back (<see cref="Machine.Demands"/>).
		/// </summary>
		internal void Resettled()
		{
			_unbuilding = null;
			_asks       = null;
		}

		/// <summary>
		/// The methods a loop that defers building on a give-back calls off its hot path
		/// (<see cref="Machine.DefersOnGiveBack"/>): where a loop stands is a local <c>u</c> of
		/// the loop — 0 building, as every loop begins; 1 building still, one way given back; 2
		/// reading unbuilt, the count raised by this loop; 3 reading the attempt that stood once
		/// more — and these move it. Not inlined, so that what a loop writes beside its attempt is
		/// one compare of the local and these calls: the paths they stand on are the rare ones.
		/// </summary>
		/// <remarks>
		/// The replay records as any reading does: a reading that records opens a way at a shut
		/// door where a quiet one breaks (<c>if (!open &amp;&amp; failure.Quiet)</c>), so only a
		/// reading of the same kind as the attempt it replays takes the recorded ways in the same
		/// places. What it records it had already recorded as the attempt that stood, so the
		/// failure is kept before the replay and put back after it, and the ties the replay added
		/// are dropped: the message is the attempt's own, said once.
		/// </remarks>
		/// <param name="file">Where the methods are written.</param>
		/// <param name="byRule">Whether the reader says its refusals by the rule: it writes no ties to drop.</param>
		static void ReplayMethods(Writer file, bool byRule)
		{
			file.Line("/// <summary>An attempt stood after this loop gave a way back twice: read unbuilt, it is read once more to be built (3), with the failure kept to be put back; or the reading that built it stood, and the failure is put back (0).</summary>");
			file.Line(NoInlining);

			using (file.Block("int Stood_DotGram(int u, int s)"))
			{
				using (file.Block("if (u == 2)"))
				{
					file.Line("replayed     = failure;");

					if (!byRule)
						file.Line("replayedMore = failure.ExpectedMore == null ? 0 : failure.ExpectedMore.Count;");

					file.Line("unbuilt      = 0;");
					file.Line("ways.Cursor  = s;");
					file.Line();
					file.Line("return 3;");
				}

				file.Line();
				file.Line("Replayed_DotGram();");
				file.Line();
				file.Line("return 0;");
			}

			file.Line();
			file.Line("/// <summary>What a reading made once more recorded, taken back: it recorded what the attempt it read again had recorded already.</summary>");
			file.Line(NoInlining);

			using (file.Block("void Replayed_DotGram()"))
			{
				if (byRule)
					file.Line("failure = replayed;");
				else
				{
					file.Line("var more = failure.ExpectedMore;");
					file.Line();
					file.Line("failure = replayed;");
					file.Line();
					file.Line("if (more != null && more.Count > replayedMore)");
					file.Then("Untied_DotGram(more, replayedMore);");
				}
			}

			file.Line();
			file.Line("/// <summary>A way given back: the first is read building still, the second raises the count, where the reading was building.</summary>");
			file.Line(NoInlining);

			using (file.Block("int Retried_DotGram(int u)"))
			{
				using (file.Block("if (u == 1)"))
				{
					file.Line("unbuilt = 1;");
					file.Line();
					file.Line("return 2;");
				}

				file.Line();
				file.Line("return u == 0 && unbuilt == 0 ? 1 : u;");
			}

			file.Line();
			file.Line("/// <summary>A loop that ends without an answer puts back what it raised: the count, or the failure a replay was to put back.</summary>");
			file.Line(NoInlining);

			using (file.Block("void Undeferred_DotGram(int u)"))
			{
				file.Line("if (u == 2)");
				file.Then("unbuilt = 0;");
				file.Line("else if (u == 3)");
				file.Then("Replayed_DotGram();");
			}

			file.Line();
		}

		/// <summary>
		/// The two ends of a held exception, off the hot path: a construction threw and the
		/// reading goes on with its register left default (<see cref="Held"/>); the held exception
		/// is thrown where the tape would have built the value it came from — at acceptance
		/// (<see cref="BuildRoot"/>) and before a guard that asks for a value it was raised under
		/// (<see cref="GuardAsks"/>).
		/// </summary>
		/// <remarks>
		/// Every exception is kept, in the order raised, because which one the tape would throw
		/// depends on what is asked: at acceptance the first of all, and at a guard the first
		/// under the value the guard names — which may be the second raised, the first having
		/// been raised under a value the guard does not name and the tape would not build yet.
		/// A mark is the count; putting a reading back cuts the journal to it, so an exception
		/// from a reading given up is gone with it. Rethrown through <c>ExceptionDispatchInfo</c>:
		/// the same object, its own trace kept and the rethrow appended, so the type and the
		/// message are what the tape would have thrown.
		/// </remarks>
		static void HoldMethods(Writer file)
		{
			file.Line("/// <summary>A construction threw: the exception is held, after those held already, and the reading goes on.</summary>");
			file.Line(NoInlining);

			using (file.Block("void Faulted_DotGram(global::System.Exception thrown)"))
			{
				file.Line("(held ??= new global::System.Collections.Generic.List<global::System.Exception>()).Add(thrown);");
				file.Line("faults = held.Count;");
			}

			file.Line();
			file.Line("/// <summary>A reading given up: the exceptions held since its mark go with it.</summary>");
			file.Line(NoInlining);

			using (file.Block("void Unheld_DotGram(int mark)"))
			{
				file.Line("held!.RemoveRange(mark, held.Count - mark);");
				file.Line("faults = mark;");
			}

			file.Line();
			file.Line("/// <summary>A held exception, thrown where the deferred carrier would have built the value it came from.</summary>");
			file.Line(NoInlining);

			using (file.Block("internal void Thrown_DotGram(int at)"))
				file.Line("global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(held![at]).Throw();");

			file.Line();
		}

		/// <summary>
		/// A call nobody asks the value of is read with the count raised; one a guard or a
		/// <c>with state</c> asks for is read with it at zero, where the rule it stands in
		/// can be read unbuilt — and, where the reader holds what a construction throws, with
		/// <c>asking</c> raised besides (<see cref="Asks"/>, <see cref="Held"/>).
		/// </summary>
		/// <remarks>
		/// None needs a <c>finally</c>, for the reasons the lookahead count does not
		/// (<c>LookingField</c>): a throw ends the parse, and the count lives in that parse's
		/// reader.
		/// </remarks>
		public override (string Before, string After)? AroundCall(RuleSymbol owner, Node.Call call, string local)
		{
			var unbuilt = Unbuilt(owner, call, local);

			if (!Asks || machine.Demands.Of(call) != Demand.Kind.Always)
				return unbuilt;

			return unbuilt is var (before, after)
				? ("asking++; " + before, after + " asking--;")
				: ("asking++;", "asking--;");
		}

		(string Before, string After)? Unbuilt(RuleSymbol owner, Node.Call call, string local)
		{
			if (!Unbuilding)
				return null;

			var demands = machine.Demands;
			var kind    = demands.Of(call);

			if (kind == Demand.Kind.Never)
				return ("unbuilt++;", "unbuilt--;");

			// Held as the text the call stood on, which is cut where it is read: nothing reads what the call builds.
			if (machine.HeldAsText(call))
				return ("unbuilt++;", "unbuilt--;");

			if (!demands.ReadUnbuilt(owner))
				return null;

			if (BuildsAsked(call))
				return ($"var {local}u = unbuilt; unbuilt = 0;", $"unbuilt = {local}u;");

			return null;
		}

		/// <summary>
		/// Whether what <paramref name="call"/> reads is built whatever the count says, the count put to
		/// zero around it (<see cref="Unbuilt"/>): a call something asks the value of while reading.
		/// </summary>
		/// <remarks>
		/// A call the report does not know is built as it always was: asking again for what is under
		/// it is what every reading did before demand was asked at all. Not where the rule called
		/// builds nothing and reaches nothing that does: there is nothing under it to ask for, and
		/// the count is read by nothing it runs.
		/// </remarks>
		internal bool BuildsAsked(Node.Call call)
		{
			var demands = machine.Demands;

			return demands.Of(call) == Demand.Kind.Always || !demands.Knows(call) && demands.Builds(call.Rule);
		}

		/// <remarks>
		/// The marks of the stacks the rule gathers on, so that a part collects from where the
		/// rule began and not from where the part did.
		/// </remarks>
		public override string GatherHanding(RuleSymbol owner, bool declared, bool inBody)
		{
			var text = new StringBuilder();

			foreach (var stack in GatheredStacks(owner))
				text.Append(declared ? $", int refs_{stack}" : inBody ? $", rb_{stack}" : $", refs_{stack}");

			return text.ToString();
		}

		/// <remarks>
		/// Nothing is written down that an abandoned reading could leave behind — except how
		/// deep the marks stand, which is a stack the reader pushes on and a failed attempt
		/// left standing, and the exception a construction threw, which a failed attempt may
		/// have raised. Taken and put back wherever the tape takes and puts back its log, which
		/// is every place a reading may be abandoned: an exception held since the mark is one
		/// from the reading given up, and goes with it.
		/// </remarks>
		public override IEnumerable<string> MarkRecords(string name)
		{
			if (Marks)
				yield return $"var {name} = marked;";

			if (Holds)
				yield return $"var {name}f = faults;";
		}

		/// <remarks>Only what <see cref="MarkRecords"/> declared: without marks and nothing to hold, a part is handed none.</remarks>
		public override IReadOnlyList<(string Type, string Name)> RecordMarks(string name)
		{
			var marks = new List<(string Type, string Name)>();

			if (Marks)
				marks.Add(("int", name));

			if (Holds)
				marks.Add(("int", name + "f"));

			return marks;
		}

		/// <remarks>
		/// The exception held when the rule began is read by <see cref="GuardAsks"/> alone, so it is
		/// taken only where a guard of the rule names a built value: taken for every guarded rule it
		/// was a local nothing read, and in a rule read in parts a parameter nothing read.
		/// </remarks>
		public override IEnumerable<string> GuardMarkRecords(string name, bool asksValues)
		{
			if (Marks)
				yield return $"var {name} = marked;";

			if (Holds && asksValues)
				yield return $"var {name}f = faults;";
		}

		public override IReadOnlyList<(string Type, string Name)> GuardMarks(string name, bool asksValues)
		{
			var marks = new List<(string Type, string Name)>();

			if (Marks)
				marks.Add(("int", name));

			if (Holds && asksValues)
				marks.Add(("int", name + "f"));

			return marks;
		}

		/// <remarks>
		/// The count of held exceptions where the method began, which a construction compares with
		/// before it runs (<see cref="Held"/>).
		/// </remarks>
		public override IEnumerable<string> EntryFaults(string name)
		{
			if (Holds)
				yield return $"var {name}f = faults;";
		}

		/// <remarks>A failed turn has pushed onto the stacks; the mark is where they stood.</remarks>
		public override IEnumerable<string> MarkGathered(RuleSymbol? owner, string name)
		{
			if (owner is null)
				yield break;

			foreach (var stack in GatheredStacks(owner))
				yield return $"var {name}_{stack} = values.Count{stack};";
		}

		public override IEnumerable<string> UnwindRecords(string name)
		{
			if (Marks)
				yield return $"marked = {name};";

			// One compare on the way back where nothing threw, which is nearly every way back.
			if (Holds)
				yield return $"if (faults != {name}f) Unheld_DotGram({name}f);";
		}

		/// <remarks>
		/// The tape builds what a guard names, and a construction under it that throws, throws
		/// there. Here the value is built already and what building it threw is held, so it is
		/// thrown before the guard is asked: for a value one local holds, the first exception
		/// raised while it was read, whose place in the journal the flag beside the local keeps
		/// (written where the value was captured) — the value the guard names first, first, as
		/// the tape builds them; for the fold's value so far or a sequence, which no one local
		/// holds, the first exception held since the rule began, which is one under a value of
		/// this rule's reading so far, every failed alternative and turn having put back what it
		/// raised — wider than the tape by the values the guard does not name, never narrower.
		/// A flag past the count names an exception a reading given up took with it.
		/// </remarks>
		public override string GuardAsks(string mark, IReadOnlyList<string> flags, bool wider)
		{
			if (!Holds)
				return "";

			var asked = new List<string>();

			foreach (var flag in flags)
				asked.Add($"if ({flag} >= 0 && {flag} < faults) Thrown_DotGram({flag});");

			if (wider)
				asked.Add($"if (faults > {mark}f) Thrown_DotGram({mark}f);");

			return $"if (faults != 0) {{ {string.Join(" ", asked)} }}";
		}

		/// <summary>
		/// Whether this parser carries §7.8 marks: whether a state type is declared at all.
		/// </summary>
		/// <remarks>
		/// The declaration and not <see cref="Machine.UsesMarks"/>, which counts the sites
		/// the reader has written so far and therefore answers differently before and after
		/// the mark it is about to write. A grammar that declares a state and places none
		/// keeps an integer nothing moves, which is what an empty span costs.
		/// </remarks>
		bool Marks => machine._graph.State is not null;

		public override IEnumerable<string> UnwindGathered(RuleSymbol? owner, string name)
		{
			if (owner is null)
				yield break;

			foreach (var stack in GatheredStacks(owner))
				yield return $"values.Count{stack} = {name}_{stack};";
		}

		/// <remarks>
		/// A record takes everything pushed onto its stacks since its rule began, so a rule that
		/// pushed some of its turns and then failed has to leave the stacks as it found them: its
		/// caller may read on by another alternative, and the next rule to collect on the same
		/// stack — around the caller, or the failed rule itself, entered again — would take what
		/// the failed one left. T-SQL read <c>CHOOSE (2, 'a', 'b', '</c> that way: the arguments
		/// of the abandoned call, once <c>CHOOSE</c> had been read again as a column name, were
		/// taken for the <c>AT TIME ZONE</c> tail of the expression around it.
		/// </remarks>
		public override IEnumerable<string> GiveBackGathered(RuleSymbol owner, string name)
		{
			return UnwindGathered(owner, name);
		}

		public override bool CallsGiveBackGathered => true;

		/// <remarks>
		/// A default is what says a local was never written, and for a value type the default
		/// is also a value: an <c>int</c> left out and an <c>int</c> read as nought would be one
		/// answer. So a member that may be left out is kept in a local that can say nothing.
		/// </remarks>
		public override string DeclareRecordLocal(int slot, RuleSymbol rule, bool optional)
		{
			return optional
				? $"{Local(rule, optional)} r{slot} = default;"
				: $"{Local(rule, optional)} r{slot} = default!;";
		}

		/// <summary>What a record local of a rule is declared as: its type, or one that can be nothing.</summary>
		string Local(RuleSymbol rule, bool optional)
		{
			var type = machine._results.ValueOf(rule);

			return optional ? machine._results.Optional(type) : type;
		}

		public override string DeclareAccumulator(RuleSymbol rule)
		{
			return $"{machine._results.ValueOf(rule)} fold = default!;";
		}

		public override IEnumerable<string> DeclareGathered(int slot, string elementType)
		{
			return [];
		}

		public override string RecordLocalType(RuleSymbol rule, bool optional = false)
		{
			return Local(rule, optional) + " ";
		}

		public override string ResetRecordLocal(int slot, bool optional)
		{
			return optional ? $"r{slot} = default;" : $"r{slot} = default!;";
		}

		public override string Absent(RuleSymbol rule, string local)
		{
			return $"ImmediateValues_DotGram.IsDefault({local})";
		}

		public override string FirstRecord(IReadOnlyList<int> slots, RuleSymbol rule)
		{
			if (slots.Count == 1)
				return $"r{slots[0]}";

			var chain = $"default({machine._results.ValueOf(rule)})!";

			for (var i = slots.Count - 1; i >= 0; i--)
				chain = $"!ImmediateValues_DotGram.IsDefault(r{slots[i]}) ? r{slots[i]} : {chain}";

			return $"({chain})";
		}

		public override string Begin(RuleSymbol rule, int factory, string? start, string? end)
		{
			_rule    = rule;
			_factory = factory;
			_start   = start;
			_end     = end;

			_puts.     Clear();
			_drops.    Clear();
			_collected.Clear();

			_accumulated = false;
			_folded      = false;

			return "";
		}

		public override string PutAccumulator()
		{
			_accumulated = true;

			return "";
		}

		/// <remarks>
		/// The value so far is in hand, but the register is not sure to hold it: the loop stops
		/// at a step it gave back, and that step may have read a value of the rule's own type
		/// first — <c>l: F &amp; ',' &amp; r: V &amp; '.'</c> read <c>V</c> and found no dot —
		/// which left the register holding what nothing stands on. So the rule writes its value
		/// once more where the turns stop, and is last again, as <see cref="ReaderRegisters"/>
		/// requires.
		/// </remarks>
		public override string Folded(RuleSymbol owner)
		{
			return Builds(owner) ? $"{Last(owner)} = fold;" : "";
		}

		/// <remarks>
		/// A fold that builds nothing — a left-recursive rule with no type and no construction,
		/// <c>Expr = Expr &amp; '&gt;' &amp; Prim | Prim</c> — has no value to carry from turn to
		/// turn, and no register: the registers are this machine's value types, and a rule that
		/// builds nothing has none among them. The tape records its turns all the same, and
		/// nothing reads them.
		/// </remarks>
		public override IEnumerable<(string Type, string Name)> FoldState(RuleSymbol owner)
		{
			return Builds(owner) ? base.FoldState(owner) : [];
		}

		public override string Accumulated(RuleSymbol owner)
		{
			// Moved inside the construction's own statement already (Held).
			if (_folded)
			{
				_folded = false;

				return "";
			}

			return Builds(owner) ? base.Accumulated(owner) : "";
		}

		/// <summary>Whether a rule has a value this machine builds.</summary>
		bool Builds(RuleSymbol owner)
		{
			return machine._results.QualifiedOf(owner) is not null;
		}

		/// <remarks>
		/// <para>
		/// Where a guard of the rule cut the member already, what it cut is the value when it
		/// stands on the same positions: the same text, cut once. Compared where it is taken,
		/// so a capture written again after the guard — another turn, another alternative —
		/// is cut on its own.
		/// </para>
		/// <para>
		/// That second cut is made by <see cref="RecutMethod"/>, out of line. Written in place it
		/// is a second span of the input turned into a string in the method that reads, and
		/// the JIT then keeps the span the guard's own cut makes in memory rather than in
		/// registers: a store and a load on every guarded capture, for a cut that almost never
		/// runs. Measured on a single number read whole, it was the whole of what a guard
		/// naming its capture cost (about 3 ns of 30), and nothing with the cut moved out.
		/// </para>
		/// </remarks>
		public override string PutText(DirectMember member, string from, string to, string? cached = null)
		{
			// A type the grammar generates holds the text as a string.
			using var own = machine.OwnText(_factory < 0);

			var missing = machine.BorrowedCaptures ? machine.EmptyCapture : member.Member.IsOptional ? "null" : "string.Empty";
			var cut     = $"({from} < 0 ? {missing} : {machine.Cut(member.Member, from, $"{to} - {from}")})";

			if (cached is null)
			{
				_puts.Add((member, cut));

				return "";
			}

			// Over kinds the cut is a call already, and a borrowed capture is no string to make.
			var again = machine.OverKinds || machine.BorrowedCaptures
				? cut
				: $"({from} < 0 ? {missing} : {Recut}({from}, {to}))";

			Recuts |= again != cut;

			_puts.Add((member, $"({cached}From == {from} && {cached}To == {to} ? {cached} : {again})"));

			return "";
		}

		/// <summary>The reader's method that cuts a guarded text again (<see cref="PutText"/>).</summary>
		internal const string Recut = "Recut_DotGram";

		/// <summary>
		/// Whether a construction of the reader being written calls <see cref="Recut"/>: set where the
		/// call is written, cleared where a reader begins. Not a search of the text, which also holds
		/// the grammar's own literals and C#: a literal that spells the name is no call, and the
		/// method written for it — a string cut over an input it does not fit — did not compile.
		/// </summary>
		internal bool Recuts { get; set; }

		/// <summary>
		/// <see cref="Recut"/> itself, written into a reader whose methods name it: kept from
		/// being inlined, which is the whole of what it is for.
		/// </summary>
		internal string RecutMethod
		{
			get
			{
				var file = new Writer(0);

				file.Line("/// <summary>A text a guard cut, cut again where its capture moved after the guard: out of line, so that the method that reads keeps its span in registers.</summary>");
				file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");

				using (file.Block($"string {Recut}(int from, int to)"))
					file.Line($"return {machine.Cut("from", "to - from")};");

				file.Line();

				return file.ToString();
			}
		}

		public override string PutRecord(DirectMember member, string record)
		{
			_puts.Add((member, record));

			return "";
		}

		/// <summary>
		/// What the rule pushed since it began, taken off its type's stack as one array — the
		/// text joined where the member is pieces of it.
		/// </summary>
		/// <remarks>
		/// A guard written straight before the record that names the member was handed the run as
		/// an array already (<see cref="Gathered"/>), and nothing was pushed between the two: the
		/// record takes that array rather than the stack copied a second time. Every rule that
		/// checks what it gathered before building from it is written so, and a list of a
		/// thousand was a thousand references copied twice and an array made twice; a list of
		/// none, the commonest, was a call the less. What the guard was handed and what the
		/// construction is are then one array, as a text both name is one string.
		/// </remarks>
		public override string Collect(DirectMember member, string from, bool pairs, (string Local, string Of)? handed = null)
		{
			using var own = machine.OwnText(_factory < 0);

			var joins = pairs && machine.JoinsText;
			var stack = pairs ? Gathering("Spans") : StackOf(machine._results.ValueOf(member.Member.Rule));
			var taken = $"values.Take{stack}({from}_{stack})";

			if (!pairs && handed is var (local, of) && of == stack)
			{
				HandedRequirements.Add(stack);

				taken = $"values.Taken{stack}({from}_{stack}, {local})";
			}

			machine.JoinedText |= joins;

			_puts.Add((member, pairs ? $"{(joins ? "JoinedText_DotGram" : "Joined_DotGram")}({taken}, {(member.Member.IsOptional ? "true" : "false")})" : taken));
			_drops.Add($"values.Count{stack} = {from}_{stack};");

			if (!pairs)
				_collected.Add((member, stack, from));

			return "";
		}

		/// <summary>
		/// The construction, called now, its result in the register of the rule's type — where
		/// the reading is building; a rule some reading of which is not asks first.
		/// </summary>
		public override string End(string gatheredFrom)
		{
			var rule    = _rule ?? throw new InvalidOperationException("A record ended that never began.");
			var unbuilt = Unbuilding && machine.Demands.ReadUnbuilt(rule);
			var built   = Held(Built(rule), rule, folding: !unbuilt, gatheredFrom);

			if (!unbuilt || built.Length == 0)
				return built;

			return _drops.Count == 0
				? "if (unbuilt == 0) " + built
				: "if (unbuilt == 0) " + built + " else { " + string.Join(" ", _drops) + " }";
		}

		/// <summary>
		/// A construction's statement with its exception held: the assignment inside a
		/// <c>try</c>, and on a throw the register left default and the exception kept
		/// (<see cref="HoldMethods"/>). An extent is two positions and throws nothing.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Where an exception has been held since the method began, the construction does not run
		/// and the register is left default as on a throw. Such an exception was raised building a
		/// value this reading stands on: if the reading stands, the parse throws it, and the tape,
		/// which builds what a construction is handed before the construction, would have thrown
		/// it before this one ran; if it does not stand, what this one built goes with it. Running
		/// it over a default would only let it act on what it was not given — record a place in
		/// <c>context</c>, say, where the tape's reading records none.
		/// </para>
		/// <para>
		/// Nor does it run where any exception is held and nothing asks for the value while reading:
		/// outside every call a guard, a <c>switch</c> or a <c>with state</c> names (<see cref="Asks"/>).
		/// A held exception stands until the reading it was raised in is given up, and that takes
		/// with it everything read since — this value too, the memo of successes being off where the
		/// reader holds (Machine.Memo.cs). So either the reading stands, the parse throws the first
		/// exception held at acceptance and the value is never handed out, or it is given up and the
		/// value goes with it; the tape would not have built it while reading either way. Without
		/// this, a refused input of many elements that each throw caught one exception an element;
		/// with it, one. Under a call something asks for, the construction runs whatever is held —
		/// what it builds is asked before the answer is, and what it throws is thrown there
		/// (<see cref="GuardAsks"/>), as the tape builds and throws it for the guard — except over an
		/// exception held since its own method began, as above. The count is raised by the call and
		/// stays raised through everything under it, which is what the asked value is made of.
		/// </para>
		/// </remarks>
		/// <param name="mark">The name <see cref="EntryFaults"/> took the count under, where the method began.</param>
		/// <param name="folding">
		/// Whether a folding rule's value so far may move inside the statement, so that the turn
		/// stays the one assignment it was (<see cref="Accumulated"/> then says nothing). Not
		/// where the statement is wrapped for a reading that may be unbuilt: there the value so
		/// far moves after it, as it did, whether the construction ran or not.
		/// </param>
		string Held(string built, RuleSymbol rule, bool folding, string mark)
		{
			if (!Holds || built.Length == 0 || machine.IsExtent(rule))
				return built;

			var into = Register(machine._results.QualifiedOf(rule)!);
			var fold = folding && Builds(rule) && machine._graph.Folds.ContainsKey(rule) ? "fold = " : "";

			_folded = fold.Length > 0;

			var skipped = Asks ? $"faults != 0 && (asking == 0 || faults > {mark}f)" : "faults != 0";

			return $"{{ if ({skipped}) {{ {fold}{into} = default!; }} else {{ try {{ {fold}{built} }} catch (global::System.Exception thrown) {{ {fold}{into} = default!; Faulted_DotGram(thrown); }} }} }}";
		}

		string Built(RuleSymbol rule)
		{
			var type = machine._results.QualifiedOf(rule)!;
			var into = Register(type);

			// A terminal that builds, over kinds: the lexer measured it, and the character
			// machine of its own builds it from the text — now rather than in the walk.
			if (machine._settings.Reread is not null && machine._settings.Reread.Contains(rule))
			{
				if (_start is null)
					throw new InvalidOperationException($"'{rule.Name}' builds from its text and its reader keeps no positions.");

				return $"{into} = {CSharpEmitter.Named("Value", CSharpEmitter.IdentifierOf(rule))}({machine.TokenOf(_start)});";
			}

			// The span an alternative stands on, where the record would have carried one —
			// asked for only by a factory that wants it, since asking has the file emit the
			// helper that makes one.
			var (start, end) = (_start, _end);

			string Text()
			{
				return start is null ? "string.Empty" : machine.Cut(start, $"{end} - {start}");
			}

			string Span()
			{
				return start is null ? "default" : machine.Span(start, $"{end} - {start}");
			}

			// An extent is where it matched and nothing else — no members to pass and no
			// factory to call. The tape reads it off the record the rule stands on; here the
			// two positions are the reader's own locals and the span is made from them.
			if (machine.IsExtent(rule))
				return $"{into} = {Span()};";

			if (_factory < 0)
			{
				// No `=>`: the value is the members, in the order the rule lists them.
				var members = machine.DirectMembers(rule, _factory);
				var passed  = members.Select(member => Value(member) + (member.Member.IsOptional ? "" : "!"));

				return $"{into} = new {type}({string.Join(", ", passed)});";
			}

			var made        = machine._factories[rule][_factory];
			var accumulated = _accumulated;
			var arguments   = machine.DirectArguments(
				rule, made, machine.DirectMembers(rule, _factory), Text, Span,
				() => accumulated ? "fold" : "default!", Value);

			// A list written `X & (sep & X)*` with no `=>`: the first element and the rest the
			// rule pushed, taken off the stack together (TakesListTogether).
			if (machine.TakesListTogether(rule, _factory))
			{
				var members = machine.DirectMembers(rule, _factory);
				var taken   = _collected.Find(one => one.Member.Index == members[1].Index);

				if (taken.Stack is null)
					throw new InvalidOperationException($"The elements of '{rule.Name}' were never taken off a stack.");

				ListedRequirements.Add(taken.Stack);

				return $"{into} = values.TakeAfter{taken.Stack}({Value(members[0])}!, {taken.From}_{taken.Stack});";
			}

			var call = $"{made.Method}({string.Join(", ", arguments)})";

			return $"{into} = {(start is null ? call : machine.Offered(made, call, start, $"{end} - {start}"))};";

			string Value(DirectMember member)
			{
				foreach (var (put, value) in _puts)
					if (ReferenceEquals(put, member) || put.Index == member.Index)
						return value;

				throw new InvalidOperationException($"Member '{member.Member.Name}' of '{rule.Name}' was never put.");
			}
		}

		public override string Last(RuleSymbol rule)
		{
			return Register(machine._results.ValueOf(rule));
		}

		string Register(string valueType)
		{
			return valueType == "SourceSpan" ? "lastSpan" : $"last{machine.Table(valueType)}";
		}

		public override string PushText(int slot, string from, string to)
		{
			return $"values.Push{Gathering("Spans")}(((long)({from}) << 32) | (uint)({to}));";
		}

		/// <remarks>
		/// §10's join, written once for the reader and called where a run of text is collected.
		/// The tape's walk joins the same way (Machine.Direct.Values.cs): pieces that tile are
		/// one cut from the first start to the last end, and over kinds that cut is the answer
		/// and not a shortcut, because what stands between two adjacent tokens is part of the
		/// value the same reading over characters gives. Pieces that do not tile are cut one
		/// by one.
		/// </remarks>
		public override string ReaderMethods
		{
			get
			{
				var file = new Writer(0);

				if (machine.Replays)
					ReplayMethods(file, machine.SaysByRule);

				if (Holds)
					HoldMethods(file);

				if (machine._directRules is not { } rules ||
					!rules.Any(rule => machine.DirectMembers(rule).Exists(static one => one.Shape == MemberShape.Pieces)))
				{
					return file.ToString();
				}

				file.Line("/// <summary>A run of text gathered across turns, joined: one cut where its pieces tile, each piece on its own where they do not.</summary>");

				using (file.Block($"{(machine.BorrowedCaptures ? machine.CaptureSpanType : "string")} Joined_DotGram(long[] pieces, bool optional)"))
				{
					file.Line("if (pieces.Length == 0)");
					file.Then(machine.BorrowedCaptures ? "return default;" : "return optional ? null! : string.Empty;");
					file.Line();
					file.Line("var first  = (int)(pieces[0] >> 32);");
					file.Line("var last   = (int)pieces[pieces.Length - 1];");
					file.Line("var length = 0;");
					file.Line();
					file.Line("foreach (var piece in pieces)");
					file.Then("length += (int)piece - (int)(piece >> 32);");
					file.Line();
					file.Line("if (last - first == length)");
					file.Then($"return {machine.Cut("first", "length")};");
					file.Line();
					file.Line(machine.BorrowedCaptures ? $"var built = new {machine.CaptureElement}[length]; int filled = 0;" : "var built = new global::System.Text.StringBuilder();");
					file.Line();

					using (file.Block("foreach (var piece in pieces)"))
					{
						file.Line("var from = (int)(piece >> 32);");
						file.Line();
						file.Line(machine.BorrowedCaptures ? $"text.Slice(from, (int)piece - from).CopyTo(new global::System.Span<{machine.CaptureElement}>(built, filled, (int)piece - from)); filled += (int)piece - from;" : $"built.Append({machine.Cut("from", "(int)piece - from")});");
					}

					file.Line();
					file.Line(machine.BorrowedCaptures ? "return built;" : "return built.ToString();");
				}

				file.Line();

				// What a type the grammar generates holds of the run, where captures are spans: the string it makes.
				if (machine.JoinedText)
				{
					file.Line("/// <summary>The same run joined as a string, for a type the grammar generates.</summary>");

					using (file.Block("string JoinedText_DotGram(long[] pieces, bool optional)"))
					{
						file.Line("if (pieces.Length == 0)");
						file.Then("return optional ? null! : string.Empty;");
						file.Line();
						file.Line("return Joined_DotGram(pieces, optional).ToString();");
					}

					file.Line();
				}

				return file.ToString();
			}
		}

		public override string PushRecord(int slot, RuleSymbol rule)
		{
			return $"values.Push{StackOf(machine._results.ValueOf(rule))}({Last(rule)});";
		}

		/// <remarks>
		/// Built where it is stepped over, by the <c>recover</c> factory, from the four numbers the
		/// tape's record would hold, named as the walk names them (Machine.RecoverySupplied): past
		/// the turn it stands in, nothing takes it back (Commit, the turn's point).
		/// </remarks>
		public override IEnumerable<string> Recovered(RecoveryPlan plan, int slot, RuleSymbol element, bool positions, bool tagged)
		{
			if (plan.Recovery.Asks.Count > 0)
				yield return "var recovered = (Position: pos, Value: to, AtomicIndex: reach, RuleIndex: ordinal);";

			var arguments = string.Join(", ", plan.Recovery.Asks.Select(name =>
				machine.RecoverySupplied(name, plan, "located", "expecting", engine: false)));
			// The `recover` factory is the author's construction as any `=>` is, and what it
			// throws is held the same way (Held).
			var made      = $"{Last(element)} = {plan.Method}({arguments});";

			if (Holds)
				made = $"try {{ {made} }} catch (global::System.Exception thrown) {{ {Last(element)} = default!; Faulted_DotGram(thrown); }}";

			// A yield's step keeps its element as the item it hands out, gathering nothing.
			var built     = (WordsOnce(plan.Recovery, "expecting") is { } once ? once + " " : "") + (plan.Recovery.YieldStep
				? made
				: $"{made} {PushRecord(slot, element)}");

			yield return Unbuilding ? $"if (unbuilt == 0) {{ {built} }}" : built;
		}

		/// <remarks>
		/// A live stack rather than a pair of records on a log. The tape writes the mark down
		/// and the walk at the end replays it into a stack to know what stood over a value;
		/// here the value is built while the mark stands, so the stack is the answer as it is.
		/// </remarks>
		public override string Mark(int kind, int site)
		{
			if (kind != -1)
				return "marked--;";

			// Where the mark is placed is where the reading under it begins, which is the
			// reader's position now: a factory built under it is handed that (`parserMarks`).
			if (NamesMarks(machine._graph))
				return
					$"if (marked == values.MarkState.Length) {{ global::System.Array.Resize(ref values.MarkState, marked * 2); " +
					$"global::System.Array.Resize(ref values.MarkAt, marked * 2); }} " +
					$"values.MarkAt[marked] = {machine.At("p")}; " +
					$"values.MarkState[marked++] = {machine._marks[site]};";

			return
				$"if (marked == values.MarkState.Length) global::System.Array.Resize(ref values.MarkState, marked * 2); " +
				$"values.MarkState[marked++] = {machine._marks[site]};";
		}

		public override string Materialize(string record, string sinceMark)
		{
			return "";
		}

		public override string ValueOf(RuleSymbol rule, string record)
		{
			return record;
		}

		/// <remarks>
		/// Peeked rather than taken: the record written later collects the same items — and,
		/// written straight after, takes this very array (<see cref="Collect"/>). Not a run of
		/// text, which the record joins from where its pieces stood and not from their strings.
		/// </remarks>
		public override string? Gathered(Writer code, string from, IReadOnlyList<int> slots, string handed, string type, string build, bool text)
		{
			var stack = text ? Gathering("Text") : StackOf(type);

			code.Line($"var {handed} = values.Peek{stack}({from}_{stack});");

			return text ? null : stack;
		}

		public override IEnumerable<string> Rent(int entry)
		{
			if (NeedsStorage)
				yield return $"var values = ImmediateValues_DotGram.Rent({entry});";
		}

		public override IEnumerable<string> Return()
		{
			if (NeedsStorage)
				yield return "ImmediateValues_DotGram.Return(values);";
		}

		/// <remarks>
		/// Read off the reader, which is what the register is a field of. An exception held at
		/// this point is one from the reading that stands, and is thrown here, where the tape
		/// would have thrown it building the answer — from a <c>Try</c> publication as from any
		/// other (§7.5).
		/// </remarks>
		public override IEnumerable<string> BuildRoot(RuleSymbol rule, string type, bool extent)
		{
			if (Holds)
				yield return "if (reader.faults != 0) reader.Thrown_DotGram(0);";

			yield return $"value = reader.{Register(type)}{(machine.StoredType(type) == type ? "" : "!")};";
		}

		public override string RenderBuilder(IReadOnlyList<RuleSymbol> rules)
		{
			return "";
		}

		public override string RenderStore(IReadOnlyList<string> valueTypes, string? stateType)
		{
			return ImmediateValuesClass(
				valueTypes, SharedRequirements ?? GatheredRequirements, stateType, NamesMarks(machine._graph), machine.IsReferenceType,
				SharedListed ?? ListedRequirements, SharedHanded ?? HandedRequirements);
		}

		/// <remarks>
		/// Every reason, not the first: a machine refused for one rule was reported as refused for
		/// that rule alone, and lifting it showed the next one only on the next build.
		/// </remarks>
		public override string? Refuses()
		{
			var reasons = Refusals();

			return reasons.Count == 0 ? null : string.Join("; ", reasons.Select(static one => one.Why));
		}

		/// <summary>The same reasons one by one, each with the rule it names, or none where the reason names no rule.</summary>
		public List<(RuleSymbol? Rule, string Why)> Refusals()
		{
			var reasons = new List<(RuleSymbol? Rule, string Why)>();

			if (machine.RecoveryRefusal() is { } recovers)
				reasons.Add(recovers);

			// A sequence gathered from operands of several types in the order they were read
			// would take them off as many stacks as there are types, and the order between the
			// stacks is not kept. The tape keeps every record in order.
			foreach (var rule in machine._rules)
				if (machine._graph.Results[rule].Any(static member => member.Element is not null))
					reasons.Add((rule, $"'{rule.Name}' gathers values of several types into one sequence"));

			// An extent is carried: its value is the two positions the reader already has.
			// Collecting one is not, and for a reason worth saying rather than hiding — the
			// stack to collect on would be a stack of spans, and there is no table for one
			// because nothing else ever stores a span.
			foreach (var rule in machine._rules)
				if (machine.IsExtent(rule) && machine.Gathered(rule))
					reasons.Add((rule, $"'{rule.Name}' is an extent collected across turns"));

			// A member gathered across turns takes what its rule pushed onto the stack of its type
			// since the rule began, so two members of one rule on one stack would take each other's:
			// `a: X* & ';' & b: X*` handed `a` all four of `ab;cd` and `b` none. Kept apart on the
			// tape, whose references carry the slot they were pushed for.
			foreach (var rule in machine._rules)
				if (SharedStack(rule) is { } shared)
					reasons.Add((rule, $"'{rule.Name}' gathers two members onto one stack ({shared})"));

			return reasons;
		}

		/// <summary>The stack two gathered members of one factory would share, or null where none is shared.</summary>
		/// <remarks>
		/// Asked a factory at a time. Each factory's record collects its own members from where the
		/// rule began, and an alternative that fails gives back what it pushed before the next is
		/// read, so two members on one stack meet only where one factory takes both — in one
		/// alternative, or in alternatives grouped under one construction. Members of two
		/// alternatives with a factory each never see each other's turns, and asking across all of
		/// them refused seven rules of standard SQL that were read correctly.
		/// </remarks>
		string? SharedStack(RuleSymbol owner)
		{
			var factories = machine._factories.TryGetValue(owner, out var made) ? made.Count : 0;

			if (factories == 0)
				return SharedStack(owner, -1);

			for (var factory = 0; factory < factories; factory++)
				if (SharedStack(owner, factory) is { } shared)
					return shared;

			return null;
		}

		/// <remarks>What <see cref="GatheredStacks"/> answers, asked of one factory without requiring the stacks.</remarks>
		string? SharedStack(RuleSymbol owner, int factory)
		{
			var seen  = new HashSet<string>(StringComparer.Ordinal);
			var steps = machine.DirectStepSlots(owner);

			foreach (var member in machine.DirectMembers(owner, factory))
			{
				if (member.Shape != MemberShape.Pieces && member.Slots.All(steps.Contains))
					continue;

				var stack = member.Shape switch
				{
					MemberShape.Pieces  => "text",
					MemberShape.Records => machine._results.ValueOf(member.Member.Rule),
					_                   => null,
				};

				if (stack is not null && !seen.Add(stack))
					return stack;
			}

			return null;
		}

		/// <summary>The stacks a rule gathers on — one per type its gathered members have, and the text's.</summary>
		/// <remarks>
		/// Not the captures of a fold's steps: a step's is written once a turn and built into
		/// the value so far there and then (§4.3), so it is a sequence to the walk over the
		/// tape's records and never on a stack here — and a rule that only folds marked and
		/// unwound a stack it never pushed on, every turn. Except a text a repetition inside the
		/// step captures again, which is pushed a turn of that repetition at a time like any
		/// other: the step's record takes the pieces from the rule's mark, and a part of the step
		/// is handed that mark.
		/// </remarks>
		IEnumerable<string> GatheredStacks(RuleSymbol owner)
		{
			var seen  = new HashSet<string>(StringComparer.Ordinal);
			var steps = machine.DirectStepSlots(owner);

			foreach (var member in machine.DirectMembers(owner))
			{
				if (member.Shape != MemberShape.Pieces && member.Slots.All(steps.Contains))
					continue;

				var stack = member.Shape switch
				{
					MemberShape.Pieces  => Gathering("Spans"),
					MemberShape.Records => StackOf(machine._results.ValueOf(member.Member.Rule)),
					_                   => null,
				};

				if (stack is not null && seen.Add(stack))
					yield return stack;
			}
		}

		/// <summary>Require a stack when writing an operation that uses it.</summary>
		string Gathering(string stack)
		{
			GatheredRequirements.Add(stack);

			return stack;
		}

		/// <summary>The stack a type's gathered values go on: the one numbered as its table is.</summary>
		string StackOf(string valueType)
		{
			return machine.TableFor(valueType) >= 0
				? Gathering(machine.Table(valueType))
				: throw new InvalidOperationException($"No value table for '{valueType}'.");
		}
	}
}
