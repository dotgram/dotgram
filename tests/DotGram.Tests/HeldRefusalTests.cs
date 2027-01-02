using System;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A refusal held apart from the match that answered it (<c>Match&lt;T&gt;.Held_DotGram</c>): what code beside a grammar
/// keeps where it wraps the generated forms and cannot keep their match. Holding it builds nothing; what it says, asked,
/// is what the match's <c>Error</c> says, over every form a publication is read by.
/// </summary>
public sealed class HeldRefusalTests
{
	/// <summary>
	/// Holding a refusal costs the one object that holds it and no text, over a string, from a position, through a
	/// reader and over bytes: the bytes allocated by a reading that holds its refusal exceed those of one that does not
	/// by no more than the object's size. Asking it costs the text, and says what the match says.
	/// </summary>
	[Theory]
	[InlineData("String")]
	[InlineData("Positional")]
	[InlineData("Reader")]
	[InlineData("Stream")]
	[InlineData("Memory")]
	public void A_held_refusal_builds_no_text_until_asked(string form)
	{
		var host = Compiled();

		// Warmed first, so that what the runtime allocates once is not counted against either reading.
		Call(host, "Allocated", form, 0, 50);
		Call(host, "Allocated", form, 1, 50);
		Call(host, "Allocated", form, 2, 50);

		const int Times    = 400;
		const int Attempts = 5;

		var reading = long.MaxValue;
		var holding = long.MaxValue;
		var asking  = long.MaxValue;

		// Each reading keeps the least of several attempts, because a loop can pay once for what is
		// not the reading's: the reader and stream forms rent their buffer from ArrayPool.Shared,
		// which drops the thread's cached array where the machine is short of memory, and the next
		// rent allocates it again, some thousands of bytes. That only ever adds, and may fall in any
		// one loop, so the least attempt is the reading's own cost; what every reading pays is in all.
		for (var attempt = 0; attempt < Attempts; attempt++)
		{
			reading = Math.Min(reading, (long)Call(host, "Allocated", form, 0, Times)!);
			holding = Math.Min(holding, (long)Call(host, "Allocated", form, 1, Times)!);
			asking  = Math.Min(asking, (long)Call(host, "Allocated", form, 2, Times)!);
		}

		var error = (string)Call(host, "Error", form)!;

		// One object of three references a reading, and nothing else.
		Assert.InRange((holding - reading) / Times, 0, 48);

		// The text, built on each ask: at least its characters a reading.
		Assert.True((asking - holding) / Times >= 2 * error.Length, $"asking allocated {(asking - holding) / Times} bytes a reading for '{error}'");
	}

	/// <summary>
	/// What a held refusal says, as <c>Error</c> and as <c>ToString</c>, is what the match it was held from says; a
	/// match that succeeded holds none.
	/// </summary>
	[Theory]
	[InlineData("String")]
	[InlineData("Positional")]
	[InlineData("Reader")]
	[InlineData("Stream")]
	[InlineData("Memory")]
	public void A_held_refusal_says_what_the_match_says(string form)
	{
		var host  = Compiled();
		var said  = (string[])Call(host, "Said", form)!;

		Assert.False(string.IsNullOrEmpty(said[0]));
		Assert.Equal(said[0], said[1]);
		Assert.Equal(said[0], said[2]);
		Assert.True((bool)Call(host, "NoneOnSuccess", form)!);
	}

	/// <summary>
	/// Refusals of different kinds held alike: a window the input runs out in, which nothing named what would have fit
	/// in, and a refusal tied between several things that would have fit.
	/// </summary>
	[Fact]
	public void Every_kind_of_refusal_is_held_alike()
	{
		var host = Compiled();
		var said = (string[])Call(host, "Outside")!;

		Assert.NotEmpty(said[0]);
		Assert.Equal(said[0], said[1]);
		Assert.Equal(said[0], said[2]);
	}

	/// <summary>
	/// The members the tests call the generated class through, written beside it as code that wraps it would be.
	/// </summary>
	const string Members = """

		#nullable enable
		static Match<int[]> Reading(string form, string text)
		{
			switch (form)
			{
				case "String":     return TryAll(text);
				case "Positional": return TryAll(text, 0);
				case "Reader":     return TryAll(new global::System.IO.StringReader(text));
				case "Stream":     return TryAll(new global::System.IO.MemoryStream(global::System.Text.Encoding.ASCII.GetBytes(text)));
				default:           return TryAll(new global::System.ReadOnlyMemory<byte>(global::System.Text.Encoding.ASCII.GetBytes(text)));
			}
		}

		const string Refused = "1bc;de;";

		static object? kept;

		static int said;

		public static long Allocated(string form, int how, int times)
		{
			var before = global::System.GC.GetAllocatedBytesForCurrentThread();

			for (var i = 0; i < times; i++)
			{
				var match = Reading(form, Refused);

				if (how == 1)
					kept = match.Held_DotGram();
				else if (how == 2)
					said += match.Held_DotGram()!.Error.Length;
			}

			return global::System.GC.GetAllocatedBytesForCurrentThread() - before;
		}

		public static string Error(string form)
		{
			return Reading(form, Refused).Error!;
		}

		public static string[] Said(string form)
		{
			var match = Reading(form, Refused);
			var held  = match.Held_DotGram()!;

			return new[] { match.Error!, held.Error, held.ToString() };
		}

		public static bool NoneOnSuccess(string form)
		{
			var match = Reading(form, "abc;de;");

			return match.IsSuccess && match.Held_DotGram() == null;
		}

		public static string[] Outside()
		{
			var match = TryAll("abc;", 1, 2);
			var held  = match.Held_DotGram()!;

			return new[] { match.Error!, held.Error, held.ToString() };
		}
		""";

	/// <summary>
	/// A grammar of rows read over a string, from a position, through a reader and over bytes.
	/// </summary>
	static Type Compiled()
	{
		var result = GramCompiler.Compile("""
			Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)
			Rows : @int[] = Row+
			positional parse Rows as All stream bytes
			""", new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance, BufferedInput = true });

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(Assert.Single(result.Sources).Text, declarationMembers: Members).GetType("Grammar")!;
	}

	static object? Call(Type host, string method, params object?[] arguments)
	{
		try
		{
			return host.GetMethod(method)!.Invoke(null, arguments);
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is not null)
		{
			throw thrown.InnerException;
		}
	}
}
