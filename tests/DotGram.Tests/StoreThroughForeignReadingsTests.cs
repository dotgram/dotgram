using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A store grown by a huge reading is let go within 4,096 tiny readings of other entries, whatever
/// its size: each counts at least 1/512 of a round against it, and eight rounds let it go.
/// </summary>
/// <remarks>
/// <para>
/// A reading of another entry than the one that grew a store ages it by its share of a round: its use
/// against an eighth of the room. Without a floor under that share, the tiniest readings after a huge
/// one held its stores through millions of parses: after a lambda of half a million tokens, 2.9
/// million readings of a five-character assignment from a position before the tape went, half a
/// million before the direct value store, and the lexer's buffer never while the same small text was
/// read again, since a reading served from its kept cutting aged nothing. Memory no reading of the
/// thread used, held strongly for the life of the thread.
/// </para>
/// <para>
/// Measured on the expression language's tape, the package that has all three stores, over its
/// pools' own fields: the slot holds the store until the reading that lets it go empties it.
/// </para>
/// </remarks>
public sealed class StoreThroughForeignReadingsTests(ITestOutputHelper output)
{
	const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

	/// <summary>No more than this many readings of other entries hold a store: eight rounds of 1/512 each.</summary>
	const int Bound = 4096;

	/// <summary>The stores a lambda of half a million tokens leaves in their slots.</summary>
	static readonly string[] Large = ["Ways_DotGram._large", "DirectValues_DotGram._large", "Tape._largeTokens"];

	/// <summary>
	/// Tiny readings from a position, each of a new text: every large store is let go within the bound.
	/// </summary>
	[Fact]
	public void Tiny_readings_of_another_entry_let_every_large_store_go_within_the_bound()
	{
		var tape = new Tape();
		var said = "";

		OnItsOwnThread(() =>
		{
			tape.Whole(Tape.Huge);

			var slots = tape.HeldLarge();

			Assert.Equal(Large.Order(), slots.Keys.Order());

			var released = Released(slots, () => tape.Hole(new string("1 + 1".AsSpan()), 0));

			said = string.Join(", ", Large.Select(name => $"{name} after {released[name]}"));

			foreach (var name in Large)
				Assert.True(released[name] is > 0 and <= Bound, $"{name}: still held after {Bound} tiny readings of new texts ({said}).");
		});

		output.WriteLine("let go after tiny readings of new texts: " + said);
	}

	/// <summary>
	/// The same small text read again and again from a position, each reading served from the cutting
	/// kept for it: the lexer's buffer the huge reading grew is let go within the bound, and the kept
	/// cutting is still the one served, not cut again.
	/// </summary>
	[Fact]
	public void A_small_text_read_again_from_a_position_lets_the_token_buffer_go_within_the_bound()
	{
		var tape  = new Tape();
		var small = "1 + 1";
		var said  = "";

		OnItsOwnThread(() =>
		{
			tape.Whole(Tape.Huge);
			tape.Hole(small, 0);

			var cut = tape.KeptCutting(small);

			Assert.NotNull(cut);

			var slots    = tape.HeldLarge().Where(one => one.Key == "Tape._largeTokens").ToDictionary();
			var released = Released(slots, () => tape.Hole(small, 0));

			said = $"Tape._largeTokens after {released["Tape._largeTokens"]} readings of the same kept text";

			Assert.True(released["Tape._largeTokens"] is > 0 and <= Bound, said);

			tape.Hole(small, 0);

			Assert.Same(cut, tape.KeptCutting(small));
		});

		output.WriteLine(said);
	}

	/// <summary>
	/// The huge text itself read again and again from a position: the lexer's buffer is within four
	/// times the kept text, so the readings do not age it, and it is still held, strongly, for the next
	/// whole reading of that text. What it costs is a second buffer of the kept cutting's size, idle
	/// until that reading comes.
	/// </summary>
	[Fact]
	public void A_huge_text_read_again_from_a_position_keeps_the_token_buffer()
	{
		var tape = new Tape();

		OnItsOwnThread(() =>
		{
			var huge = Tape.Huge;

			tape.Whole(huge);

			var buffer = tape.HeldLarge()["Tape._largeTokens"].GetValue(null);

			Assert.NotNull(buffer);

			for (var read = 0; read < 10_000; read++)
				tape.Hole(huge, huge.Length - 1);

			Assert.Same(buffer, tape.HeldLarge().GetValueOrDefault("Tape._largeTokens")?.GetValue(null));
		});
	}

	/// <summary>
	/// A collection in the middle of a run of tiny readings of another entry, and then the huge reading
	/// of the entry that grew the stores. At the reading that lets them go, the stores are held only
	/// weakly until the next rental, so a collection there costs the huge reading one rebuild, and no
	/// more; before it they are held, and it costs nothing and the huge reading gets the same tape.
	/// Before the first let-go and not after it: a reading of another text cuts its tokens into a
	/// buffer of its own and never rents the pool's, so once the lexer's buffer is let go it stays
	/// weak until the huge reading comes, while the tape and the value store are rented again by the
	/// next tiny reading. One rebuild is measured here too: a huge reading on a thread whose pools are
	/// empty, less the same reading again.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_collection_among_tiny_readings_of_another_entry_costs_one_rebuild_at_most(bool atTheLetGo)
	{
		var tape = new Tape();
		var huge = Tape.Huge;
		var cold = 0L;
		var warm = 0L;

		OnItsOwnThread(() =>
		{
			cold = Spent(() => tape.Whole(huge));
			warm = Spent(() => tape.Whole(huge));
		});

		var rebuild    = cold - warm;
		var spent      = 0L;
		var generation = -1;
		var kept       = false;

		OnItsOwnThread(() =>
		{
			tape.Whole(huge);
			tape.Whole(huge);

			// Weakly, or the test itself would keep the tape through the collection.
			var before    = Weakly(tape, "Ways_DotGram._large");
			var collectAt = atTheLetGo ? Bound : Bound / 2;

			for (var read = 1; read <= 3 * Bound; read++)
			{
				tape.Hole(new string("1 + 1".AsSpan()), 0);

				if (read != collectAt)
					continue;

				if (atTheLetGo)
				{
					Assert.False(tape.HeldLarge().ContainsKey("Ways_DotGram._large"), $"the tape is still held after {Bound} tiny readings");

					generation = GenerationOfLetGo(tape, "Ways_DotGram._large");
				}

				Collect();
			}

			spent = Spent(() => tape.Whole(huge));
			kept  = before.Target is { } was && ReferenceEquals(was, tape.HeldLarge().GetValueOrDefault("Ways_DotGram._large")?.GetValue(null));
		});

		var extra = spent - warm;
		var said  = $"one rebuild {rebuild / 1e6:F2} MB ({cold / 1e6:F2} cold, {warm / 1e6:F2} warm); " +
			$"a collection {(atTheLetGo ? $"at the let-go (the tape in generation {generation} then)" : "in the middle of a run")} " +
			$"cost the huge reading {extra / 1e6:F2} MB more{(kept ? ", and it got the same tape" : "")}";

		output.WriteLine(said);

		if (atTheLetGo)
		{
			Assert.True(extra <= 1.1 * rebuild, said);
			Assert.True(extra >= rebuild / 2, "nothing was rebuilt: " + said);
		}
		else
		{
			Assert.True(extra <= 0.05 * warm, said);
			Assert.True(kept, said);
		}
	}

	/// <summary>
	/// After how many readings each of <paramref name="slots"/> was emptied, reading one more each time
	/// while any is held and at most one past the bound; 0 where a slot was empty to begin with, and -1
	/// where it was still held at the end.
	/// </summary>
	static Dictionary<string, int> Released(Dictionary<string, FieldInfo> slots, Action read)
	{
		var released = slots.ToDictionary(one => one.Key, one => one.Value.GetValue(null) == null ? 0 : -1);

		for (var count = 1; count <= Bound + 1 && released.Values.Any(one => one < 0); count++)
		{
			read();

			foreach (var (name, slot) in slots)
				if (released[name] < 0 && slot.GetValue(null) == null)
					released[name] = count;
		}

		return released;
	}

	/// <summary>The expression language's tape, read through its published entries and its pools' fields.</summary>
	sealed class Tape
	{
		/// <summary>A lambda of half a million tokens: every store it grows is a large one.</summary>
		public static string Huge => "(int x) => x" + string.Concat(Enumerable.Repeat(" + 1", 250_000));

		readonly Type _tape;
		readonly ConstructorInfo _state;
		readonly PropertyInfo _text;
		readonly MethodInfo _lambda;
		readonly MethodInfo _hole;

		public Tape()
		{
			var assembly = Assembly.Load("DotGram.ExpressionLanguage.Tape");
			var state    = assembly.GetType("DotGram.ExpressionLanguage.ExpressionParser+State")!;

			_tape   = assembly.GetType("DotGram.ExpressionLanguage.ExpressionParser+Tape")!;
			_state  = state.GetConstructor([typeof(Assembly)])!;
			_text   = state.GetProperty("Text", Flags)!;
			_lambda = _tape.GetMethod("TryParseLambda", Flags, null, [typeof(string), state], null)!;
			_hole   = _tape.GetMethod("TryParseHole", Flags, null, [typeof(string), typeof(int), state], null)!;
		}

		public void Whole(string text)
		{
			Assert.True(Succeeded(_lambda.Invoke(null, [text, State(text)])!));
		}

		public void Hole(string text, int at)
		{
			Assert.True(Succeeded(_hole.Invoke(null, [text, at, State(text)])!));
		}

		/// <summary>The slots of large stores that hold one now, by the pool's type and the slot's name.</summary>
		public Dictionary<string, FieldInfo> HeldLarge()
		{
			return new[] { _tape }
				.Concat(_tape.GetNestedTypes(Flags))
				.SelectMany(type => type.GetFields(Flags))
				.Where(field => field.IsStatic
					&& field.Name.StartsWith("_large", StringComparison.Ordinal)
					&& !field.Name.EndsWith("Idle", StringComparison.Ordinal)
					&& !field.Name.EndsWith("LetGo", StringComparison.Ordinal)
					&& !field.FieldType.IsPrimitive
					&& field.GetValue(null) != null)
				.ToDictionary(field => field.DeclaringType!.Name + "." + field.Name);
		}

		/// <summary>What the weak slot beside the slot named <paramref name="name"/> holds, or null.</summary>
		public object? LetGo(string name)
		{
			var slot = name[(name.IndexOf('.') + 1)..];
			var type = new[] { _tape }.Concat(_tape.GetNestedTypes(Flags)).Single(one => one.Name == name[..name.IndexOf('.')]);
			var weak = type.GetField(slot + "LetGo", Flags)!.GetValue(null);

			if (weak is null)
				return null;

			object?[] target = [null];

			return (bool)weak.GetType().GetMethod("TryGetTarget")!.Invoke(weak, target)! ? target[0] : null;
		}

		/// <summary>The cutting kept for <paramref name="text"/>, or null.</summary>
		public object? KeptCutting(string text)
		{
			var inputs = (Array?)_tape.GetField("_cutInputs", Flags)!.GetValue(null);
			var kept   = (Array?)_tape.GetField("_cutTokens", Flags)!.GetValue(null);

			if (inputs is null || kept is null)
				return null;

			for (var slot = 0; slot < inputs.Length; slot++)
				if (inputs.GetValue(slot) is WeakReference<string> held && held.TryGetTarget(out var was) && ReferenceEquals(was, text))
					return kept.GetValue(slot);

			return null;
		}

		object State(string text)
		{
			var state = _state.Invoke([typeof(StoreThroughForeignReadingsTests).Assembly]);

			_text.SetValue(state, text);

			return state;
		}

		static bool Succeeded(object match)
		{
			return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;
		}
	}

	/// <summary>
	/// A weak reference to what the slot named <paramref name="name"/> holds, taken in a frame of its
	/// own: a reference left on the test's own frame would hold the store through the collection.
	/// </summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	static WeakReference Weakly(Tape tape, string name)
	{
		return new WeakReference(tape.HeldLarge()[name].GetValue(null));
	}

	/// <summary>The generation of what the weak slot beside <paramref name="name"/> holds, read in a frame of its own.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	static int GenerationOfLetGo(Tape tape, string name)
	{
		return GC.GetGeneration(tape.LetGo(name)!);
	}

	static long Spent(Action what)
	{
		var before = GC.GetAllocatedBytesForCurrentThread();

		what();

		return GC.GetAllocatedBytesForCurrentThread() - before;
	}

	static void Collect()
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();
	}

	/// <summary>A thread of its own: the pools are the thread's.</summary>
	static void OnItsOwnThread(Action what)
	{
		Exception? failed = null;

		var thread = new Thread(
			() =>
			{
				try
				{
					what();
				}
				catch (Exception error)
				{
					failed = error;
				}
			},
			64 * 1024 * 1024);

		thread.Start();
		thread.Join();

		if (failed is not null)
			throw failed;
	}
}
