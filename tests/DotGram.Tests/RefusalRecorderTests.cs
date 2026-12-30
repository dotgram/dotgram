using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;
using DotGram.Language;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The recorder and the renderer every machine will share (<see cref="CSharpEmitter.RefusalsSupport"/>), compiled as a
/// parser carries them, and told what the diagnostic model's reading tells a recorder: what they say is what the model
/// says, at the place it says it, with the outcome it gives.
/// </summary>
/// <remarks>
/// <para>
/// The model makes its records and says what becomes of them by the rule; the recorder is handed the same refusals as
/// they are made, by the places the generator numbers (<see cref="Machine.RefusalPlaces"/>), and works the rule out on
/// its own. What each place names is the model's wording, so that the text held is the rule's and not a difference of
/// spelling between the model and the generator.
/// </para>
/// <para>
/// Held on P0's pinned rows, on a spread of the web package's inputs, and on grammars nobody wrote over every short
/// input. A reading the model cannot interpret is not asked; one with a guard it cannot ask is read taking the guard to
/// hold, which both sides then see alike.
/// </para>
/// </remarks>
[Collection(typeof(RefusalParityTests.WebGraphReaders))]
public sealed class RefusalRecorderTests
{
	/// <summary>What the compiled recorder is driven through: the support's own members, one for one.</summary>
	public interface IRecorder
	{
		long Furthest { get; }

		bool Starved { get; }

		void Record(long at, int place, bool starved);

		int Open();

		void Matched(int scope, long end);

		void Reopen(int scope);

		void Refused(int scope);

		long Mark();

		void Unread(long mark, long at, int place);

		long Look(long at);

		void Looked(long mark, bool held);

		void Quiet(int by);

		void Negative(int by);

		string Message(string rule, string[][] items, byte[] kinds, int[] numbers);
	}

	/// <summary>The support compiled once, at the floor a generated parser compiles at, nested in a host as a parser's is.</summary>
	static readonly Lazy<Type> Compiled = new(static () =>
	{
		const string probe = """
			public sealed class Probe : global::DotGram.Tests.RefusalRecorderTests.IRecorder
			{
				private readonly Refusals_DotGram _refusals;

				public Probe(byte[] kinds) { _refusals = new Refusals_DotGram(kinds, null); }

				public long Furthest { get { return _refusals.Furthest; } }

				public bool Starved { get { return _refusals.Starved; } }

				public void Record(long at, int place, bool starved) { _refusals.Record(at, place, starved); }

				public int Open() { return _refusals.Open(); }

				public void Matched(int scope, long end) { _refusals.Matched(scope, end); }

				public void Reopen(int scope) { _refusals.Reopen(scope); }

				public void Refused(int scope) { _refusals.Refused(scope); }

				public long Mark() { return _refusals.Mark(); }

				public void Unread(long mark, long at, int place) { _refusals.Unread(mark, at, place); }

				public long Look(long at) { return _refusals.Look(at); }

				public void Looked(long mark, bool held) { _refusals.Looked(mark, held); }

				public void Quiet(int by) { _refusals.Quiet += by; }

				public void Negative(int by) { _refusals.Negative += by; }

				public string Message(string rule, string[][] items, byte[] kinds, int[] numbers) { return _refusals.Message(rule, items, kinds, numbers); }
			}
			""";

		var source = "#nullable enable\nnamespace DotGram.Tests.Compiled\n{\npublic sealed partial class Host\n{\n" +
			CSharpEmitter.RefusalsSupport + "\n" + probe + "\n}\n}\n";
		var compilation = CSharpCompilation.Create(
			"DotGram.Tests.Refusals",
			[CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp8))],
			EmittedCode.References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
				.WithWarningLevel(9999));

		using var image = new MemoryStream();

		var emitted  = compilation.Emit(image);
		var problems = emitted.Diagnostics.Where(static one => one.Severity >= DiagnosticSeverity.Warning).ToList();

		if (!emitted.Success || problems.Count > 0)
			throw new InvalidOperationException("the recorder does not compile cleanly at C# 8:\n" + string.Join("\n", problems));

		return Assembly.Load(image.ToArray()).GetType("DotGram.Tests.Compiled.Host+Probe", throwOnError: true)!;
	});

	/// <summary>A recorder of its own, for one reading.</summary>
	/// <summary>A recorder told what each place is, as a parser's tables tell it: whether a call's insides spoke is known by the kinds.</summary>
	static IRecorder Recorder(byte[] kinds)
	{
		return (IRecorder)Activator.CreateInstance(Compiled.Value, [kinds])!;
	}

	/// <summary>What a grammar's places are, and how the model words each, for the renderer.</summary>
	sealed class Wording
	{
		public required RecognitionGraph Graph { get; init; }

		public required RefusalPlaces Places { get; init; }

		public required string[][] Items { get; init; }

		public required byte[] Kinds { get; init; }

		public int[] Numbers(RuleSymbol rule)
		{
			return [.. Places.Numbers[Graph.Publications.First(one => one.Rule.Equals(rule))]];
		}
	}

	static Wording Worded(RecognitionGraph graph)
	{
		var places  = new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings()).RefusalPlaces();
		var lexemes = DiagnosticModel.Lexemes.Of(graph);
		var items   = new string[places.Places.Count][];
		var kinds   = new byte[places.Places.Count];

		foreach (var place in places.Places)
			(items[place.ID], kinds[place.ID]) = Said(place);

		return new Wording { Graph = graph, Places = places, Items = items, Kinds = kinds };

		// As the model words a place where it refuses (DiagnosticModel.Reading), with the kinds the renderer orders by: the
		// places that stand for no node by what they are, the others by their node.
		(string[] Items, byte Kind) Said(RefusalPlace place)
		{
			const byte spacing = 1, guard = 2, words = 4, end = 8;

			switch (place.Kind)
			{
				case RefusalPlaceKind.End when place.Node is null:
					return (["end of input"], end);

				case RefusalPlaceKind.Nameless:
					return ([], 0);

				case RefusalPlaceKind.Words when place.Node is null:
					var published = places.Tops.Single(one => one.Value.ID == place.ID).Key;

					return ([published.OnFail ?? graph.Says[published]], words);
			}

			switch (place.Node)
			{
				case null:
					throw new InvalidOperationException($"a place of kind {place.Kind} stands for no node");

				case Node.Literal literal:
					return ([DiagnosticModel.Display(literal)], DiagnosticModel.Lexemes.Spacing(literal) ? spacing : (byte)0);

				case Node.Element element:
					return ([DiagnosticModel.Display(element)], DiagnosticModel.Lexemes.Spacing(element) ? spacing : (byte)0);

				case Node.Guard written:
					return ([DiagnosticModel.Display(written)], guard);

				case Node.Lookahead(false, var looked) when DiagnosticModel.Lexemes.OneItem(looked):
				case Node.Call({ IsBuiltIn: true, Name: "eof" }, _):
					return (["end of input"], end);

				case Node.Call(var called, _) when lexemes.Empty(called):
					return ([], 0);

				case Node.Call(var called, _) when (called.OnFail ?? (graph.Says.TryGetValue(called, out var said) ? said : null)) is { } spoken:
					return ([spoken], words);

				case Node.Call(var called, _) when lexemes.Reads(called):
					return ([.. lexemes.Names(called)], lexemes.Spaces(called) ? spacing : (byte)0);

				default:
					return ([], 0);
			}
		}
	}

	/// <summary>The model's reading told to a recorder, by the places the generator numbers.</summary>
	sealed class Replay(Wording wording, IRecorder recorder) : DiagnosticModel.ITrace
	{
		/// <summary>How many readings of the trivia the model is inside.</summary>
		int trivia;

		int Place(Node? node)
		{
			if (node is null)
				return 0;

			// The entry's call of a published rule with words of its own is no node of a body: it has a place of its own.
			return wording.Places.Of(wording.Graph, node)?.ID ??
				(node is Node.Call(var published, _) && wording.Places.Tops.TryGetValue(published, out var top) ? top.ID :
				throw new InvalidOperationException($"no publication's walk reaches {node}"));
		}

		public void Record(long at, Node? place, bool starved)
		{
			// Inside the trivia only where the input ran out: a generated reader records nothing else there, the generator
			// having written no record where the trivia is read past.
			if (trivia > 0 && !starved)
				return;

			recorder.Record(at, Place(place), starved);
		}

		public int Open()
		{
			return recorder.Open();
		}

		public void Matched(int scope, long end)
		{
			recorder.Matched(scope, end);
		}

		public void Reopen(int scope)
		{
			recorder.Reopen(scope);
		}

		public void Refused(int scope)
		{
			recorder.Refused(scope);
		}

		public long Mark()
		{
			return recorder.Mark();
		}

		public void Unread(long mark, long at, Node place)
		{
			recorder.Unread(mark, at, Place(place));
		}

		public long Look(long at)
		{
			return recorder.Look(at);
		}

		public void Looked(long mark, bool held)
		{
			recorder.Looked(mark, held);
		}

		public void Quiet(int by)
		{
			recorder.Quiet(by);
		}

		public void Negative(int by)
		{
			recorder.Negative(by);
		}

		public void Trivia(int by)
		{
			trivia += by;
		}
	}

	/// <summary>
	/// One input read by the model with a recorder told as it goes: null where the two say the same, or the model has no
	/// refusal to hold the recorder to; what they said otherwise.
	/// </summary>
	static string? Held(Wording wording, RuleSymbol rule, string input, bool guardsHold)
	{
		var recorder = Recorder(wording.Kinds);

		DiagnosticModel.Answer model;

		try
		{
			model = DiagnosticModel.Read(wording.Graph, rule, input, guardsHold, trace: new Replay(wording, recorder));
		}
		catch (DiagnosticModel.CannotInterpret)
		{
			return null;
		}

		if (model.IsSuccess)
			return null;

		var position = Math.Max(recorder.Furthest, 0);
		var outcome  = recorder.Starved ? DiagnosticModel.Said.Incomplete : DiagnosticModel.Said.NoMatch;
		var message  = recorder.Message(DiagnosticModel.Name(rule), wording.Items, wording.Kinds, wording.Numbers(rule));

		if (position == model.Position && outcome == model.Outcome && message == model.Message)
			return null;

		return $"\"{RefusalParity.Escape(input)}\": the model {model}, the recorder {(outcome == DiagnosticModel.Said.Incomplete ? "starved" : "no")}@{position} {message}";
	}

	public static TheoryData<string> RowNames()
	{
		return new TheoryData<string>(RefusalParityRowsTests.Rows.Keys.Concat(RefusalParityRowsTests.WebRows.Keys));
	}

	/// <summary>Every pinned row, synthetic and of the web package: the recorder says what the row pins, as the model does.</summary>
	[Theory]
	[MemberData(nameof(RowNames))]
	public void The_recorder_says_the_pinned_row(string name)
	{
		string? wrong;

		if (RefusalParityRowsTests.Rows.TryGetValue(name, out var row))
		{
			var wording = Worded(Graph(row.Grammar));

			wrong = Held(wording, RefusalParity.Published(wording.Graph, row.Method), row.Input, guardsHold: false);
		}
		else
		{
			var web     = RefusalParityRowsTests.WebRows[name];
			var wording = WebWording(web.Host.Name);

			wrong = Held(wording, RefusalParity.Published(wording.Graph, web.Method), web.Input, web.GuardsHold);
		}

		Assert.True(wrong is null, wrong);
	}

	/// <summary>A spread of the web package's inputs, every publication: the recorder says what the model says wherever it refuses.</summary>
	[Fact]
	public void The_recorder_says_what_the_model_says_on_the_web_inputs()
	{
		var wrong = new List<string>();
		var held  = 0;

		foreach (var entry in RefusalParity.Web)
		{
			var wording = WebWording(entry.File);
			var rule    = RefusalParity.Published(wording.Graph, entry.Method);

			foreach (var input in RefusalParityCorpus.Spread(RefusalParity.Inputs(entry.Seeds, 5000), 300))
			{
				held++;

				if (Held(wording, rule, input, guardsHold: true) is { } one && wrong.Count < 40)
					wrong.Add($"{entry.File}.{entry.Method} {one}");
			}
		}

		Assert.True(held > 0);
		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	/// <summary>
	/// Grammars nobody wrote, the generator's (<see cref="ReferenceDifferentialTests.Generate"/>), every input of at most five
	/// characters: the recorder says what the model says wherever it refuses.
	/// </summary>
	[Fact]
	public void The_recorder_says_what_the_model_says_on_grammars_nobody_wrote()
	{
		var wrong  = new List<string>();
		var inputs = RefusalParityExhaustive.Inputs(5);
		var held   = 0;
		var worded = 0;

		for (var seed = 1; seed <= 12; seed++)
		{
			var random = new Random(seed * 7919 + 1);

			for (var draw = 1; draw <= 6; draw++)
			{
				var grammar = ReferenceDifferentialTests.Generate(random);

				Wording wording;

				// A grammar the generator draws that does not bind or normalize is drawn past, as the sweep of the machines does.
				try
				{
					wording = Worded(Graph(grammar));
				}
				catch (Exception)
				{
					continue;
				}

				worded++;

				var rule = RefusalParity.Published(wording.Graph, "ParseStart");

				foreach (var input in inputs)
				{
					held++;

					if (Held(wording, rule, input, guardsHold: false) is { } one && wrong.Count < 40)
						wrong.Add($"seed {seed} draw {draw} {one}\n{grammar}");
				}
			}
		}

		TestContext.Current.TestOutputHelper?.WriteLine($"{worded} grammars, {held} readings");

		Assert.True(worded >= 36, $"only {worded} of 72 grammars drawn could be read");
		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	static readonly Dictionary<string, Wording> WebWordings = [];

	static Wording WebWording(string host)
	{
		lock (WebWordings)
		{
			if (!WebWordings.TryGetValue(host, out var wording))
				WebWordings[host] = wording = Worded(RefusalParityTests.WebGraph(host));

			return wording;
		}
	}

	internal static RecognitionGraph Graph(string grammar)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				DotGram.Grammar.Parsing.GramParser.Parse(DotGram.Grammar.Parsing.GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance)).File!));
	}
}
