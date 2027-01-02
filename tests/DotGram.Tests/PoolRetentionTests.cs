using System;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

public sealed class PoolRetentionTests
{
	/// <summary>
	/// The room a store was just given by hand, said where its release reads it.
	/// </summary>
	/// <remarks>
	/// These tests put room into a store's arrays themselves, and a release that sums the arrays'
	/// lengths sees it there. The immediate store does not sum: it carries what its stacks hold
	/// between them in <c>Room</c>, raised where a stack grows, because summing sixty-four lengths
	/// on every return was a sixth of a one-token parse. So room given by hand is told to it as
	/// the growth would have told it; a store that carries no such number is told nothing.
	/// </remarks>
	static void Carried(Type type, object store, long room)
	{
		type.GetField("Room", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(store, room);
	}

	/// <summary>
	/// A store past the bound is kept in a slot of its own, and comes back as new.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This asserted the opposite until 2026-09-20, and it was right to: an oversized store used
	/// to be dropped. That was a cliff rather than a bound — one entry over and the next parse of
	/// a document that size grew everything again from nothing — so the decision was reversed and
	/// the store is now held while the work keeps wanting it. The test is rewritten to the policy
	/// that was chosen rather than deleted, because a test contradicting a deliberate change of
	/// design looks exactly like a test that caught a regression, and only knowing which way the
	/// decision went tells them apart.
	/// </para>
	/// <para>
	/// The second assertion is the one that was missing. Keeping the store was implemented by
	/// returning early, which skipped the lines that empty the tables <em>and</em> the line that
	/// resets the cursor — so a kept store was handed to the next parse still believing it held
	/// the last one. That is not a leak but corruption, and it failed 190 tests across suites
	/// with no connection to pooling. A store comes back from its slot indistinguishable from a
	/// new one in everything but capacity, and that is what is checked here.
	/// </para>
	/// <para>
	/// All four pools are under this policy. <c>Tokens_DotGram</c> was not when this was written
	/// and was carried here anyway, asserting that it dropped — so that the gap stayed visible in
	/// the test that owns the rule rather than being absent from it. Bringing it under the rule is
	/// what made that case fail, which is the whole of why it was written that way.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(CarrierKind.Deferred, "DirectValues_DotGram")]
	[InlineData(CarrierKind.Deferred, "Ways_DotGram")]
	[InlineData(CarrierKind.Immediate, "ImmediateValues_DotGram")]
	[InlineData(CarrierKind.Deferred, "Tokens_DotGram")]
	public void An_oversized_store_is_kept_in_a_slot_of_its_own_and_comes_back_as_new(CarrierKind carrier, string name)
	{
		const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
		const int Budget = 1048576;
		var compiled = GramCompiler.Compile("""
			trivia = { ' '* }
			Start : @int = items: Item+ => @(items.Length)
			Item : @int = "a" => @(1)
			parse Start
			""", new GramCompilerOptions
		{
			ClassName = "Grammar", Lexical = true, Carrier = carrier,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});
		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);
		var assembly = EmittedCode.Compile(Assert.Single(compiled.Sources).Text);
		var owner = assembly.GetType("Grammar")!;
		var type = owner.GetNestedType(name, Flags)!;
		var rent = (name == "Tokens_DotGram" ? owner.GetMethod("Rented_DotGram", Flags) : type.GetMethod("Rent", Flags))!;
		var release = (name == "Tokens_DotGram" ? Recycler(owner, "Tokens_DotGram") : type.GetMethod("Return", Flags))!;
		var arrays = type.GetFields(Flags).Where(field => !field.IsStatic && field.FieldType.IsArray).ToArray();

		object Rent()
		{
			return rent.Invoke(null, [0])!;
		}

		void Return(object value)
		{
			release.Invoke(null, [value]);
		}

		void Capacity(object value, int count)
		{
			foreach (var field in arrays)
				field.SetValue(value, Array.CreateInstance(field.FieldType.GetElementType()!, 0));
			var first = arrays[0];
			var firstCount = arrays.Length > 1 ? count / 2 : count;
			first.SetValue(value, Array.CreateInstance(first.FieldType.GetElementType()!, firstCount));
			if (arrays.Length > 1)
				arrays[1].SetValue(value, Array.CreateInstance(arrays[1].FieldType.GetElementType()!, count - firstCount));

			Carried(type, value, count);
		}

		// What a store looks like when it is ready to read: the state every rental must be in,
		// whichever slot it came from. Read from a new one, so it is the runtime's own answer
		// rather than a list of field names this test would have to keep in step.
		int[] Counters(object value)
		{
			return type.GetFields(Flags)
			.Where(field => !field.IsStatic && field.FieldType == typeof(int))
			.OrderBy(field => field.Name, StringComparer.Ordinal)
			.Select(field => (int)field.GetValue(value)!)
			.ToArray();
		}

		var ordinary = Rent();
		var asNew    = Counters(ordinary);

		Return(ordinary);
		Assert.Same(ordinary, Rent());

		Capacity(ordinary, Budget);
		Return(ordinary);
		Assert.Same(ordinary, Rent());

		// Past the bound. A second rental while the first is out has nothing to hand back, so
		// it builds one: that is how this gets two stores to talk about at once.
		Capacity(ordinary, Budget + 1);
		var nested = Rent();
		Assert.NotSame(ordinary, nested);

		Return(ordinary);

		// A reentrant parse returns its smaller store while the large one is already parked.
		// The ordinary spare is handed back first, and the large one is not lost behind it.
		Return(nested);
		Assert.Same(nested, Rent());
		var fresh = Rent();
		Assert.Same(ordinary, fresh);

		// And it came back as a new one would: nothing carried over from the parse that grew it.
		Assert.Equal(asNew, Counters(fresh));

		// Replacing synthetic test buffers with a normal rental leaves parsing usable.
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", "a a a");
		Assert.True(match.IsSuccess);
		Assert.Equal(3, match.Value);
	}

	/// <summary>
	/// Every pool lets go of a kept store after eight parses that did not use the room: a whole round
	/// each for a parse of the entry whose parse last used it, and for a parse of another entry its
	/// use against an eighth of the room, or a whole round where it used that much.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One policy, five pools, one test — because on 2026-09-20 the policy was fixed in the two
	/// the generator writes and stayed broken in the three that carry hand-written copies of the
	/// same logic, one of which had been written an hour earlier by copying the broken pattern.
	/// A defect spreads by duplication faster than a fix does, and it does so even when whoever
	/// is copying understands the problem completely. So the rule is held here rather than
	/// described anywhere: a sixth pool inherits the test, not the intention.
	/// </para>
	/// <para>
	/// What is asserted is the policy and not its implementation. A return whose parse used the
	/// room resets the count; a return whose parse did not advances it, by a whole round (2^24)
	/// where the parse used an eighth of the room or more and by its share of one where it used
	/// less; at eight rounds the store stops being held strongly and is reachable only through the
	/// weak reference. The count is read from the field on every step rather than inferred from the
	/// end state, because this counter has been written wrong twice — once reading rentals, which
	/// every rental reset, and once proposed against capacity, which never shrinks and so would have
	/// reset just as reliably.
	/// </para>
	/// <para>
	/// Who rented is the third way it was wrong. Every parse that left the room unused counted a
	/// whole round until 2027-01, so a host that read a text whole and then parts of it from a
	/// position had the store handed to the collector by the eighth part, and the next whole reading
	/// built it again whenever a collection had come between (<c>StoreThroughSmallReadsTests</c>).
	/// Another entry's parses of a sixty-fourth of the room now let it go at the sixty-fourth, and
	/// ones that used nothing do not let it go in a thousand; the owning entry's parses still count
	/// whole, so the same reading shrunk for good is let go of as soon as before.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(CarrierKind.Deferred, "DirectValues_DotGram")]
	[InlineData(CarrierKind.Deferred, "Ways_DotGram")]
	[InlineData(CarrierKind.Immediate, "ImmediateValues_DotGram")]
	[InlineData(CarrierKind.Deferred, "Tokens_DotGram")]
	[InlineData(CarrierKind.Deferred, "Parser_DotGram")]
	public void A_kept_store_is_let_go_after_eight_rounds_of_parses_that_did_not_use_the_room(CarrierKind carrier, string name)
	{
		const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		// Two of the five exist only under their own conditions, so the grammar is the one
		// that produces the pool being asked about rather than one grammar bent to fit all.
		// The lexer's buffer needs a grammar read as tokens; the engine's arena needs one the
		// engine is emitted for, and `find` is the cheapest thing that asks for it — but `find`
		// hunts through characters, so it is refused over tokens (GRAM5004) and the two cannot
		// be the same grammar. What is held to one policy is the pools, not the grammar.
		var engine   = name == "Parser_DotGram";
		var compiled = GramCompiler.Compile($$"""
			trivia = { ' '* }
			Start : @int = items: Item+ => @(items.Length)
			Item : @int = "a" => @(1)
			parse Start
			{{(engine ? "find Item as AnyItem" : "")}}
			""", new GramCompilerOptions
		{
			ClassName = "Grammar", Lexical = !engine, Carrier = carrier,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);

		var assembly = EmittedCode.Compile(Assert.Single(compiled.Sources).Text);
		var owner    = assembly.GetType("Grammar")!;
		var type     = owner.GetNestedType(name, Flags)!;
		var rent     = type.GetMethod("Rent", Flags)
			?? owner.GetMethod("Rented_DotGram", Flags) ?? owner.GetMethod("Recycled_DotGram", Flags);
		var release  = type.GetMethod("Return", Flags)
			?? Recycler(owner, "Tokens_DotGram");

		// The arena keeps its own rental on the host and names it differently again; the point
		// of this test is that none of those spellings is allowed to mean a different policy.
		if (engine)
		{
			rent    = owner.GetMethod("Recycled_DotGram", Flags);
			release = Recycler(owner, "Parser_DotGram");
		}

		// The slot, its count and where it goes afterwards, found by what they hold rather than
		// by name: each pool spells them differently and the policy is the same.
		var slot  = new[] { type, owner }
			.SelectMany(where => where.GetFields(Flags))
			.Single(field => field.IsStatic && field.FieldType == type
				&& field.Name.StartsWith("_large", StringComparison.Ordinal));
		var held  = slot.DeclaringType!;
		var idle  = held.GetField(slot.Name + "Idle", Flags)!;
		var letGo = held.GetField(slot.Name + "LetGo", Flags)!;

		var store  = rent!.Invoke(null, [0])!;
		var arrays = type.GetFields(Flags).Where(field => !field.IsStatic && field.FieldType.IsArray).ToArray();

		// Past the bound in capacity, so every return below takes the branch that keeps it, and a
		// power of two, so that an eighth and a sixty-fourth of it are whole numbers. The arena is
		// one level down: a Parser holds an arena, and the arena holds the room.
		var arena = type.GetFields(Flags).FirstOrDefault(field => field.Name == "Entries")?.GetValue(store);
		var room  = arena is not null ? 1 << 17 : 1 << 21;

		if (arena is not null)
		{
			var entries = arena.GetType().GetFields(Flags).Single(field => field.FieldType.IsArray);

			entries.SetValue(arena, Array.CreateInstance(entries.FieldType.GetElementType()!, room));
		}
		else
		{
			// The room goes in the array the pool's own release reads, which for the direct store
			// is Live and not whichever array happens to be declared first: since 2026-09-21 both
			// slots ask whether the room is far larger than the use, so a test that puts the room
			// somewhere the rule does not look asks nothing at all.
			var sized = arrays.Single(field => field.Name == name switch
			{
				"DirectValues_DotGram" => "Live",
				"Ways_DotGram"         => "Items",
				"Tokens_DotGram"       => "Kinds",
				_                      => arrays[0].Name,
			});

			foreach (var field in arrays)
				field.SetValue(store, Array.CreateInstance(field.FieldType.GetElementType()!, 0));

			sized.SetValue(store, Array.CreateInstance(sized.FieldType.GetElementType()!, room));
			Carried(type, store, room);
		}

		// The one number each pool reads its use from, and nothing else of the store's: the use is
		// then exactly what this test says it is. The use the arena is read by is what it held when
		// Reset cleared it, not its live count, which Reset has put back to nought by then.
		var counted = arena is not null
			? arena.GetType().GetField("Used", Flags)!
			: type.GetField(name switch
			{
				"Ways_DotGram"   => "LogCount",
				"Tokens_DotGram" => "Asked",
				_                => "_used",
			}, Flags)!;
		var counter = arena ?? store;

		// Who rented the store for the parse being returned, as a rental stamps it: the entry that
		// made it, and one other.
		var renter  = type.GetField("Renter", Flags)!;
		const int Own = 0, Other = 1;

		// What a round counts, whatever the store: a part of one is a fraction of this.
		const long Round = 1L << 24;

		void Parsed(int used, int entry = Own)
		{
			renter.SetValue(store, entry);
			counted.SetValue(counter, used);
			release!.Invoke(null, [store]);
		}

		long Count()
		{
			return (long)idle.GetValue(null)!;
		}

		void HeldWith(long count)
		{
			Assert.Same(store, slot.GetValue(null));
			Assert.Equal(count, Count());
		}

		void LetGo()
		{
			Assert.Null(slot.GetValue(null));
			Assert.Equal(0L, Count());

			var weak = letGo.GetValue(null);

			Assert.NotNull(weak);

			object?[] arguments = [null];

			Assert.True((bool)weak!.GetType().GetMethod("TryGetTarget")!.Invoke(weak, arguments)!);
			Assert.Same(store, arguments[0]);
		}

		// A parse that used the room: kept, and the count starts again.
		Parsed(room);
		HeldWith(0);

		// Seven that used an eighth of it: each a whole round, still kept, and the count is read at
		// every step rather than at the end — a counter that never advances and one that advances
		// and is reset look the same from the far side, and this one has been written wrong in both
		// of those ways.
		for (var parse = 1; parse <= 7; parse++)
		{
			Parsed(room / 8);
			HeldWith(parse * Round);
		}

		// A parse that used the room again puts the count back to nothing: the store is wanted.
		Parsed(room);
		HeldWith(0);

		// And eight in a row that did not: the slot is empty and what was in it is reachable only
		// weakly, which is the whole of the policy.
		for (var parse = 1; parse <= 8; parse++)
			Parsed(room / 8);

		LetGo();

		// Back in the slot by a parse that wants it; then the same entry's parses of a sixty-fourth
		// of the room: each a whole round, as the same reading shrunk for good, and the eighth lets
		// it go - a store grown once by a huge reading is not kept through small ones of that reading.
		Parsed(room);
		HeldWith(0);

		for (var parse = 1; parse <= 7; parse++)
		{
			Parsed(room / 64 - 1);
			HeldWith(parse * Round);
		}

		Parsed(room / 64 - 1);
		LetGo();

		// Parses of ANOTHER entry count by their share, one less than the value that would make it an
		// eighth of a round each: sixty-three of them keep it, and the sixty-fourth lets it go.
		Parsed(room);
		HeldWith(0);

		for (var parse = 1; parse <= 63; parse++)
		{
			Parsed(room / 64 - 1, Other);
			HeldWith(parse * (Round / 8 + 1));
		}

		Parsed(room / 64 - 1, Other);
		LetGo();

		// And another entry's parses that used nothing: against a room of millions their share is less
		// than the floor, so each counts 1/512 of a round (and a count). A thousand of them, the reads a
		// host makes of a text's parts between two whole readings, leave the store where the next whole
		// reading finds it; 4,095 still do, and the 4,096th lets it go, however large the store.
		const long Floor = Round / 512 + 1;

		Assert.True(8 * Round / room + 1 < Floor, $"a room of {room} is too small to read the floor by");

		Parsed(room);

		for (var parse = 1; parse <= 1000; parse++)
			Parsed(0, Other);

		HeldWith(1000 * Floor);

		for (var parse = 1001; parse <= 4095; parse++)
			Parsed(0, Other);

		HeldWith(4095 * Floor);

		Parsed(0, Other);
		LetGo();

		// An entry that uses the room takes the store over: the one before it now counts by its
		// share, and the new owner's own small parses by whole rounds.
		Parsed(room, Other);
		HeldWith(0);

		Parsed(0, Own);
		HeldWith(Floor);

		for (var parse = 1; parse <= 7; parse++)
		{
			Parsed(0, Other);
			HeldWith(Floor + parse * Round);
		}

		Parsed(0, Other);
		LetGo();
	}

	/// <summary>
	/// The ordinary slot lets go too, once the parses stop wanting the room it holds.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The bound governs what may be <em>parked</em>. Nothing governed what was <em>kept</em>: a
	/// store grown once for a large document sat in the ordinary slot for the life of the thread,
	/// which a retained-bytes readout showed as 8.5 MB of one store still held after the bound
	/// and the parked slot's release were both in place. This is that half, and all five pools
	/// are under it — the rule is held here rather than described anywhere, because on 2026-09-20
	/// the neighbouring policy was fixed in the two pools the generator writes and stayed broken
	/// in the three that carry hand-written copies of it.
	/// </para>
	/// <para>
	/// <b>Room against use, and for four of the five they are the same quantity twice.</b> The
	/// arena has a list's own capacity and count; the lexer's three arrays and the tape's are all
	/// indexed by one thing, so each pool's bound already sums exactly what its release counts.
	/// The dense value store is the exception: its three hundred value tables are each grown to
	/// the largest record index written <em>in that table</em>, so their capacities sum to several
	/// times the record count even when every one of them fits, and a test of total room against
	/// total use would fire on a store that is exactly the right size. It reads
	/// <c>Live.Length</c> against the record count instead.
	/// </para>
	/// <para>
	/// The margin is four and not two because every one of them grows by doubling: one doubling
	/// is the slack a steady workload leaves behind, and a threshold there would demote the spare
	/// of every steady parse every eight parses. Two doublings cannot be reached by slack.
	/// </para>
	/// <para>
	/// The count is read from the field at every step and never inferred from the end state. A
	/// counter that never advances and one that advances and is reset are indistinguishable from
	/// the far side, and the neighbouring counter has been written wrong in both of those ways.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(CarrierKind.Deferred, "DirectValues_DotGram")]
	[InlineData(CarrierKind.Immediate, "ImmediateValues_DotGram")]
	[InlineData(CarrierKind.Deferred, "Ways_DotGram")]
	[InlineData(CarrierKind.Deferred, "Tokens_DotGram")]
	[InlineData(CarrierKind.Deferred, "Parser_DotGram")]
	public void The_ordinary_spare_is_let_go_after_eight_parses_that_left_its_room_unused(CarrierKind carrier, string name)
	{
		const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		var engine   = name == "Parser_DotGram";
		var compiled = GramCompiler.Compile($$"""
			trivia = { ' '* }
			Start : @int = items: Item+ => @(items.Length)
			Item : @int = "a" => @(1)
			parse Start
			{{(engine ? "find Item as AnyItem" : "")}}
			""", new GramCompilerOptions
		{
			ClassName = "Grammar", Lexical = !engine, Carrier = carrier,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);

		var assembly = EmittedCode.Compile(Assert.Single(compiled.Sources).Text);
		var owner    = assembly.GetType("Grammar")!;
		var type     = owner.GetNestedType(name, Flags)!;

		// The slot, and from its name the count and where the store goes afterwards: each pool
		// spells all three differently and two of them keep them on the host class, which is
		// exactly why they are found by what they hold rather than by a name written here.
		var slot  = new[] { type, owner }
			.SelectMany(where => where.GetFields(Flags))
			.Single(field => field.IsStatic && field.FieldType == type
				&& field.Name.StartsWith("_spare", StringComparison.Ordinal));
		var held  = slot.DeclaringType!;
		var idle  = held.GetField(slot.Name + "Idle", Flags)!;
		var letGo = held.GetField(slot.Name + "LetGo", Flags)!;
		var rent  = type.GetMethod("Rent", Flags)
			?? owner.GetMethod("Rented_DotGram", Flags) ?? owner.GetMethod("Recycled_DotGram", Flags);
		var back  = type.GetMethod("Return", Flags)
			?? Recycler(owner, "Tokens_DotGram");

		if (engine)
		{
			rent = owner.GetMethod("Recycled_DotGram", Flags);
			back = Recycler(owner, "Parser_DotGram");
		}

		var store  = rent!.Invoke(null, [0])!;
		var arrays = type.GetFields(Flags).Where(field => !field.IsStatic && field.FieldType.IsArray).ToArray();
		var counts = type.GetFields(Flags).Where(field => !field.IsStatic && field.FieldType == typeof(int)).ToArray();

		// Room enough that a parse can leave most of it unused, and small enough in capacity
		// that every return below takes the ordinary branch and never the parked one. The arena
		// is one level down: a Parser holds an arena, and the arena holds the room.
		var arena = type.GetFields(Flags).FirstOrDefault(field => field.Name == "Entries")?.GetValue(store);
		var room  = arena?.GetType().GetFields(Flags).Single(field => field.FieldType.IsArray);
		// The use the pool reads is what the arena held when Reset cleared it, not its live count,
		// which Reset has always put back to nought by the time the parser is returned.
		var count = arena?.GetType().GetField("Used", Flags);

		if (arena is not null)
			room!.SetValue(arena, Array.CreateInstance(room.FieldType.GetElementType()!, 64));
		else
		{
			// Every array the pool's own test reads is given the same room, and the rest none,
			// so that "room" in this test is the number that test sums and nothing else.
			var counted = name switch
			{
				"DirectValues_DotGram"     => new[] { "Live" },
				"ImmediateValues_DotGram"  => arrays.Where(field => field.Name.StartsWith("Stack", StringComparison.Ordinal))
					.Take(1).Select(field => field.Name).ToArray(),
				"Ways_DotGram"             => ["Items", "Log", "Refs"],
				_                  => ["Kinds", "Starts", "Lengths"],
			};

			foreach (var field in arrays)
				field.SetValue(store, Array.CreateInstance(field.FieldType.GetElementType()!,
					counted.Contains(field.Name) ? 64 : 0));

			Carried(type, store, 64);
		}

		void Used(int howMuch)
		{
			if (arena is not null)
				count!.SetValue(arena, howMuch);
			else
				foreach (var field in counts)
					field.SetValue(store, howMuch);
		}

		// Sixteen of sixty-four is inside the margin: the room is wanted, and the count is nil.
		Used(16);
		back!.Invoke(null, [store]);
		Assert.Same(store, slot.GetValue(null));
		Assert.Equal(0L, idle.GetValue(null));

		// Eight of sixty-four is two doublings out, and more than an eighth, so each such parse is
		// a whole round, whatever the pool counts a round as. Seven such parses and the
		// store is held still, with the count read from the field after each one.
		var round = 0L;

		for (var parse = 1; parse <= 7; parse++)
		{
			Assert.Same(store, rent.Invoke(null, [0]));

			Used(8);
			back.Invoke(null, [store]);

			if (parse == 1)
				round = (long)idle.GetValue(null)!;

			Assert.True(round > 0);
			Assert.Same(store, slot.GetValue(null));
			Assert.Equal(parse * round, idle.GetValue(null));
		}

		// One parse that wants the room puts the count back to nothing.
		Assert.Same(store, rent.Invoke(null, [0]));
		Used(16);
		back.Invoke(null, [store]);
		Assert.Same(store, slot.GetValue(null));
		Assert.Equal(0L, idle.GetValue(null));

		// And eight in a row that do not: the slot is empty and the store is reachable only
		// weakly, which is the whole of the policy — it stops competing for the memory, and it
		// is still there for a thread that wants it straight back.
		for (var parse = 1; parse <= 8; parse++)
		{
			Assert.Same(store, rent.Invoke(null, [0]));

			Used(8);
			back.Invoke(null, [store]);
		}

		Assert.Null(slot.GetValue(null));

		var weak = letGo.GetValue(null);

		Assert.NotNull(weak);

		object?[] arguments = [null];

		Assert.True((bool)weak!.GetType().GetMethod("TryGetTarget")!.Invoke(weak, arguments)!);
		Assert.Same(store, arguments[0]);
	}

	/// <summary>
	/// A window whose tokens outgrow the room it started with keeps its buffer: what it took is
	/// what it asked, and the buffer is never read as room left unused.
	/// </summary>
	/// <remarks>
	/// A window starts at sixty-four tokens and doubles, while what it asks of the buffer was the
	/// guess of a quarter of its characters. A window of a hundred and twenty-eight tokens of one
	/// character each guesses forty-eight and takes arrays of two hundred and fifty-six (the end
	/// is written after the last token), past four times the guess: read against the guess alone,
	/// eight such readings in a row let the buffer go, and a collection then has it grown again
	/// from sixty-four. Read here through the tokenizer itself, over a window of a longer text,
	/// and the buffer given back after each reading, as a parse over that window gives it.
	/// </remarks>
	[Fact]
	public void A_window_that_outgrows_its_first_room_keeps_its_buffer()
	{
		const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		var compiled = GramCompiler.Compile("""
			trivia = { ' '* }
			Start : @int = items: Item+ => @(items.Length)
			Item : @int = "a" => @(1)
			parse Start
			positional parse Start as Placed
			""", new GramCompilerOptions
		{
			ClassName = "Grammar", Lexical = true, Carrier = CarrierKind.Deferred,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);

		var assembly = EmittedCode.Compile(Assert.Single(compiled.Sources).Text);
		var owner    = assembly.GetType("Grammar")!;
		var type     = owner.GetNestedType("Tokens_DotGram", Flags)!;
		var tokenize = Array.Find(owner.GetMethods(Flags),
			method => method.Name == "Tokenize_DotGram" && method.GetParameters().Length == 5)!;
		var rent     = owner.GetMethod("Rented_DotGram", Flags)!;
		var back     = Recycler(owner, "Tokens_DotGram")!;
		var slot     = owner.GetField("_spareTokens", Flags)!;
		var idle     = owner.GetField("_spareTokensIdle", Flags)!;
		var kinds    = type.GetField("Kinds", Flags)!;
		var count    = type.GetField("Count", Flags)!;

		var text = new string('a', 300);

		object? first = null;

		for (var reading = 1; reading <= 12; reading++)
		{
			var tokens = tokenize.Invoke(null, [rent.Invoke(null, [0]), text, 10, 138, true])!;

			Assert.Equal(128, count.GetValue(tokens));

			first ??= tokens;

			Assert.Same(first, tokens);
			Assert.True(((char[])kinds.GetValue(tokens)!).Length > 128);

			back.Invoke(null, [tokens]);

			Assert.Same(first, slot.GetValue(null));
			Assert.Equal(0L, idle.GetValue(null));
		}
	}

	/// <summary>
	/// The engine's spare, returned by real readings, sees the use they made of it: readings that fill
	/// their room keep it, and readings far smaller than a large one let it go.
	/// </summary>
	/// <remarks>
	/// The policy tests above set the arena's use by hand and call the pool directly; this one goes
	/// through a parse, where a parser is reset before it is returned. Until 2026-12 the pool read
	/// the arena's live count, which that reset had already put back to nought, so every reading
	/// looked unused and the spare went to the weak slot every eighth reading however full it was —
	/// a hand-off this test counts by whether the weak slot was ever made. The grammar is lexical
	/// with a terminal read again for its value, so each token is two readings through the pool.
	/// </remarks>
	[Fact]
	public void The_engine_spare_sees_the_use_of_readings_that_reset_it()
	{
		const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		var compiled = GramCompiler.Compile("""
			namespace Lex
			{
				trivia = none
				Str   : @string = '"' & rest: Rest => @(rest)
				Rest  : @string = parts: Piece* & '"' => @(string.Concat(parts))
				Piece : @string = text: { [^ '"' | '\\']+ } => @(text)
				                | '\\' & c: any => @(c)
			}
			trivia = { ' '* }
			Item  : @int = s: Lex.Str => @(s.Length)
			Start : @int = items: Item+ => @(items.Length)
			parse Start
			""", new GramCompilerOptions
		{
			ClassName = "Grammar", Lexical = true, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);

		var owner = EmittedCode.Compile(Assert.Single(compiled.Sources).Text).GetType("Grammar")!;
		var parse = owner.GetMethod("TryParseStart", [typeof(string)])!;
		var idle  = owner.GetField("_spareParserIdle", Flags)!;
		var letGo = owner.GetField("_spareParserLetGo", Flags)!;

		bool Parses(string text)
		{
			var match = parse.Invoke(null, [text])!;

			return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;
		}

		// Forty documents of the same small shape: every reading uses about the room it has, so the
		// count of unused readings never reaches eight rounds and the spare is never handed off.
		for (var document = 0; document < 40; document++)
		{
			Assert.True(Parses("\"ab\" \"c\\\"d\""));
			Assert.True((long)idle.GetValue(null)! < 8L << 24, $"document {document}: the count at {idle.GetValue(null)}");
		}

		Assert.Null(letGo.GetValue(null));

		// One token of two thousand escapes grows the arena far past what a small token uses, and
		// the small readings after it, of the same entry, leave that room unused: eight of them hand
		// the spare off.
		Assert.True(Parses("\"" + string.Concat(Enumerable.Repeat("\\a", 2000)) + "\""));

		for (var document = 0; document < 8; document++)
			Assert.True(Parses("\"ab\""));

		Assert.NotNull(letGo.GetValue(null));
	}

	/// <summary>
	/// The engine's spare sees how far a reading grew, not where it ended: a refused reading unwinds
	/// its arena to nothing before it is reset, and the same refusal read over and over still wants
	/// all the room it grew.
	/// </summary>
	/// <remarks>
	/// Read through the engine (not by methods), over three thousand items with the end the start rule
	/// asks for missing or present. Until the arena kept the most entries it held, a refused reading
	/// left a use of nought at the reset and was let go to the weak slot every eighth time.
	/// </remarks>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void The_engine_spare_sees_how_far_a_refused_reading_grew(bool refused)
	{
		const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		var compiled = GramCompiler.Compile("""
			trivia = { ' '* }
			Item  : @int = "a" => @(1) | "a" & "b" => @(2)
			Start : @int = items: Item+ & '.' => @(items.Length)
			parse Start
			""", new GramCompilerOptions
		{
			ClassName = "Grammar", Direct = false, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);

		var owner = EmittedCode.Compile(Assert.Single(compiled.Sources).Text).GetType("Grammar")!;
		var parse = owner.GetMethod("TryParseStart", [typeof(string)])!;
		var idle  = owner.GetField("_spareParserIdle", Flags)!;
		var letGo = owner.GetField("_spareParserLetGo", Flags)!;
		var text  = string.Concat(Enumerable.Repeat("a ", 3000)) + (refused ? "" : ".");

		for (var document = 0; document < 20; document++)
		{
			var match = parse.Invoke(null, [text])!;

			Assert.Equal(!refused, (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
			Assert.Equal(0L, idle.GetValue(null));
		}

		Assert.Null(letGo.GetValue(null));
	}

	/// <summary>The method that gives a parser or a set of tokens back: one name, an overload for each.</summary>
	static System.Reflection.MethodInfo? Recycler(Type owner, string kept)
	{
		return Array.Find(
			owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance),
			method => method.Name == "Recycle_DotGram" && method.GetParameters()[0].ParameterType.Name == kept);
	}
}
