using System;
using System.Globalization;
using System.IO;

using DotGram.Grammar.Ir;
using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// The shape every tree is held to (<see cref="IrVerifier"/>): each tree the lowering makes of a
/// grammar here keeps it, whatever the lowering was asked, and a tree that breaks a promise is
/// told which one and in which function.
/// </summary>
public sealed class VerifierTests
{
	/// <summary>Every way the tests ask a grammar to be lowered that is meant to read as the grammar does.</summary>
	static readonly (string Name, IrLowering.Options Options)[] Lowerings =
	[
		("as proved",       new IrLowering.Options()),
		("as recorded",     new IrLowering.Options(AsRecorded: true)),
		("all open",        new IrLowering.Options(AllResumable: true)),
		("parts whole",     new IrLowering.Options(KeepsPartsWhole: true)),
		("reopened",        new IrLowering.Options(KeepsPartsWhole: true, ReopensInstead: true)),
		("reopened, said",  new IrLowering.Options(KeepsPartsWhole: true, ReopensInstead: true, AsRecorded: true)),
	];

	static List<string> Faults(string grammar, string name)
	{
		var faults = new List<string>();
		var graph  = Graphs.Of(grammar);

		foreach (var (how, options) in Lowerings)
			foreach (var fault in IrVerifier.Faults(IrLowering.Lower(graph, options)))
				faults.Add($"{name} ({how}): {fault}");

		return faults;
	}

	/// <summary>Every fixture, lowered every way: no tree of them breaks a promise of its shape.</summary>
	[Fact]
	public void EveryTreeAFixtureLowersToIsSound()
	{
		var faults = new List<string>();

		foreach (var (name, fixture) in Cases.Fixtures.DistinctBy(static one => one.Value.Grammar))
			faults.AddRange(Faults(fixture.Grammar, name));

		Assert.True(faults.Count == 0, string.Join("\n", faults.Take(40)));
	}

	/// <summary>Every member of the give-back family, lowered every way.</summary>
	[Fact]
	public void EveryTreeOfTheGiveBackFamilyIsSound()
	{
		var faults = new System.Collections.Concurrent.ConcurrentQueue<string>();

		Parallel.ForEach(GiveBackFamily.Members, new ParallelOptions { MaxDegreeOfParallelism = 4 }, member =>
		{
			foreach (var fault in Faults(member.Grammar, member.Name))
				faults.Enqueue(fault);
		});

		Assert.True(faults.IsEmpty, string.Join("\n", faults.Take(40)));
	}

	/// <summary>
	/// The grammars DotGram.Web ships, each as it is written there: what of them the lowering reads
	/// is sound, and what it does not read is said (<see cref="IrFunction.Complete"/>), which the
	/// verifier holds as well.
	/// </summary>
	[Fact]
	public void EveryTreeOfTheShippedWebGrammarsIsSound()
	{
		var faults = new List<string>();

		foreach (var (name, grammar) in WebGrammars())
			faults.AddRange(Faults(grammar, name));

		Assert.True(faults.Count == 0, string.Join("\n", faults.Take(40)));
	}

	/// <summary>
	/// How much of the grammars DotGram.Web ships the tree holds: every function of every one whole, but
	/// one grammar's, whose two readings of a rule under a setting of its own are not lowered. What a
	/// printer of another language can be asked to print of the library, before any host code is written.
	/// </summary>
	[Fact]
	public void TheShippedWebGrammarsAreHeldWholeButOne()
	{
		var left = new List<string>();
		var read = 0;

		foreach (var (name, grammar) in WebGrammars())
		{
			var program = IrLowering.Lower(Graphs.Of(grammar), new IrLowering.Options(AsRecorded: true));
			var partly  = program.Functions.Count(static one => !one.Complete);

			// A fragment that names what the parser supplies is counted with what is not lowered, and is lowered.
			var kinds = program.UnsupportedKinds
				.Where(static one => !one.Key.StartsWith("a fragment", StringComparison.Ordinal))
				.Select(static one => string.Create(CultureInfo.InvariantCulture, $"{one.Key} {one.Value}"));

			if (partly > 0)
				left.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: {partly} of {program.Functions.Count} ({string.Join(", ", kinds)})"));

			read++;
		}

		Assert.Equal(13, read);
		Assert.Equal(["Rfc8288: 1 of 15 (Reading 2)"], left);
	}

	/// <summary>Every grammar DotGram.Web carries in an attribute, by the name of its file.</summary>
	static IEnumerable<(string Name, string Grammar)> WebGrammars()
	{
		foreach (var file in Directory.GetFiles(Path.Combine(Graphs.Repository, "src", "DotGram.Web"), "Rfc*.cs").Order(StringComparer.Ordinal))
			if (File.ReadAllText(file).Contains("[Gram(\"\"\"", StringComparison.Ordinal))
				yield return (Path.GetFileNameWithoutExtension(file), Graphs.WebGrammar(Path.GetFileName(file)));
	}

	/// <summary>
	/// The lowering that leaves out what a failed alternative or turn puts back — wrong on purpose, what
	/// the rollback contract is shown by — is told of every slot it leaves written.
	/// </summary>
	[Fact]
	public void ATreeThatPutsNothingBackIsTold()
	{
		var faults = IrVerifier.Faults(IrLowering.Lower(Graphs.Of(Grammars.CaptureRollbackChoice), new IrLowering.Options(OmitResets: true)));

		Assert.NotEmpty(faults);
		Assert.All(faults, static fault => Assert.Contains("does not put it back where it fails", fault, StringComparison.Ordinal));
	}

	/// <summary>
	/// One fault a promise, each in a tree written by hand: the verifier names the function and what
	/// is wrong with it, and says nothing of the same tree written right.
	/// </summary>
	[Fact]
	public void WhatATreeBreaksIsToldOfItsFunction()
	{
		var letter = new IrStmt.MatchSet([new CharRange('a', 'z')], false, 0);

		// The tree written right: nothing is said of it.
		Assert.Empty(Told((at, list) => new IrStmt.Scope([at, list], new IrStmt.Block(
		[
			new IrStmt.Assign(at, IrExpr.Position.Instance),
			new IrStmt.Repeat(new IrStmt.Block([letter, new IrStmt.Append(list, new IrExpr.Text(at))]), new IrExpr.Number(0), null, [list], false),
		]))));

		// A slot written outside the scope that declares it.
		Assert.Contains("outside the scope that declares it", One(static (at, _) => new IrStmt.Block(
		[
			new IrStmt.Scope([at], new IrStmt.Assign(at, IrExpr.Position.Instance)),
			new IrStmt.Assign(at, IrExpr.Position.Instance),
		])), StringComparison.Ordinal);

		// A slot declared again inside the scope that declares it, and two slots under one number.
		Assert.Contains("inside a scope that declares it already", One(static (at, _) => new IrStmt.Scope([at], new IrStmt.Scope([at], new IrStmt.Block([])))), StringComparison.Ordinal);
		Assert.Contains("under one number", One(static (at, _) => new IrStmt.Scope([at, new IrSlot(0, "other", IrSlotKind.Value, null)], new IrStmt.Block([]))), StringComparison.Ordinal);

		// A list assigned, and a position added to.
		Assert.Contains("which is added to", One(static (_, list) => new IrStmt.Scope([list], new IrStmt.Assign(list, IrExpr.Position.Instance))), StringComparison.Ordinal);
		Assert.Contains("which is no list", One(static (at, _) => new IrStmt.Scope([at], new IrStmt.Append(at, IrExpr.Position.Instance))), StringComparison.Ordinal);

		// A turn that writes a slot of the function and does not put it back.
		Assert.Contains("a turn writes s1_items and does not put it back", One((at, list) => new IrStmt.Scope([at, list],
			new IrStmt.Repeat(new IrStmt.Block([letter, new IrStmt.Append(list, IrExpr.Position.Instance)]), new IrExpr.Number(0), null, [], false))), StringComparison.Ordinal);

		// A set the program does not hold, and a place that names nothing where it may not.
		Assert.Contains("names the set 7", One(static (_, _) => new IrStmt.MatchEnd(7)), StringComparison.Ordinal);
		Assert.Contains("names the set -2", One(static (_, _) => new IrStmt.MatchEnd(IrStmt.Nothing)), StringComparison.Ordinal);

		// A call of a function the program does not hold.
		Assert.Contains("which is no function of the program", One(static (_, _) => new IrStmt.Call(new IrFunction(9, "Elsewhere"), null, false)), StringComparison.Ordinal);

		// A choice that puts back for fewer alternatives than it has, and a closed one read again.
		Assert.Contains("a choice of 2 puts back for 1", One((_, _) => new IrStmt.Choice([letter, letter], [[]], false)), StringComparison.Ordinal);
		Assert.Contains("a closed choice reads its alternatives again", One((_, _) => new IrStmt.Choice([letter, letter], [[], []], false) { Retries = true }), StringComparison.Ordinal);

		// A choice told apart by the next item that stays open: read by one alternative alone, it has no other to come back to.
		Assert.Contains(
			Told((_, _) => new IrStmt.Replay(new IrStmt.Choice([letter, letter], [[], []], true)
			{
				Dispatch = new IrDispatch([[new CharRange('a', 'm')], [new CharRange('n', 'z')]], 0),
			}), decides: true),
			static fault => fault.Contains("told apart by the next item stays open", StringComparison.Ordinal));

		// A run said by a literal that is not its last.
		Assert.Contains("which is not its last", One(static (_, _) => new IrStmt.MatchText("ab", false, 0) { Run = new IrRun(["ab", "cd"], 0, []) }), StringComparison.Ordinal);

		// A decision the function does not say it leaves, and one it leaves outside any region it is read again in.
		Assert.Contains("can leave a decision on the tape and says it cannot", One((_, _) => new IrStmt.Replay(new IrStmt.Choice([letter, letter], [[], []], true))), StringComparison.Ordinal);
		Assert.Contains("its body is not the region it is read again in", One((_, _) => new IrStmt.Choice([letter, letter], [[], []], true), decides: true), StringComparison.Ordinal);

		// What the tree does not lower, in a function that says it is whole.
		Assert.Contains("says it is whole", One(static (_, _) => new IrStmt.Opaque("a recognizer of the host")), StringComparison.Ordinal);
	}

	/// <summary>The one fault of a tree written by hand that is meant to break one promise.</summary>
	static string One(Func<IrSlot, IrSlot, IrStmt> body, bool decides = false)
	{
		return Assert.Single(Told(body, decides));
	}

	/// <summary>What the verifier says of a function of two slots, a position and a list, whose body is written by hand.</summary>
	static List<string> Told(Func<IrSlot, IrSlot, IrStmt> body, bool decides = false)
	{
		var program  = new IrProgram();
		var function = new IrFunction(0, "Read") { SlotCount = 2, Decides = decides };

		program.Expected.Add("letter");
		program.Functions.Add(function);

		function.Body = body(new IrSlot(0, "at", IrSlotKind.Position, null), new IrSlot(1, "items", IrSlotKind.List, null));

		return IrVerifier.Faults(program);
	}
}
