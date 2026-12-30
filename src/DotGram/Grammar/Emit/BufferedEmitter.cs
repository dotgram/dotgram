using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	static string? ByteRefusal(RecognitionGraph graph, IReadOnlyCollection<RuleSymbol> rules, RuleSymbol root)
	{
		if (Locating(graph))
			return "line and column tracking requires character input";

		foreach (var rule in rules)
		foreach (var node in NodeWalk.Reading(graph.Bodies[rule], graph))
		{
			if (node is Node.Literal literal && (literal.IgnoreCase || literal.Text.Any(c => c > 255)))
				return "byte literals must be case-sensitive values in 0..255";

			var element = node as Node.Element ?? (node as Node.Behind)?.Test;

			if (element is not null && (element.Categories.Count > 0 || element.References.Count > 0 ||
				element.Ranges.Any(range => range.To > 255 && !(range.From == 0 && range.To == char.MaxValue))))
				return "byte sets must use values in 0..255 without Unicode categories or external sets";
		}

		// A type the grammar makes for a rule holds a raw capture as a string, and a raw capture
		// of the byte form is a ReadOnlySpan<byte> that nothing decodes (§6.3): the constructor
		// call written for it did not compile.
		foreach (var rule in rules)
		{
			if (graph.Types.ContainsKey(rule))
				continue;

			foreach (var member in graph.Results[rule])
				if (member.Element is null &&
					(member.Rule is null ||
					!graph.Types.ContainsKey(member.Rule) && (!graph.Results.TryGetValue(member.Rule, out var held) || held.Count == 0)))
				{
					return $"the type made for '{rule.Name}' holds the raw capture '{member.Name}' as a string, and a raw " +
						"capture over bytes is a ReadOnlySpan<byte>; declare the rule's type and build it with '=>'";
				}
		}

		// A string whose pieces are not all its own text is their join (§4.1), and over bytes a piece of the input is bytes
		// that nothing decodes into the characters a built string or a char is made of. Where no one reads the join it is not
		// built: what its pieces build is built all the same.
		var read = ByteValues.Read(graph, root);

		foreach (var rule in rules)
			if (read.Contains(rule) && NodeWalk.Descendants(graph.Bodies[rule]).Any(static node => node is Node.Construct { How: Construction.Join }))
				return $"'{rule.Declaration?.Name ?? rule.Name}' is a string joined from its pieces, and some are not their own text: over bytes a piece of " +
					"the input cannot be joined to a built string or a character without decoding; build the value with '=>'";

		// A rule that takes the value of its operand or collects its operands (§4.1 cases 2 and 3) hands back what
		// it captured, and where that is the raw text of a rule that builds nothing it is the same span.
		foreach (var rule in rules)
		{
			if (!graph.Types.ContainsKey(rule) || !graph.Results.TryGetValue(rule, out var members))
				continue;

			// What the rule builds its value with: every construction, since each route of a rule has one of its own
			// and an operand's captures are the route's. The members are the rule's.
			var built = NodeWalk.Descendants(graph.Bodies[rule])
				.Select(static node => (node as Node.Construct)?.How)
				.Where(static how => how is Construction.Operand or Construction.Sequence)
				.ToList();

			foreach (var member in members)
			{
				if (member.Rule is not null || member.Element is not null || member.IsSequence)
					continue;

				// A capture the author wrote is named as he wrote it; one the compiler made of an operand is
				// told by the operand's rule, the only name the grammar has for it.
				if (built.Any(how => how is Construction.Operand(var captures) && captures.Contains(member.Name)))
				{
					var operand = NodeWalk.Descendants(graph.Bodies[rule])
						.OfType<Node.Capture>()
						.Where(capture => capture.Name == member.Name)
						.Select(static capture => capture.Body as Node.Call)
						.FirstOrDefault(static call => call is not null);

					return $"'{rule.Name}' hands back the text of '{operand?.Rule.Name ?? "an operand"}' as its value, and the text of a rule " +
						"over bytes is a ReadOnlySpan<byte> that nothing decodes; build the value with a '=>'";
				}

				if (built.Any(how => how is Construction.Sequence(var collected) && (collected is null || collected.Contains(member.Name))))
					return $"'{rule.Name}' collects the raw capture '{member.Name}' with what it gathers, and a raw capture " +
						"over bytes is a ReadOnlySpan<byte> that nothing decodes; build the value with a '=>'";
			}
		}

		// An array that would hold a piece of the input and a string or a character a rule builds.
		if (ByteValues.Mixed(graph, rules) is var (array, textCall, builtCall, character))
		{
			return $"'{array.Declaration?.Name ?? array.Name}' collects into one array a piece of the input, from " +
				$"'{textCall.Declaration?.Name ?? textCall.Name}', and a built {(character ? "character" : "string")}, from " +
				$"'{builtCall.Declaration?.Name ?? builtCall.Name}': over bytes the two are not one element type without decoding; " +
				"build the elements with '=>'";
		}

		// The same, written out: a rule declared a string whose `=>` is a raw capture or the text it
		// matched and nothing else, `=> @(t)`, hands the span itself back as the string, and nothing
		// decodes it (§6.3). What the C# makes of a span otherwise is the C#'s to say; this one is
		// certain, and was CS0029 in the byte form of a grammar every other form compiles.
		var asBytes = ByteValues.Of(graph);

		// A rule the compiler made to give a part its text is no construction of the author's: what reads it is told above.
		foreach (var rule in rules)
			if (!asBytes.ContainsKey(rule) && !graph.Made.Contains(rule) && graph.Types.TryGetValue(rule, out var type) && type is "string" or "System.String" or "global::System.String")
				foreach (var node in NodeWalk.Descendants(graph.Bodies[rule]))
					if (node is Node.Construct(var built, Construction.Expression { Text: var text }) &&
						(text.Trim() == ByteValues.MatchedText ? "parserText" : Bare(text)) is { } name &&
						(name == "parserText" || RawCapture(built, name, graph)))
					{
						return $"'{rule.Name}' builds its string with '=> @({(text.Trim() == ByteValues.MatchedText ? ByteValues.MatchedText : name)})', and over bytes '{name}' is a " +
							"ReadOnlySpan<byte> that nothing decodes; build the string with a method the host declares " +
							"for each input (one over ReadOnlySpan<byte>, one over the characters)";
					}

		return null;

		// The one identifier an expression is, its brackets aside.
		static string? Bare(string text)
		{
			var name = text.Trim();

			while (name.Length > 1 && name[0] == '(' && name[^1] == ')')
				name = name.Substring(1, name.Length - 2).Trim();

			return name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(static one => char.IsLetterOrDigit(one) || one == '_')
				? name
				: null;
		}

		// Whether the name is a capture of text in what was built: of no rule that builds a value.
		static bool RawCapture(Node built, string name, RecognitionGraph graph)
		{
			foreach (var node in NodeWalk.Descendants(built))
				if (node is Node.Capture(var captured, var body) && captured == name)
					return CaptureLayout.ValuedCall(body, rule => graph.BuildsValue(rule)) is null;

			return false;
		}
	}

	// One storage algorithm, specialized while generating the source. The resulting
	// parsers use concrete arrays and block reads; they share no runtime input interface.
	static string BufferedByteClass()
	{
		return BufferedTextClass
		.Replace("BufferedText_DotGram", "BufferedBytes_DotGram")
		.Replace("global::System.IO.TextReader", "global::System.IO.Stream")
		.Replace("IParserInputSource_DotGram<char>", "IParserInputSource_DotGram<byte>")
		.Replace("char[]", "byte[]")
		.Replace("ArrayPool<char>", "ArrayPool<byte>")
		.Replace("Array.Empty<char>", "Array.Empty<byte>")
		.Replace("new char[", "new byte[")
		.Replace("out char value", "out byte value")
		.Replace("public char Get", "public byte Get")
		.Replace("char stop", "byte stop")
		.Replace(" retained characters;", " retained bytes;")
		.Replace("private bool _ended;", "private bool _ended;\n\t// The caller's own array, read in place (D7): never given to the pool.\n\tprivate bool _borrowed;")
		.Replace("if (_buffer.Length <= KeptLength)", "if (!_borrowed && _buffer.Length <= KeptLength)")
		.Replace("public void Dispose()", "public BufferedBytes_DotGram(global::System.ReadOnlyMemory<byte> input)\n\t{\n\t\t_input = null!;\n\t\t_limit = int.MaxValue;\n\t\tif (global::System.Runtime.InteropServices.MemoryMarshal.TryGetArray(input, out global::System.ArraySegment<byte> held) && held.Array != null)\n\t\t{\n\t\t\t// Positions count from the segment's start; the array is indexed from its own.\n\t\t\t_buffer = held.Array;\n\t\t\t_start = -held.Offset;\n\t\t}\n\t\telse\n\t\t{\n\t\t\t// Memory that is not an array is copied once, and that copy is still the caller's to keep.\n\t\t\t_buffer = input.ToArray();\n\t\t}\n\t\t_count = input.Length;\n\t\t_capacity = input.Length;\n\t\t_ended = true;\n\t\t_borrowed = true;\n\t}\n\n\tpublic void Dispose()")
		.Replace("ReadOnlySpan<char>", "ReadOnlySpan<byte>")
		.Replace("public bool Peek(int position, out byte value)", """
			// Compares where it stands and hands back nothing into the buffer (Machine.Cut).
			public bool Matches(int position, string literal)
			{
				if (!Ensure(position, literal.Length)) return false;
				for (var i = 0; i < literal.Length; i++)
					if (_buffer[position - _start + i] != literal[i]) return false;
				return true;
			}

			public bool Peek(int position, out byte value)
			""");
	}

	/// <summary>
	/// Why the byte form of a publication cannot hand over what its contract says, or null where it can.
	/// </summary>
	/// <remarks>
	/// A rule whose value is the text it matched is that text as bytes over bytes (<see cref="ByteValues"/>):
	/// <c>byte[]</c> where the string forms hand over a <c>string</c>. A contract the string forms fit — a
	/// <c>yield</c>'s element type above all, which the collection's <c>@string[]</c> makes <c>string</c> —
	/// may not hold that, and the byte form was written all the same, as an assignment the host's build
	/// refused (CS0029) with nothing said where the publication is. The bytes are not decoded into text:
	/// they are not known to be text.
	/// </remarks>
	static string? ByteContractRefusal(RecognitionGraph graph, Publication publication)
	{
		if (publication.ResultType is not { } contract)
			return null;

		// A yield hands over the element, which a recovering one reads through the step it is made into.
		var rule = publication.Kind == PublishKind.Yield && publication.YieldRecovery
			? NodeWalk.Descendants(graph.Bodies[publication.Rule]).OfType<Node.Call>().Select(static call => call.Rule).FirstOrDefault()
			: publication.Rule;

		if (rule is null || !ByteValues.Of(graph).TryGetValue(rule, out var held))
			return null;

		var wanted = publication.Kind == PublishKind.Yield || !contract.IsSequence ? contract.Element : contract.Element + "[]";

		if (GrammarNormalizer.PublicationFits(graph.Language, held, wanted, publication.DeclaredIn))
			return null;

		return publication.Kind == PublishKind.Yield
			? $"The byte input form of '{publication.MethodName}' yields each '{rule.Name}' as the bytes it matched ({held}), " +
				$"which is not assignable to the element type '{wanted}'. Yield a type both forms fit, or build the element with '=>'."
			: $"The byte input form of '{publication.MethodName}' returns '{rule.Name}' as the bytes it matched ({held}), " +
				$"which is not assignable to the publication type '{wanted}'. Use a type both forms fit, or build the value with '=>'.";
	}

	static string BufferedMethod(Publication publication, bool bytes = false, bool inPlace = false)
	{
		return Named("Buf" + (bytes ? "Bytes" : "") + (inPlace ? "Memory" : ""), publication.MethodName);
	}

	/// <param name="basis">
	/// What every machine of the file is built on (<see cref="MachineSettings"/>); a buffered
	/// machine is that with the rules it reads and the buffer it reads them over.
	/// </param>
	static void AddBufferedMachines(
		RecognitionGraph graph, ResultTypes results, List<Candidate> machines, GramCompilerOptions options,
		MachineSettings basis, bool overKinds, ICollection<GramDiagnostic>? diagnostics)
	{
		var requested     = options.BufferedInput;
		var byteRequested = options.BufferedBytes;
		var hostUnseen    = options.SymbolResolver is UnseenHostSymbolResolver;

		// A buffered machine chooses its carrier as the file's machines do, by the same gates:
		// made without them it read on the tape whatever those said.
		if (!requested && !byteRequested && !graph.Publications.Any(one => one.BufferedInput || one.BufferedBytes))
			return;

		var added = new List<Candidate>();

		// A buffered reading records as it reads, once, as it always did; but its machine is written with the doors
		// a quiet reading shuts (Machine.KeepsDoors), which a reading that records goes through from the start
		// (Failure.Doors is 0 on a fresh failure). With none written, a reading of a buffer said less than the
		// string said of the same input: a repetition that could not begin where it stood was passed over in
		// silence, and an input refused there named only the end of the input. Read quietly first and again where
		// refused, as a string is, it said the same at twice the cost of a refusal, which over a buffer is a whole
		// second reading of the input. A find's tries, whose failures nothing reads, still go through them shut.
		var quietly = ReadsQuietlyFirst(graph);

		foreach (var publication in graph.Publications)
		for (var form = 0; form < 2; form++)
		{
			var bytes = form == 1;

			if (bytes ? !byteRequested && !publication.BufferedBytes : !requested && !publication.BufferedInput)
				continue;

			var rules = Reaches(graph, publication.Rule);

			// A recovery's synchronization is read as the body is, and a recognizer of the host there
			// wants the whole input as much: the walk that reads both (`recover @M`).
			// Not where the resolver cannot see the host (UnseenHostSymbolResolver): a recognizer it
			// says reads a span may take the input view for all it knows, and the build says which.
			// Only this reason is left to the build; the rest are the grammar's own.
			var why = overKinds ? "token-kind input is not supported by this form yet" :
				!hostUnseen && rules.Any(rule => NodeWalk.Reading(graph.Bodies[rule], graph).Any(node => node is Node.External { UsesInputView: false }))
					? "external recognizers require contiguous input" : null;

			if (why is null && bytes)
				why = ByteRefusal(graph, rules, publication.Rule);

			// What the byte form hands over that its contract, written over characters, cannot hold: refused
			// where it is published, rather than written as code the host's build refuses.
			if (why is null && bytes && ByteContractRefusal(graph, publication) is { } contradicted)
			{
				diagnostics?.Add(new GramDiagnostic(GrammarNormalizer.PublicationTypeMismatch, contradicted,
					publication.ResultType!.At.Position, publication.ResultType.At.Length, GramSeverity.Error));

				continue;
			}

			// Named after the publication, which no other has the name of, and told from a group's machine
			// by its variant.
			var      tag = new MachineTag(bytes ? "BufBytes" : "Buf", publication.MethodName);
			Machine? machine = null;

			// Compile before emission so unsupported source-dependent factories cannot leave
			// an apparently usable public entry point in the generated file.
			if (why is null)
			{
				var settings = basis with
				{
					Only             = rules,
					Tag              = tag,
					BufferedInput    = true,
					BufferedBytes    = bytes,
					BufferedFind     = publication.Kind != PublishKind.Parse,
					DeferCompilation = true,
					Quiets           = quietly,
				};

				machine = new Machine(graph, results, settings);

				// A reading that lets the buffer go as it reads cannot read it again: it records the
				// first time.
				if (quietly && machine.CanReleaseBuffered)
					machine = new Machine(graph, results, settings with { Quiets = false });

				if (machine.UsesInput)
					why = "parserInput requires the complete input string";
			}
			if (why is not null)
			{
				diagnostics?.Add(new GramDiagnostic(GramCompiler.BufferedUnsupported,
					$"Cannot generate buffered input for '{publication.MethodName}': {why}.",
					publication.At.Position, publication.At.Length, GramSeverity.Error));
				continue;
			}

			// Read by methods where the string form is, over the buffer instead of a span
			// (docs/internal/design/fix-reader-buffered-2026-09-18.md): the same reader, asking the buffer
			// through the machine's helpers. Only there, so that the two forms of one publication
			// are one rendering and answer alike to the character — a refusal inside a literal is
			// placed where the literal began by the reader and where it broke off by the engine.
			// Not where the engine proves it can let the buffer go as it reads, which the reader
			// does not do yet; nor where a reading can reach itself and would hand its input to
			// another thread, which a buffer does not go with (GRAM5014). An external recognizer
			// reading the input through its view may make the buffer fetch more under the reader,
			// which is safe because nothing is let go here and the reader holds positions, never
			// spans, across anything that can fetch (the contract at BufferedText.Fill).
			// A yield has no string form to follow: it is read by methods where its own machine can
			// be, the step being one turn of the reader (EmitYieldStep).
			var methods  = publication.Kind == PublishKind.Parse &&
					machines.Exists(one => one.Direct && one.Publications.Contains(publication)) ||
				publication.Kind == PublishKind.Yield && options.Direct;
			var readable = methods && machine!.CanDirect([publication]) && !machine.CanReleaseBuffered;
			var direct   = readable && !machine!.Probes;

			// The one reason a publication read by methods over a string is read by the engine
			// over a buffer that is a limit of this compiler rather than a choice, said as such.
			if (readable && !direct)
				diagnostics?.Add(new GramDiagnostic(GramCompiler.BufferedOnEngine,
					$"'{publication.MethodName}' over a {(bytes ? "stream" : "reader")} is read by the engine, where over a " +
					"string it is read by methods: a rule it reaches can reach itself, and a reading that deep goes " +
					"on in another thread with the whole input, which a buffer cannot hand over.",
					publication.At.Position, publication.At.Length, GramSeverity.Info));

			// Why it is read as it is, for the plan: a buffer is never flat, and what kept the reader off it.
			var reason = "it reads a buffer, which the flat machine does not" + (
				direct    ? "" :
				!methods  ? ", and the publication is not read by methods over a string" :
				!readable ? machine!.Refusal is var (_, refused)
					? $", and it cannot be read by methods because {refused}"
					: ", and the engine lets the buffer go as it reads" :
				", and a rule it reaches can reach itself, which goes on in another thread with the whole input");

			added.Add(new Candidate(machine!, [publication], tag.Named("Recognize"), tag, false, direct, Reason: reason));

			// Bytes the caller holds whole are read by methods where the string is, even where the
			// stream is not. What keeps a stream on the engine is what a stream does: an external
			// recognizer reading through its view may make the buffer fetch more under the reader,
			// and the engine lets the window go as it reads. Bytes held whole do neither — the view
			// the engine hands an external is handed it here too, and never fetches — so they get a
			// machine of their own, and the stream keeps what it proves (fix-reader, byte[] in
			// place, A).
			if (bytes && !direct && publication.Kind == PublishKind.Parse &&
				machines.Exists(one => one.Direct && one.Publications.Contains(publication)))
			{
				var memoryTag = tag with { Variant = tag.Variant + "Memory" };
				var memory = new Machine(graph, results, basis with
				{
					Only             = rules,
					Tag              = memoryTag,
					BufferedInput    = true,
					BufferedBytes    = true,
					InPlace          = true,
					DeferCompilation = true,
					Quiets           = quietly,
				});

				if (memory.CanDirect([publication]) && !memory.Probes)
				{
					machine!.MemoryElsewhere = true;
					added.Add(new Candidate(
						memory, [publication], memoryTag.Named("Recognize"), memoryTag, false, true,
						Reason: "it reads bytes held whole, which the flat machine does not"));
				}
			}
		}
		// Keep single-rule release proofs and small parsers independent. Large,
		// substantially overlapping readers may share states within one input form.
		var reached = added.ToDictionary(compiled => compiled, compiled => Reaches(graph, compiled.Publications[0].Rule));

		for (var host = 0; host < added.Count; host++)
		{
			var owner = added[host];
			var rules = new HashSet<RuleSymbol>(reached[owner]);

			if (owner.Direct || !Large(rules))
				continue;

			var publications = owner.Publications.ToList();
			var guests       = new List<int>();

			for (var guest = host + 1; guest < added.Count; guest++)
			{
				var candidate = added[guest];
				var other     = reached[candidate];

				if (candidate.Direct || candidate.Machine.BufferedBytes != owner.Machine.BufferedBytes ||
					candidate.Machine.UsesContext != owner.Machine.UsesContext || !Large(other) ||
					rules.Count(other.Contains) * 10 < Math.Max(rules.Count, other.Count) * 9)
					continue;

				rules.       UnionWith(other);
				publications.AddRange(candidate.Publications);
				guests.      Add(guest);
			}

			if (guests.Count == 0)
				continue;

			var shared = new Machine(graph, results, basis with
			{
				Only             = graph.Rules.Where(rules.Contains).ToArray(),
				Tag              = owner.Tag,
				BufferedInput    = true,
				BufferedBytes    = owner.Machine.BufferedBytes,
				BufferedFind     = publications.Any(one => one.Kind != PublishKind.Parse),
				DeferCompilation = true,
				Quiets           = owner.Machine.Quiets && guests.TrueForAll(guest => added[guest].Machine.Quiets),
			});

			added[host] = owner with { Machine = shared, Publications = publications };

			for (var guest = guests.Count - 1; guest >= 0; guest--)
				added.RemoveAt(guests[guest]);
		}

		foreach (var compiled in added)
		{
			compiled.Machine.CompileRules();

			if (!compiled.Direct)
				foreach (var publication in compiled.Publications)
					compiled.Machine.Register(publication.Rule, whole: publication.Kind == PublishKind.Parse);

			machines.Add(compiled);
		}

		bool Large(IReadOnlyCollection<RuleSymbol> rules)
		{
			return rules.Count > 1 && rules.SelectMany(rule => NodeWalk.Descendants(graph.Bodies[rule]))
				.Take(128).Count() == 128;
		}
	}

	static void EmitBufferedPublication(
		Writer file, RecognitionGraph graph, ResultTypes results, Compiled compiled, Publication publication,
		TraceTables? tracing)
	{
		if (!compiled.Machine.BufferedBytes)
		{
			EmitBufferedForm(file, graph, results, compiled, publication, "global::System.IO.TextReader", buffered: true, tracing);

			return;
		}

		// The machine for bytes held whole writes those entries and nothing else; the stream's
		// then writes only its own (InPlace, MemoryElsewhere).
		if (!compiled.Machine.InPlace)
			EmitBufferedForm(file, graph, results, compiled, publication, "global::System.IO.Stream", buffered: true, tracing);

		if (compiled.Machine.MemoryElsewhere)
			return;

		// Bytes the caller already holds are read by the same machine over the array itself:
		// one fill that is the whole input, and the end known at once (D7). No buffer to size,
		// so no buffer parameters.
		EmitBufferedForm(file, graph, results, compiled, publication, "global::System.ReadOnlyMemory<byte>", buffered: false, tracing);
	}

	/// <param name="tracing">
	/// Where the build traces, what it numbers events by: each reading is then told to the sink —
	/// the one set where the call is made, a lazy form's included — with no text to show, as the
	/// input is never held whole.
	/// </param>
	static void EmitBufferedForm(
		Writer file, RecognitionGraph graph, ResultTypes results, Compiled compiled, Publication publication,
		string inputType, bool buffered, TraceTables? tracing)
	{
		var machine    = compiled.Machine;
		var bytes      = machine.BufferedBytes;
		var type       = (bytes ? results.ForBytes() : results).QualifiedOf(publication.Rule);
		var parameters = buffered ? ", int? initialBufferSize = null, int? maxBufferedInputLength = null" : "";
		// The forms that take the limits of one call (LimitedOf), which the public ones call: what they hold the
		// input to where the call passes no maxBufferedInputLength, and what a reader that probes the stack begins with.
		var limited    = LimitedOf(publication, tries: false);
		var tries      = LimitedOf(publication, tries: true);
		var probes     = compiled.Direct && machine.Probes && limited is not null;
		var limits     = limited is null ? "" : "limits, ";
		var construct  = buffered ? $"(input, initialBufferSize ?? DefaultInitialBufferSize, maxBufferedInputLength ?? {LimitsRead(limited)}.MaxBufferedInputLength)" : "(input)";
		var forward    = buffered ? ", initialBufferSize, maxBufferedInputLength" : "";
		var value      = publication.ResultType is { } contract ? contract.Element + (contract.IsSequence ? "[]" : "") : type ?? (bytes ? "byte[]" : "string");
		var match      = $"{MatchType}<{value}>";
		var method     = publication.MethodName;
		// What the author called the rule, which is what its documentation names — not the name a
		// publication carrying `with (...)` gave the clone it reads.
		var name       = publication.Rule.Declaration?.Name ?? publication.Rule.Name;
		var context    = machine.UsesContext ? $", {graph.Context} context" : "";
		var hands      = (graph.Climbing.ContainsKey(publication.Rule) ? ", 0" : "") +
			", ref failure" + (type is null ? "" : ", out var value") +
			(machine.UsesContext ? ", context" : "") +
			(machine.UsesReading ? $", {publication.Reading}" : "") +
			(machine.UsesLocating ? ", -1" : "");

		if (!buffered)
		{
			// A byte[] is the same bytes, handed over; checked for null first, because the
			// conversion to memory would quietly make an empty input of it: by the form, and here
			// where there is no form around it.
			var passed = "new global::System.ReadOnlyMemory<byte>(input)" + (machine.UsesContext ? ", context" : "");
			var held   = "new global::System.ReadOnlyMemory<byte>(input ?? throw new global::System.ArgumentNullException(nameof(input)))" +
				(machine.UsesContext ? ", context" : "");

			// Called through the class: the parameter is `input`, and so may the publication be.
			void Forward(string returns, string name, string? limitedName)
			{
				file.Line("/// <summary>The same, over bytes the caller already holds.</summary>");

				if (limitedName is null)
				{
					file.Line($"{AccessOf(publication)} static {returns} {name}(byte[] input{context}) => {results.MemberOf(name)}({held});");

					return;
				}

				using (Form(file, publication, returns, name, $"byte[] input{context}", limitedName, reads: true))
					file.Line($"return {results.MemberOf(limitedName)}(limits, {passed});");
			}

			if (publication.Kind == PublishKind.Yield)
				Forward($"global::System.Collections.Generic.IEnumerable<{publication.ResultType!.Element}>", method, limited);
			else if (publication.Kind == PublishKind.Find)
				Forward($"global::System.Collections.Generic.IEnumerable<{match}>", method, limited);
			else
			{
				Forward(match, "Try" + method, tries);
				Forward(value, method, limited);
			}
		}
		// A buffered lazy overload is not the iterator itself. An iterator keeps each parameter
		// twice, so int? made its object 16 bytes larger a call (measured, D9), and a check made
		// inside it waits for the first MoveNext. The overload resolves the defaults and checks
		// its arguments at the call, then hands plain ints to a private iterator.
		var lazyConstruct = buffered ? "(input, initialBufferSize, maxBufferedInputLength)" : construct;

		// The iterator is handed the limits only where its reader reads them: a parameter is a field of the
		// iterator, twice.
		var iterated  = probes ? "ParserLimits? limits, " : "";
		var iterating = probes ? "limits, " : "";

		// Where the build traces, the sink set where the call is made, handed to the iterator: its
		// body runs at the first MoveNext, by when the scope may be gone.
		var traced         = tracing is null ? "" : ", GramTrace? trace";
		var tracedArgument = tracing is null ? "" : ", Tracing_DotGram.Value";
		var machineKind    = compiled.Direct ? "methods" : "engine";

		// Where the reader says refusals by the rule (Machine.SaysByRule), a reading that records carries a recorder,
		// and a refusal says what it holds at the furthest place. The elements of one enumeration take turns with one
		// recorder, made new for each (`refusals`, declared before the first).
		var said     = compiled.Direct && machine.SaysByRule
			? $"Said_DotGram(failure.Refusals, failure.Position, {machine.SaidPlaces.IndexOf(publication)}, starved)"
			: null;
		var recorder = said is null ? "" : $"Refusals = {SaidTables.Tables}.Recorder({machine.SaidPlaces.IndexOf(publication)})";
		var renewed  = said is null ? "" : $"Refusals = refusals.Reset({machine.SaidPlaces.IndexOf(publication)})";

		IDisposable Lazily(string returns)
		{
			var iterator = Named("Iterate", method);

			if (!buffered && tracing is null)
				return Form(file, publication, returns, method, $"{inputType} input{context}", limited, probes, lazy: true);

			if (!buffered)
			{
				file.Line($"/// <summary>Reads <c>{name}</c> from bytes the caller already holds, one at a time as they are asked for.</summary>");

				using (Form(file, publication, returns, method, $"{inputType} input{context}", limited, probes))
					file.Line($"return {iterator}({iterating}input{(machine.UsesContext ? ", context" : "")}{tracedArgument});");

				return file.Block($"private static {returns} {iterator}({iterated}{inputType} input{context}{traced})");
			}

			// The overload the caller sees, in front of the iterator: what it says is what the
			// iterator would have said, and the iterator is private.
			file.Line($"/// <summary>Reads <c>{name}</c> from the input, one at a time as they are asked for.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// The input is the caller's and is left open. It is read through a buffer of");
			file.Line("/// <paramref name=\"initialBufferSize\"/>, holding no more than <paramref name=\"maxBufferedInputLength\"/>");
			file.Line($"/// at once, so what is held is what is being read and not the input ({Section63}).");
			file.Line("/// Stopping early leaves whatever was read ahead in that buffer.");
			file.Line("/// </remarks>");

			using (Form(file, publication, returns, method, $"{inputType} input{context}{parameters}", limited, reads: true))
			{
				file.Line("var capacity = initialBufferSize ?? DefaultInitialBufferSize;");
				file.Line($"var limit = maxBufferedInputLength ?? {LimitsRead(limited)}.MaxBufferedInputLength;");
				file.Line("if (capacity <= 0) throw new global::System.ArgumentOutOfRangeException(nameof(initialBufferSize));");
				file.Line("if (limit <= 0) throw new global::System.ArgumentOutOfRangeException(nameof(maxBufferedInputLength));");
				file.Line($"return {iterator}({iterating}input{(machine.UsesContext ? ", context" : "")}, capacity, limit{tracedArgument});");
			}

			return file.Block($"private static {returns} {iterator}({iterated}{inputType} input{context}, int initialBufferSize, int maxBufferedInputLength{traced})");
		}

		// One reading of the input, told to the sink where the build traces: `end` declared, and
		// the value where the call hands one out.
		void Reads(string call, bool finding, string start, string? sink)
		{
			if (tracing is null)
			{
				file.Line($"var end = {call};");

				return;
			}

			file.Line(TraceBegin("read", name, start, machineKind, "null", null, finding, sink ?? "Tracing_DotGram.Value"));
			TracedRead(file, call, type, declare: true, sink);
		}

		// What a reading's failure starts as: quiet where nothing reads it (a find's tries), with the call's
		// limits where the reader probes the stack. A reading that answers records as it reads, its doors open
		// from the start (Failure.Doors): it is read once, and says what a string's reading that records says.
		string Fresh(bool quiet, bool yields = false)
		{
			var limits = probes ? "Limits = limits" : "";

			if (quiet && machine.Quiets)
				return $"new {FailureType} {{ Quiet = true{(probes ? ", " : "")}{limits} }}";

			// A try of a find says no refusal, and records nothing where its machine cannot read quietly either.
			if (said is not null && !quiet)
				return $"new {FailureType} {{ {(probes ? limits + ", " : "")}{(yields ? renewed : recorder)} }}";

			return probes ? $"new {FailureType} {{ {limits} }}" : $"new {FailureType}()";
		}

		if (publication.Kind == PublishKind.Yield)
		{
			file.Line("/// <summary>Lazily parses consecutive buffered elements; leaves input open.</summary>");

			using (Lazily($"global::System.Collections.Generic.IEnumerable<{publication.ResultType!.Element}>"))
			{
				file.Line($"using var text = new {(bytes ? "BufferedBytes_DotGram" : "BufferedText_DotGram")}{lazyConstruct};");
				file.Line("var start = 0;");

				if (publication.YieldRecovery)
					file.Line("var ordinal = 0;");

				if (said is not null)
					file.Line($"var refusals = {SaidTables.Tables}.Recorder({machine.SaidPlaces.IndexOf(publication)});");

				// A collection that must hold an element reads one even from empty input, and so is
				// refused there as its parse is, by what the element wanted.
				using (file.Block(publication.YieldMinimum > 0
					? "while (text.Peek(start, out _) || start == 0)"
					: "while (text.Peek(start, out _))"))
				{
					// An element is read quietly, with the doors shut, and read again recording only where it was refused:
					// what an element costs is what it cost before any door was written, and a refusal costs the element
					// read again, from where it began, which the buffer still holds. Not where it recovers, nor in a trace
					// build, whose readings are told to the sink as they were.
					var quietly = machine.Quiets && !publication.YieldRecovery && tracing is null;

					file.Line(publication.YieldRecovery
						? $"var failure = new {FailureType}()" + (probes ? " { Limits = limits, RecoveryOrdinal = ordinal++ };" : " { RecoveryOrdinal = ordinal++ };")
						: $"var failure = {Fresh(quiet: quietly, yields: true)};");
					Reads($"{BufferedMethod(publication, bytes, machine.InPlace)}(text, start{hands})", false, "start", "trace");

					if (quietly)
					{
						using (file.Block("if (end <= start)"))
						{
							var fields = new List<string>();

							if (probes)
								fields.Add("Limits = failure.Limits");

							if (machine.ReplaysUnasked)
								fields.Add("Unasked = true");

							fields.Add("Doors = failure.Position");

							// Nothing behind where the quiet reading got is recorded: this reading gets there too.
							if (said is not null)
								fields.Add(renewed.Substring(0, renewed.Length - 1) + ", failure.Position)");

							file.Line($"failure = new {FailureType} {{ {string.Join(", ", fields)} }};");
							file.Line($"end = {BufferedMethod(publication, bytes, machine.InPlace)}(text, start{hands.Replace("out var ", "out ")});");
						}

						file.Line();
					}

					// What the parse of the whole collection says there, as the forms over a string say it,
					// starved where the Try form below is: more input could still have fit where it stopped.
					using (file.Block("if (end <= start)"))
						ThrowElementRefusal(
							file, name,
							machine.ReadsRecovery && !machine.InPlace
								? "failure.OutOfInput == failure.Position + 1 || failure.Position >= text.End && !text.Peek(failure.Position, out _)"
								: "failure.OutOfInput == failure.Position + 1 || !text.Peek(failure.Position, out _)",
							"failure.Position.ToString(global::System.Globalization.CultureInfo.InvariantCulture)",
							publication.YieldMinimum > 0 ? "start > 0" : null,
							tracing is null ? "Handed_DotGram" : "Tied_DotGram", sink: tracing is null ? null : "trace",
							ElementNamed(machine, publication), said is null ? null : $"{said}?.Invoke()");

					file.Line(publication.YieldBatch ? "foreach (var item in value) yield return item;" : "yield return value;");
					file.Line("start = end;");

					// What an element read is let go once it is handed back, a line or a column
					// asked for or not: the buffer counts line breaks as it lets them go (Located).
					// Only a look behind reads back past where an element began. A binding does not:
					// it is read in the rule that bound it, which the element has finished.
					if (!Reaches(graph, publication.Rule).Any(rule =>
						NodeWalk.Reading(graph.Bodies[rule], graph).Any(node => node is Node.Behind)))
						file.Line("text.ReleaseBefore(start);");
				}
			}

			return;
		}

		if (publication.Kind == PublishKind.Find)
		{
			// Each try is a reading of its own, and a binding is read where it was bound, inside
			// one: only a look behind reads back past where a try began.
			var retain = Reaches(graph, publication.Rule).Any(rule =>
				NodeWalk.Reading(graph.Bodies[rule], graph).Any(node => node is Node.Behind));

			file.Line("/// <summary>Lazily finds occurrences through a reusable buffer; leaves input open.</summary>");

			using (Lazily($"global::System.Collections.Generic.IEnumerable<{match}>"))
			{
				file.Line($"using var text = new {(bytes ? "BufferedBytes_DotGram" : "BufferedText_DotGram")}{lazyConstruct};");
				file.Line("var start = 0;");

				using (file.Block("while (true)"))
				{
					file.Line($"var failure = {Fresh(quiet: true)};");
					Reads($"{BufferedMethod(publication, bytes, machine.InPlace)}(text, start{hands})", true, "start", "trace");

					using (file.Block("if (end >= 0)"))
						file.Line($"yield return {match}.Success({(type is null ? bytes ? "text.Slice(start, end - start).ToArray()" : "text.Slice(start, end - start).ToString()" : "value")}, start, end - start);");

					file.Line("if (end <= start && !text.Peek(start, out _)) yield break;");
					file.Line("start = end > start ? end : checked(start + 1);");

					if (!retain)
						file.Line("text.ReleaseBefore(start);");
				}
			}
			return;
		}

		file.Line("/// <summary>Parses buffered input synchronously without retrying at refill boundaries.</summary>");
		file.Line("/// <remarks>The caller owns input. Pending backtracking and captures may retain the whole input.</remarks>");

		using (Form(file, publication, match, $"Try{method}", $"{inputType} input{context}{parameters}", tries, buffered || probes))
		{
			file.Line($"using var text = new {(bytes ? "BufferedBytes_DotGram" : "BufferedText_DotGram")}{construct};");
			file.Line($"var failure = {Fresh(quiet: false)};");

			Reads($"{BufferedMethod(publication, bytes, machine.InPlace)}(text, 0{hands})", false, "0", null);

			using (file.Block("if (end < 0)"))
			{
				// A reader that lets go of turns may have let go of where it refused: a place before
				// the end of what was read held input, so it is not where more was wanted. Said so for
				// every stream read by a recovering reader, the entry being written before the machine
				// has chosen its carrier; where nothing was let go the two say the same.
				file.Line(machine.ReadsRecovery && !machine.InPlace
					? "var starved = failure.OutOfInput == failure.Position + 1 || failure.Position >= text.End && !text.Peek(failure.Position, out _);"
					: "var starved = failure.OutOfInput == failure.Position + 1 || !text.Peek(failure.Position, out _);");
				var failed = $"{match}.Failed(starved ? {OutcomeType}.Incomplete : {OutcomeType}.NoMatch, " +
					// Named, as the string form names it: the two forms of one publication answer
					// alike or the difference is one we have said out loud (BufferedInputTests).
					$"starved ? \"Expected more input.\" : \"Input does not match '{name}'.\", " +
					(said is null
						? $"failure.Position, failure.Expected, {(tracing is null ? "Handed_DotGram" : "Tied_DotGram")}(failure.ExpectedMore))"
						: $"failure.Position, {said})");

				file.Line(tracing is null ? $"return {failed};" : $"return Rejected_DotGram({failed});");
			}

			// The reading that answered is over: its recorder goes back for the next reading on the thread.
			if (said is not null)
			{
				file.Line($"{SaidTables.Tables}.Return(failure.Refusals);");
				file.Line();
			}

			// The value of a rule whose value is its extent is cut from where the rule began to where
			// it ended, which its entry wrote down: the trivia on either side is not the value's (§6).
			var cut = TrimsWhole(graph, publication, overKinds: false) ? "failure.Began, failure.Ended - failure.Began" : "0, end";

			file.Line($"return {match}.Success({(type is null ? bytes ? $"text.Slice({cut}).ToArray()" : $"text.Slice({cut}).ToString()" : "value")}, 0, end);");
		}

		file.Line($"/// <summary>Parses the whole input as <c>{name}</c>.</summary>");
		file.Line("/// <exception cref=\"global::System.FormatException\">");
		file.Line($"/// The input is not <c>{name}</c>. <c>Try{method}</c> answers instead.");
		file.Line("/// </exception>");

		using (Form(file, publication, value, method, $"{inputType} input{context}{parameters}", limited, reads: true))
		{
			file.Line($"var match = {(tries is null ? $"Try{method}(" : $"{tries}({limits}")}input{(machine.UsesContext ? ", context" : "")}{forward});");
			file.Line("if (match.IsSuccess)");
			file.Then("return match.Value;");
			file.Line();
			ThrowRefusal(file);
		}
	}

	/// <summary>
	/// A buffer that says which line a position is on and how far into it: line breaks counted
	/// as far as asked, and as far as released, so that nothing is ever read behind what the
	/// buffer still holds (D5). A position asked about behind the last one is counted back to
	/// over the distance, and where that reaches what was released, the line began where the
	/// release left it. Written only where a recovery asks for a line or a column: every other
	/// buffer releases without counting anything.
	/// </summary>
	internal static string Located(string buffered, bool locating)
	{
		if (!locating)
			return WithoutLine(WithoutLine(buffered, "/*COUNT_RELEASED*/"), "/*LOCATED*/");

		var at      = buffered.IndexOf("/*LOCATED*/", StringComparison.Ordinal);
		var begins  = buffered.LastIndexOf('\n', at) + 1;
		var indent  = buffered.Substring(begins, at - begins);
		var ending  = buffered.Contains("\r\n") ? "\r\n" : "\n";
		var members = new System.Text.StringBuilder();
		var element = buffered.Contains("class BufferedBytes_DotGram") ? "byte" : "char";
		// The line break as an element: a byte has to be cast to, and a character already is one.
		var lines   = LocatedMembers
			.Replace("(ELEMENT)'\\n'", element == "byte" ? "(byte)'\\n'" : "'\\n'")
			.Replace("(ELEMENT)'\\r'", element == "byte" ? "(byte)'\\r'" : "'\\r'")
			.Replace("ELEMENT", element).Replace("\r\n", "\n").Split('\n');

		for (var i = 0; i < lines.Length; i++)
		{
			if (i > 0)
			{
				members.Append(ending);

				if (lines[i].Length > 0)
					members.Append(indent);
			}

			members.Append(lines[i]);
		}

		return buffered
			.Replace("/*COUNT_RELEASED*/", "CountReleased(_released);")
			.Replace("/*LOCATED*/", members.ToString());
	}

	/// <summary>The text without the line a placeholder stands on.</summary>
	static string WithoutLine(string text, string token)
	{
		var at = text.IndexOf(token, StringComparison.Ordinal);

		if (at < 0)
			return text;

		var begins = text.LastIndexOf('\n', at) + 1;
		var ends   = text.IndexOf('\n', at);

		// And the empty line that set it apart, where one did: nothing is left to set apart.
		if (begins >= 2 && text[begins - 2] == '\n')
			begins -= 1;
		else if (begins >= 3 && text[begins - 2] == '\r' && text[begins - 3] == '\n')
			begins -= 2;

		return text.Remove(begins, (ends < 0 ? text.Length : ends + 1) - begins);
	}

	const string LocatedMembers = """
		private int _lineAt;
		private int _lines;
		private int _lineStart;
		// Whether what stands just before _lineAt is a `\r`, which a `\n` at _lineAt closes: a line
		// ends where `eol` ends one, at `\r\n`, `\n` or `\r`, counted once, at its `\r`, wherever a
		// refill or a release cut the pair.
		private bool _crBefore;
		// Where lines were last counted up to before the buffer let text go, and where the line
		// holding that place began: a walk back stops there, since nothing behind it is held.
		private int _floor;
		private int _releasedLine;
		private bool _floorCr;

		public int LineAt(int position)
		{
			MoveLine(position);
			return _lines + 1;
		}

		public int ColumnAt(int position)
		{
			MoveLine(position);
			return position - _lineStart + 1;
		}

		// Counted as far as what the buffer is about to let go of, and where the line holding it
		// began, for a question about a place behind that reaches it. Asked where the buffer
		// compacts, once a block, rather than at every release, which is once a turn.
		private void CountReleased(int position)
		{
			MoveLine(position);
			_releasedLine = _lineStart;
			_floor        = position;
			_floorCr      = _crBefore;
		}

		private void MoveLine(int position)
		{
			if (position >= _lineAt)
			{
				var span = new global::System.ReadOnlySpan<ELEMENT>(_buffer, _lineAt - _start, position - _lineAt);

				if (span.Length == 0)
					return;

				var endsOnCr = span[span.Length - 1] == '\r';

				// A `\n` closing a `\r` the last count ended on was counted with it.
				if (_crBefore && span[0] == '\n')
				{
					_lineStart = _lineAt + 1;
					_lineAt++;
					span = span.Slice(1);
				}

				// Searched for, not read a character at a time: a feed asking for lines had a
				// branch on every character it read counted again. Where a `\r` stands in it, the
				// pairs are told apart one character at a time.
				if (global::System.MemoryExtensions.IndexOf(span, (ELEMENT)'\r') < 0)
				{
					var last = global::System.MemoryExtensions.LastIndexOf(span, (ELEMENT)'\n');

					if (last >= 0)
					{
						_lineStart = _lineAt + last + 1;
						var counted = span.Slice(0, last + 1);
						#if NET8_0_OR_GREATER
						_lines += global::System.MemoryExtensions.Count(counted, (ELEMENT)'\n');
						#else
						for (var at = global::System.MemoryExtensions.IndexOf(counted, (ELEMENT)'\n'); at >= 0; at = global::System.MemoryExtensions.IndexOf(counted, (ELEMENT)'\n'))
						{
							_lines++;
							counted = counted.Slice(at + 1);
						}
						#endif
					}
				}
				else
				{
					for (var at = 0; at < span.Length; at++)
					{
						if (span[at] != '\r' && span[at] != '\n')
							continue;

						if (span[at] == '\r' || at == 0 || span[at - 1] != '\r')
							_lines++;

						_lineStart = _lineAt + at + 1;
					}
				}

				_crBefore = endsOnCr;
				_lineAt   = position;

				return;
			}

			for (var at = _lineAt - 1; at >= position; at--)
				if (_buffer[at - _start] == '\r' || _buffer[at - _start] == '\n' && !CrAt(at - 1))
					_lines--;

			_lineAt    = position;
			_lineStart = position;
			_crBefore  = CrAt(position - 1);

			while (_lineStart > _floor && _buffer[_lineStart - 1 - _start] != '\n' && _buffer[_lineStart - 1 - _start] != '\r')
				_lineStart--;

			if (_lineStart == _floor)
				_lineStart = _releasedLine;
		}

		// Whether a `\r` stands at a place held, or, just behind what is held, stood there.
		private bool CrAt(int position)
		{
			return position >= _floor ? position >= _start && _buffer[position - _start] == '\r' : _floorCr;
		}
		""";

	const string BufferedTextClass = """
		private sealed class BufferedText_DotGram : global::System.IDisposable, IParserInputSource_DotGram<char>
		{
			private readonly global::System.IO.TextReader _input;
			private readonly int _limit;
			private char[] _buffer;
			// Pool buckets may be larger: read size and retention use the requested capacity.
			private int _capacity;
			private int _start;
			private int _released;
			private int _count;
			private bool _ended;

			// A buffer longer than this is let go instead of returned to the shared pool, which
			// keeps what it is given for the life of the process: one long record would otherwise
			// hold its buffer, and the halves it grew through, long after the parse ended (D5).
			// Not returning costs time at every size, because the buffer grows by doubling and
			// each step past 85,000 bytes is a fresh large-object allocation. Measured on FIX, one
			// length/data record repeated through the Stream overload, pooled against never
			// pooled: 4 KB 0.88 against 1.09 us, 64 KB 4.5 against 31, 256 KB 29 against 52,
			// 1 MB 131 against 422, 4 MB 866 against 1,404. So the line sits high, where the
			// token and value stores already let go of what is oversized, and a record below it
			// keeps pooled speed; above it a parse pays the table, and the process keeps none of it.
			private const int KeptLength = 1048576;

			// Named as the public forms name what they hand on, so that a check failing here names
			// the caller's own argument.
			public BufferedText_DotGram(global::System.IO.TextReader input, int initialBufferSize, int maxBufferedInputLength)
			{
				if (input == null) throw new global::System.ArgumentNullException(nameof(input));
				if (initialBufferSize <= 0) throw new global::System.ArgumentOutOfRangeException(nameof(initialBufferSize));
				if (maxBufferedInputLength <= 0) throw new global::System.ArgumentOutOfRangeException(nameof(maxBufferedInputLength));
				_input = input;
				_limit = maxBufferedInputLength;
				_capacity = global::System.Math.Min(initialBufferSize, maxBufferedInputLength);
				_buffer = global::System.Buffers.ArrayPool<char>.Shared.Rent(_capacity);
			}

			public void Dispose()
			{
				if (_capacity == 0) return;
				if (_buffer.Length <= KeptLength)
					global::System.Buffers.ArrayPool<char>.Shared.Return(_buffer, clearArray: true);
				_buffer = global::System.Array.Empty<char>();
				_capacity = 0;
			}

			public bool Peek(int position, out char value)
			{
				if (!Ensure(position, 1)) { value = default; return false; }
				value = _buffer[position - _start];
				return true;
			}

			public char Get(int position)
			{
				if (!Peek(position, out var value)) throw new global::System.InvalidOperationException("Read past end of input.");
				return value;
			}

			#if DOTGRAM_COUNTS

			/// <summary>
			/// How many times a reading asked for room, which it does for every character it reads:
			/// what a gate that counts reads (D144). <b>Compiled only under <c>DOTGRAM_COUNTS</c>,
			/// which no project defines; it is not a supported setting.</b>
			/// </summary>
			internal static long CountEnsured;

			#endif

			public bool Ensure(int position, int length)
			{
				#if DOTGRAM_COUNTS
				CountEnsured++;
				#endif
				if (position < _start || length < 0) throw new global::System.ArgumentOutOfRangeException();
				if (position <= _count && length <= _count - position) return true;
				return Fill(position, length);
			}
			// <literalroom>

			/// <summary>
			/// Room for <paramref name="literal"/> from <paramref name="position"/>, read on only while
			/// what is held may still be it: where a character held cannot be the literal's, the answer
			/// is whether the literal is held whole, without asking the source for more.
			/// </summary>
			/// <remarks>
			/// A live source blocks until it has more, and the rest of a literal one of whose characters
			/// is already wrong is not worth waiting for. Held whole, the literal has its room and the
			/// comparison after it refuses it where it differs; not, the caller's walk of a literal the
			/// input ends inside does, stopping at the same character. Either way the answer depends on
			/// nothing but what is held, so asking twice answers alike. Under <paramref name="fold"/>
			/// only two characters below 128 that are not one letter in two cases are told apart here;
			/// anything else may fold into the literal's character and is read on.
			/// </remarks>
			public bool Ensure(int position, string literal, bool fold)
			{
				#if DOTGRAM_COUNTS
				CountEnsured++;
				#endif
				if (position >= _start && position <= _count && literal.Length <= _count - position) return true;
				for (var i = 0; i < literal.Length; i++)
				{
					if (!Ensure(position + i, 1)) return false;
					var held = _buffer[position + i - _start];
					var want = literal[i];
					if (held != want && (!fold || held < 128 && want < 128 && ((held | 0x20) != (want | 0x20) || (uint)((want | 0x20) - 'a') > 'z' - 'a')))
						return literal.Length <= _count - position;
				}
				return true;
			}
			// </literalroom>

			private bool Fill(int position, int length)
			{
				while (!_ended && (position > _count || length > _count - position))
				{
					if (_count - _start == _capacity && _released > _start)
					{
						/*COUNT_RELEASED*/
						global::System.Array.Copy(_buffer, _released - _start, _buffer, 0, _count - _released);
						_start = _released;
					}
					if (_count - _start == _capacity)
					{
						if (_capacity == _limit)
						{
							// TextReader.Peek is optional; verify EOF with the block-read contract.
							var probe = new char[1];
							if (_input.Read(probe, 0, 1) == 0) { _ended = true; break; }
							throw new global::System.IO.IOException("Buffered input needs more than " + _limit.ToString(global::System.Globalization.CultureInfo.InvariantCulture) + " retained characters; pass a larger maxBufferedInputLength.");
						}
						var capacity = _capacity <= _limit / 2 ? _capacity * 2 : _limit;
						var grown = global::System.Buffers.ArrayPool<char>.Shared.Rent(capacity);
						global::System.Array.Copy(_buffer, 0, grown, 0, _count - _start);
						// The old array is cleared and given back here, and a compaction above moves
						// what it holds: a span into this buffer does not outlive a fill. So across
						// anything that can fill — a read, a rule, an external recognizer — a reader
						// holds positions, never spans (Machine.Cut, the contract of the emitter).
						if (_buffer.Length <= KeptLength)
							global::System.Buffers.ArrayPool<char>.Shared.Return(_buffer, clearArray: true);
						_buffer = grown;
						_capacity = capacity;
					}
					var room = global::System.Math.Min(_capacity - (_count - _start), int.MaxValue - _count);
					if (room == 0) throw new global::System.IO.IOException("Buffered input position limit exceeded.");
					var read = _input.Read(_buffer, _count - _start, room);
					if (read == 0) _ended = true;
					else _count += read;
				}
				return position <= _count && length <= _count - position;
			}

			public global::System.ReadOnlySpan<char> Slice(int from, int length)
			{
				if (!Ensure(from, length)) throw new global::System.ArgumentOutOfRangeException();
				return new global::System.ReadOnlySpan<char>(_buffer, from - _start, length);
			}

			public void ReleaseBefore(int position)
			{
				if (position < _released || position > _count) throw new global::System.ArgumentOutOfRangeException(nameof(position));
				_released = position;
			}

			// What a reader lets go of at every turn: one store. The reader only ever lets go of a
			// place it has read to and never goes back, which is what the check above asks of a
			// caller it cannot trust; the work a release makes possible is done where the buffer
			// needs the room (Fill), and not here.
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			public void LetGo(int position)
			{
				_released = position;
			}

			/*LOCATED*/

			// Where the input ended, once Ensure has said it has: the position after its last
			// character. Before that it is only how far the input has been read.
			public int End => _count;

			// The first position at or after `from` holding a stop, or -1 once the input has ended
			// without one. It reads on only as far as it has to look, a block at a time, and holds
			// what it has looked at from `from` on, which is what the caller has not yet released:
			// so it keeps no more than a reading of the same text character by character would,
			// and a stop beyond the limit is the same IOException (D5).
			public int IndexOf(int from, char stop0)
			{
				for (var at = from; Ensure(at, 1); at = _count)
				{
					var found = global::System.MemoryExtensions.IndexOf(Held(at), stop0);
					if (found >= 0) return at + found;
				}
				return -1;
			}

			public int IndexOf(int from, char stop0, char stop1)
			{
				for (var at = from; Ensure(at, 1); at = _count)
				{
					var found = global::System.MemoryExtensions.IndexOfAny(Held(at), stop0, stop1);
					if (found >= 0) return at + found;
				}
				return -1;
			}

			public int IndexOf(int from, char stop0, char stop1, char stop2)
			{
				for (var at = from; Ensure(at, 1); at = _count)
				{
					var found = global::System.MemoryExtensions.IndexOfAny(Held(at), stop0, stop1, stop2);
					if (found >= 0) return at + found;
				}
				return -1;
			}

			public int IndexOf(int from, global::System.ReadOnlySpan<char> stops)
			{
				for (var at = from; Ensure(at, 1); at = _count)
				{
					var found = global::System.MemoryExtensions.IndexOfAny(Held(at), stops);
					if (found >= 0) return at + found;
				}
				return -1;
			}

			// What has been read from `at` on, which Ensure has just said holds at least one.
			private global::System.ReadOnlySpan<char> Held(int at) =>
				new global::System.ReadOnlySpan<char>(_buffer, at - _start, _count - at);
		}

		[global::System.Diagnostics.Conditional("DOTGRAM_STEPS")]
		static void Step_DotGram(string action, int state, int position, int arena, BufferedText_DotGram text, string rule)
		{
			Step_DotGram(action, state, position, arena);
		}

		// The end of the trace hook, which a file with no engine goes without (CSharpEmitter).
		""";
}
