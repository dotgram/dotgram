using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// An immediate store of thirty-two stacks or more keeps a list of the stacks a parse wrote, and empties those alone
/// when the parse is over; the room it holds is one sum, raised where a stack grows.
/// </summary>
public sealed class ListedImmediateStoreTests
{
	const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

	static readonly string[] Types =
	[
		"int", "long", "short", "byte", "sbyte", "uint", "ulong", "ushort", "char", "bool", "float", "double", "decimal", "string",
		"System.Uri", "int[]", "long[]", "string[]", "int?", "long?", "short?", "byte?", "char?", "bool?", "float?", "double?",
		"decimal?", "System.Version", "System.DateTime", "System.TimeSpan", "System.Guid", "System.Text.StringBuilder",
		"System.Collections.Generic.List<int>", "System.Type",
	];

	/// <summary>
	/// One rule per type, each gathering its own stack: a choice that first reads the last type's run and then
	/// refuses it, which leaves values behind in an alternative given up, and a run of each type to follow.
	/// </summary>
	static string Grammar()
	{
		var text = new StringBuilder();

		for (var k = 0; k < Types.Length; k++)
		{
			text.Append($"I{k} : @{Types[k]} = \"{Letter(k)}\" => @(default({Types[k]})!)\n");
			text.Append($"A{k} : @int = xs: I{k}+ & '!' => @(xs.Length)\n");
		}

		text.Append($"Fail : @int = xs: I{Types.Length - 1}+ & 'z' => @(xs.Length)\n");
		text.Append("Start : @int = Fail | " + string.Join(" | ", Enumerable.Range(0, Types.Length).Select(static k => "A" + k)) + "\n");
		text.Append("parse Start\n");

		return text.ToString();
	}

	static char Letter(int k)
	{
		return k < 26 ? (char)('a' + k) : (char)('A' + k - 26);
	}

	[Fact]
	public void A_store_with_many_stacks_comes_back_empty_with_its_room_counted()
	{
		var compiled = GramCompiler.Compile(Grammar(), new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Carrier       = CarrierKind.Immediate,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);

		var assembly = EmittedCode.Compile(Assert.Single(compiled.Sources).Text);
		var owner    = assembly.GetType("Grammar")!;
		var store    = owner.GetNestedType("ImmediateValues_DotGram", Flags)!;
		var rent     = store.GetMethod("Rent", Flags)!;
		var release  = store.GetMethod("Return", Flags)!;

		// The listed form is the one under test.
		Assert.NotNull(store.GetField("Written", Flags));

		void Checked(string input)
		{
			var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

			Assert.True(match.IsSuccess, input);

			// A parse has just returned its store: the next rental is that one, and it is as a new one is.
			var values = rent.Invoke(null, null)!;
			var room   = 0L;

			foreach (var field in store.GetFields(Flags).Where(static field => !field.IsStatic))
			{
				var held = field.GetValue(values);

				if (field.Name.StartsWith("Stack", StringComparison.Ordinal))
				{
					var array = (Array)held!;

					room += array.Length;

					foreach (var one in array)
						Assert.True(one is null || one.Equals(Activator.CreateInstance(one.GetType())), $"{field.Name} holds {one} after \"{input}\"");
				}
				else if (field.Name.StartsWith("Count", StringComparison.Ordinal) || field.Name.StartsWith("High", StringComparison.Ordinal) || field.Name == "WrittenCount")
					Assert.True(Convert.ToInt64(held) == 0, $"{field.Name} is {held} after \"{input}\"");
			}

			Assert.Equal(room, (long)store.GetField("Room", Flags)!.GetValue(values)!);

			release.Invoke(null, [values]);
		}

		// A run of each type; an alternative given up after two values were pushed; a stack grown past its room;
		// and the last stack alone.
		for (var k = 0; k < Types.Length; k++)
			Checked(new string(Letter(k), 3) + "!");

		Checked(new string(Letter(Types.Length - 1), 2) + "!");
		Checked(new string(Letter(5), 40) + "!");
		Checked(new string(Letter(0), 1) + "!");
	}
}
