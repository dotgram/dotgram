using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Compiles what the emitter wrote.
/// </summary>
/// <remarks>
/// Asserting on generated text says only that the generator agrees with itself.
/// Compiling it says it is valid C# — which is the claim that matters, since the
/// consumer's build is where it would otherwise fail.
/// </remarks>
static class EmittedCode
{
	/// <summary>
	/// The language version emitted code declares as its floor — <c>.claude/rules/emitted-code.md</c>.
	/// </summary>
	/// <remarks>
	/// Parsed at the floor rather than at whatever the newest Roslyn offers, because
	/// otherwise nothing here would notice a feature the emitter started using: this helper
	/// is what every snapshot and every emitter test compiles through, and it used to take
	/// <c>CSharpParseOptions.Default</c>, which is the latest. The floor was checked by one
	/// project on one framework and by nothing else.
	///
	/// The declaration and the marker attributes are parsed at it too. Neither is a
	/// consumer's own file — this helper writes the first and the generator writes the
	/// second — so both are ours to keep at the floor.
	/// </remarks>
	static readonly CSharpParseOptions Floor =
		CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp8);

	/// <summary>Nothing was wrong with the grammar: what it was merely told does not count.</summary>
	/// <remarks>
	/// <c>Info</c> is what the compiler offers rather than what it objects to — that a
	/// carrier was refused (GRAM5007), which carrier the generator chose (GRAM5012), that a
	/// stream was not available (§6.3). A test about whether a
	/// grammar compiles is about everything else, and a test that asserted on the whole
	/// list would break whenever the compiler learned to offer something new.
	/// <para>
	/// GRAM5016 and GRAM5007 are warnings and are let through here for the one reason the
	/// others are not: they are about the carrier rather than the grammar. A test that puts
	/// every shape to every carrier means the ones a carrier refuses as much as the ones it
	/// takes, and a shape left to choose that the tape would carry more safely is still the
	/// shape under test — and there is no grammar text in which it could write the reason
	/// down. They are asserted on where they are the subject, in <c>CarrierTests</c>, which
	/// reads the list itself.
	/// </para>
	/// <para>
	/// GRAM4043 is let through for a reason of its own: the grammars of these tests are small
	/// ones over single characters (<c>'a' &amp; [^ 'b']</c>) whose inner seams are the point of
	/// the test, and that is the shape the warning tells. Nothing that should see the warning
	/// goes through here: it is asserted on, from the list itself, in <c>SpacedLexemeTests</c>,
	/// and the examples are built by the compiler with warnings as errors.
	/// </para>
	/// <para>
	/// GRAM4052 likewise: a repetition that reads one run two ways is the shape a good many of
	/// these tests are about — the ties of a refusal reached in two to the n ways, a nested
	/// repetition that backtracks, a hand-written reference for a rule the library reads with a
	/// counter — and what it costs a refusal is not their question. It is asserted on in
	/// <c>ExponentialRepetitionTests</c>, every grammar of the repository is held to a triaged list
	/// there, and the slow suite drives what it tells.
	/// </para>
	/// <para>
	/// GRAM4069 likewise: a braced choice whose alternatives after one that cannot fail are never chosen is the shape
	/// a good many of these tests pin down — the scan of such a choice, the code left after its dead alternative, the
	/// refusal it reads — and that the author meant otherwise is not their question. It is asserted on in
	/// <c>KeptAlternativeTests</c>, and the examples are built by the compiler with warnings as errors.
	/// </para>
	/// <para>
	/// GRAM5022 is not let through: it names a publication that is not read by methods, and a test that
	/// reaches the engine on purpose — a <c>find</c>, a stream, a position beside a run — says so with
	/// <paramref name="allowed"/>, so that the message on a grammar that should have none is seen.
	/// <c>SettledDroppedWarningTests</c> asserts on it, and holds every shipped grammar free of it.
	/// </para>
	/// </remarks>
	/// <param name="diagnostics">What the compiler said.</param>
	/// <param name="allowed">Identifiers this one test lets through too.</param>
	public static void Quiet(IEnumerable<GramDiagnostic> diagnostics, params string[] allowed)
	{
		Assert.DoesNotContain(
			diagnostics,
			one => one.Severity != GramSeverity.Info &&
				one.Id is not (GramCompiler.CarrierCaution or GramCompiler.CarrierRefused or GrammarNormalizer.SpacedLexeme or
					GramCompiler.ExponentialRepetitions or GrammarNormalizer.KeptAlternative) &&
				Array.IndexOf(allowed, one.Id) < 0);
	}

	public static Assembly Compile(
		string source,
		string className = "Grammar",
		string? @namespace = null,
		string? declarationMembers = null,
		IEnumerable<string>? sourceParts = null,
		IEnumerable<string>? symbols = null,
		bool utf8Literals = false)
	{
		return Assembly.Load(Image(source, className, @namespace, declarationMembers, sourceParts, symbols, utf8Literals));
	}

	/// <summary>
	/// What <see cref="Compile"/> loads, not loaded: for a test that compiles many grammars and runs each in a context it
	/// can let go of (<c>CollectibleContext</c>), so that what it holds stays bounded.
	/// </summary>
	public static byte[] Image(
		string source,
		string className = "Grammar",
		string? @namespace = null,
		string? declarationMembers = null,
		IEnumerable<string>? sourceParts = null,
		IEnumerable<string>? symbols = null,
		bool utf8Literals = false)
	{
		var compilation = Create(source, className, @namespace, declarationMembers, sourceParts, symbols, utf8Literals);

		using var stream = new MemoryStream();

		var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

		// Warnings count as failure. Generated code lands in someone else's build, where
		// a warning is noise the author cannot fix and did not ask for — an unused
		// variable in a recognizer is our bug, and it should read as one here.
		var complaints = result.Diagnostics
			.Where(static diagnostic => diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
			.ToArray();

		Assert.True(
			complaints.Length == 0,
			"Emitted source did not compile cleanly:\n" +
			string.Join("\n", complaints.Select(static diagnostic => diagnostic.ToString())) +
			"\n\n" + source);

		return stream.ToArray();
	}

	/// <summary>
	/// The errors the compiler finds in generated source, without holding it to anything: for a test
	/// that adds to a grammar and reads which of its additions broke the build.
	/// </summary>
	public static Diagnostic[] Errors(
		string source,
		string className,
		string? @namespace,
		string? declarationMembers,
		IEnumerable<string>? sourceParts,
		IEnumerable<string>? symbols = null)
	{
		return
		[
			.. Create(source, className, @namespace, declarationMembers, sourceParts, symbols, false)
				.GetDiagnostics(TestContext.Current.CancellationToken)
				.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
		];
	}

	/// <summary>
	/// The errors and warnings the compiler finds in what the generator wrote, and in nothing else: for a
	/// harness whose own declaration is not under test.
	/// </summary>
	/// <remarks>
	/// Compiled as a consumer's build that treats warnings as errors compiles it, every warning wave
	/// on: a warning the default level leaves out still fails such a build. A warning in the harness's
	/// own declaration is not the generator's and is left out; an error there is the harness's, and fails.
	/// </remarks>
	public static Diagnostic[] Complaints(
		string source,
		string className,
		string? declarationMembers,
		IEnumerable<string>? sourceParts,
		System.Threading.CancellationToken cancellation)
	{
		var compilation = Create(source, className, null, declarationMembers, sourceParts, null, false);

		compilation = compilation.WithOptions(compilation.Options.WithWarningLevel(9999).WithGeneralDiagnosticOption(ReportDiagnostic.Error));

		var declaration = compilation.SyntaxTrees.First();

		return
		[
			.. compilation.GetDiagnostics(cancellation)
				.Where(static diagnostic => diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
				.Where(diagnostic => diagnostic.Location.SourceTree != declaration || diagnostic is { Severity: DiagnosticSeverity.Error, IsWarningAsError: false }),
		];
	}

	static CSharpCompilation Create(
		string source,
		string className,
		string? @namespace,
		string? declarationMembers,
		IEnumerable<string>? sourceParts,
		IEnumerable<string>? symbols,
		bool utf8Literals)
	{
		// Preprocessor symbols, for the one thing generated code writes behind a `#if`: the
		// counters of D144, which no project defines and a counting gate compiles for itself.
		// And C# 11 where the code was emitted for it (GramCompilerOptions.Utf8Literals): the
		// one form above the floor, compiled at the version that asked for it.
		var floor = utf8Literals ? Floor.WithLanguageVersion(LanguageVersion.CSharp11) : Floor;
		var parse = symbols is null ? floor : floor.WithPreprocessorSymbols(symbols);

		var declaration = @namespace is null
			? $"public partial class {className} {{ {declarationMembers} }}"
			: $"namespace {@namespace} {{ public partial class {className} {{ {declarationMembers} }} }}";

		// `[Gram]` and `SourceSpan` come with every generated parser in a real build, so
		// they come with one here too. A grammar that names `span` in a `recover` reaches
		// for `DotGram.SourceSpan`, and a harness without it would fail on code that
		// compiles perfectly well where it is actually emitted.
		return CSharpCompilation.Create(
			"DotGram.Tests.Emitted",
			[
				CSharpSyntaxTree.ParseText(declaration, parse),
				CSharpSyntaxTree.ParseText(GramCompiler.EmitMarkerAttributes().Text, parse),
				// What the generator asks Roslyn for beside them, and a harness has to bring.
				CSharpSyntaxTree.ParseText(SupportEmitter.EmbeddedAttribute, parse),
				CSharpSyntaxTree.ParseText(source, parse),
				.. (sourceParts ?? []).Select(part => CSharpSyntaxTree.ParseText(part, parse)),
			],
			References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
	}

	/// <summary>
	/// Calls a generated <c>Try…</c> method and reads the <c>Match&lt;T&gt;</c> it hands
	/// back.
	/// </summary>
	/// <remarks>
	/// By reflection because the types did not exist when this was compiled.
	/// <c>GeneratedApiTests</c> and <c>ExampleTests</c> ask the compiler the same
	/// questions instead, over grammars the generator ran on during this build.
	/// </remarks>
	public static (bool IsSuccess, object? Value, string? Error, long Position) Match(
		Assembly assembly, string className, string method, string input)
	{
		var type  = assembly.GetType(className)!;
		// By the parameter it takes and not by name alone: a publication may have a second
		// form taking the position to begin at, and a name that names two methods is no name
		// to `GetMethod` at all.
		var match = type.GetMethod(method, [typeof(string)])!.Invoke(null, [input])!;

		object? Read(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return ((bool)Read("IsSuccess")!, Read("Value"), (string?)Read("Error"), (long)Read("Position")!);
	}

	/// <summary>
	/// What <see cref="Match"/> reads, without the message: what two machines answer alike where only one of them says its
	/// refusal by the rule of the documentation (a reader by methods), and the other still words it as it did (the engine).
	/// </summary>
	public static (bool IsSuccess, object? Value, long Position) Answered(Assembly assembly, string className, string method, string input)
	{
		var (success, value, _, position) = Match(assembly, className, method, input);

		return (success, value, position);
	}

	/// <summary>
	/// The same call begun at <paramref name="at"/> — over the whole input where no
	/// <paramref name="length"/> is given, and over that window of it where one is.
	/// </summary>
	public static (bool IsSuccess, string? Error, long Position, long Length) Positioned(
		Assembly assembly, string className, string method, string input, int at, int? length = null)
	{
		var type  = assembly.GetType(className)!;
		var match = length is { } seen
			? type.GetMethod(method, [typeof(string), typeof(int), typeof(int)])!.Invoke(null, [input, at, seen])!
			: type.GetMethod(method, [typeof(string), typeof(int)])!.Invoke(null, [input, at])!;

		object? Read(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (
			(bool)Read("IsSuccess")!,
			(string?)Read("Error"),
			Convert.ToInt64(Read("Position")),
			Convert.ToInt64(Read("Length")));
	}

	/// <summary>
	/// The form that answers only whether, begun where it is told: the value where there is
	/// one, and where the reading stopped, which it wrote back into the position it was handed.
	/// </summary>
	public static (bool Read, object? Value, int At) Answered(
		Assembly assembly, string className, string method, string input, int at, int? length = null)
	{
		var type       = assembly.GetType(className)!;
		var found      = type.GetMethods().Single(one =>
			one.Name == method &&
			one.GetParameters() is { } taken &&
			taken.Length == (length is null ? 3 : 4) &&
			taken[1].ParameterType.IsByRef && !taken[1].IsOut &&
			taken[taken.Length - 1].IsOut);
		var parameters = length is null ? new object?[] { input, at, null } : [input, at, length, null];
		var read       = (bool)found.Invoke(null, parameters)!;

		return (read, parameters[parameters.Length - 1], (int)parameters[1]!);
	}

	/// <summary>
	/// The same call, reading the <c>Outcome</c> the match carries (§7.5) by name — the
	/// enum is generated, so there is no type here to compare against.
	/// </summary>
	public static string Outcome(Assembly assembly, string className, string method, string input)
	{
		var type  = assembly.GetType(className)!;
		var match = type.GetMethod(method, [typeof(string)])!.Invoke(null, [input])!;

		return match.GetType().GetProperty("Outcome")!.GetValue(match)!.ToString()!;
	}

	/// <summary>Calls a generated <c>find</c> method and reads the values it yields.</summary>
	/// <param name="over">
	/// Which overload to call: the whole input at once, or a reader read through a window
	/// (§6.3). Named rather than inferred from the argument, because both are asked the
	/// same question and the point of the pair is that they answer it the same way.
	/// </param>
	public static object?[] Found(
		Assembly assembly, string className, string method, string input, Type? over = null)
	{
		var type   = assembly.GetType(className)!;
		var taking = over ?? typeof(string);

		var found = (System.Collections.IEnumerable)type
			.GetMethod(method, [taking])!
			.Invoke(null, [over is null ? input : new StringReader(input)])!;

		var values = new System.Collections.Generic.List<object?>();

		foreach (var match in found)
			values.Add(match!.GetType().GetProperty("Value")!.GetValue(match));

		return [.. values];
	}

	/// <summary>The parts a streaming publication hands back, or the whole array it does.</summary>
	public static object?[] Streamed(
		Assembly assembly, string className, string method, string input, Type? over = null)
	{
		var type   = assembly.GetType(className)!;
		var taking = over ?? typeof(string);

		var parts = (System.Collections.IEnumerable)type
			.GetMethod(method, [taking])!
			.Invoke(null, [over is null ? (object)input : new StringReader(input)])!;

		var values = new System.Collections.Generic.List<object?>();

		foreach (var part in parts)
			values.Add(part);

		return [.. values];
	}

	/// <summary>Where a generated <c>find</c> says each of its occurrences was.</summary>
	public static long[] FoundAt(
		Assembly assembly, string className, string method, string input, Type? over = null)
	{
		var type   = assembly.GetType(className)!;
		var taking = over ?? typeof(string);

		var found = (System.Collections.IEnumerable)type
			.GetMethod(method, [taking])!
			.Invoke(null, [over is null ? input : new StringReader(input)])!;

		var positions = new System.Collections.Generic.List<long>();

		foreach (var match in found)
			positions.Add((long)match!.GetType().GetProperty("Position")!.GetValue(match)!);

		return [.. positions];
	}

	/// <summary>Every assembly this process has loaded, which is what a test compilation may name (<see cref="LoadedAssemblies"/>).</summary>
	internal static ImmutableArray<MetadataReference> References { get; } =
	[
		.. LoadedAssemblies.Referable().Select(static assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location)),
	];
}
