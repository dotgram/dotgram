using System;
using System.Collections.Generic;

using DotGram.Grammar.Parsing;

namespace DotGram.Grammar;

/// <summary>
/// Which diagnostics of a grammar its <c>#pragma warning</c> lines cover (docs/syntax.md §1.1): the
/// one place that is decided, for the build, the tool and every editor.
/// </summary>
/// <remarks>
/// <para>
/// Decided by where a diagnostic stands in the grammar's text, and before anything of the project is
/// asked. A covered diagnostic is marked <see cref="GramDiagnostic.Suppressed"/>, not dropped: the
/// build hands it to Roslyn as a suppressed one, which shows it nowhere, fails no build over it and
/// lists it in a SARIF log as suppressed in source, as it does a C# warning under a <c>#pragma</c>;
/// the tool and the editors leave it out of what they show.
/// </para>
/// <para>
/// C#'s semantics. The last line before a diagnostic that names its identifier, or names none, decides:
/// after a <c>disable</c> it is covered, after a <c>restore</c> it is reported at the severity the
/// project gives it. A line covers what stands after it in the text it stands in — the author's own,
/// or a grammar joined after it, which is that grammar's to silence for whoever includes it — and a
/// line above the first declaration of its text covers that text from its start, where what is said
/// of the grammar as a whole is placed. <c>disable once</c> is this language's own: it covers the
/// rule after it, all its alternatives, and nothing past the rule's end. Nothing asks why: a comment
/// on the line is where the reason goes, and it is the author's.
/// </para>
/// <para>
/// An error is not covered, which is the line C# draws for its own compiler's errors, and not the one
/// for an analyzer's: a C# <c>#pragma</c> does silence an analyzer's error. A grammar's error is the
/// compiler's kind: the grammar it is reported of is not compiled, and a silenced one would leave no
/// parser and no word of why. Whether a diagnostic is an error is its own severity, before the
/// project's options: a warning the project raises to an error — <c>WarningsAsErrors</c>,
/// <c>TreatWarningsAsErrors</c>, a configured <c>error</c> — is covered, as in C#. A line that can do
/// nothing — it names an identifier no line covers anything of, or its <c>once</c> has no rule after
/// it — is a warning of its own, <see cref="CannotAct"/>.
/// </para>
/// </remarks>
static class GramSuppressions
{
	public const string CannotAct = "GRAM4076";

	/// <summary>
	/// The diagnostics, those the grammar's <c>#pragma</c> lines cover marked so, and a warning added for
	/// each line, or identifier on one, that can do nothing.
	/// </summary>
	public static List<GramDiagnostic> Apply(List<GramDiagnostic> diagnostics, ParseResult parsed)
	{
		if (parsed.Pragmas.Count == 0)
			return diagnostics;

		var declarations = new List<Decl>();

		Declarations(parsed.File.Decls, declarations);
		declarations.Sort(static (one, other) => one.At.Position.CompareTo(other.At.Position));

		var result = new List<GramDiagnostic>(diagnostics);
		var once   = new Dictionary<GramPragma, Location?>();

		foreach (var pragma in parsed.Pragmas)
		{
			foreach (var name in pragma.Ids)
				if (Refusal(name.Id) is { } why)
					result.Add(new GramDiagnostic(CannotAct, why, name.At.Position, name.At.Length, GramSeverity.Warning));

			if (!pragma.Once)
				continue;

			var inside = declarations.Find(declaration =>
				declaration is not Decl.Namespace && declaration.At.Position < pragma.At.Position && pragma.At.Position < declaration.At.End);
			var next   = inside is null ? Next(pragma, declarations) : null;

			once.Add(pragma, next is Decl.Rule ? next.At : null);

			if (next is not Decl.Rule)
				result.Add(new GramDiagnostic(
					CannotAct,
					"'disable once' covers the rule after it, and " +
					(inside is Decl.Rule rule ? $"it stands inside rule '{rule.Name}'" : inside is not null ? $"it stands inside a {What(inside)}" : next is null ? "no rule follows it here" : $"a {What(next)} follows it here") +
					". Put it right above a rule, or write 'disable' and 'restore' around what is to be silenced.",
					pragma.At.Position,
					pragma.At.Length,
					GramSeverity.Warning));
		}

		for (var i = 0; i < result.Count; i++)
			if (result[i].Severity != GramSeverity.Error && Covered(result[i], parsed.Pragmas, once, declarations))
				result[i] = result[i] with { Suppressed = true };

		return result;
	}

	/// <summary>Why a line naming <paramref name="id"/> does nothing for it, or null where it can cover it.</summary>
	static string? Refusal(string id)
	{
		if (!DiagnosticCatalog.Entries.TryGetValue(id, out var entry))
			return $"'{id}' is not an identifier this generator reports, so the #pragma silences nothing under that name. " +
				"An identifier is written as docs/diagnostics.md lists it: 'GRAM' and four digits.";

		if (id.StartsWith("GRAM0", StringComparison.Ordinal))
			return $"{id} is reported on the class that hosts the grammar, not in the grammar, so a #pragma in the grammar " +
				"does not reach it: a #pragma of the host's source around the [Gram] attribute, or the project's options, silence it.";

		if (entry is { Severity: GramSeverity.Error, Also: null or GramSeverity.Error })
			return $"{id} is an error, and a #pragma silences no error: the grammar it is said of is not compiled, " +
				"and a silenced one would leave no parser and no word of why. Only warnings and information are silenced.";

		return null;
	}

	/// <summary>Whether a line of the grammar covers the diagnostic.</summary>
	static bool Covered(
		GramDiagnostic diagnostic, IReadOnlyList<GramPragma> pragmas, Dictionary<GramPragma, Location?> once, List<Decl> declarations)
	{
		var position = diagnostic.Position;
		var disabled = false;

		foreach (var pragma in pragmas)
		{
			if (position < pragma.Text.Position || position >= pragma.Text.End || !Names(pragma, diagnostic.Id))
				continue;

			if (pragma.Once)
			{
				if (once[pragma] is { } rule && rule.Position <= position && position < rule.End)
					return true;

				continue;
			}

			if (From(pragma, declarations) <= position)
				disabled = pragma.Action == PragmaAction.Disable;
		}

		return disabled;
	}

	static bool Names(GramPragma pragma, string id)
	{
		if (pragma.Ids.Count == 0)
			return true;

		foreach (var name in pragma.Ids)
			if (string.Equals(name.Id, id, StringComparison.Ordinal))
				return true;

		return false;
	}

	/// <summary>
	/// Where a line begins to act: after it, or at the start of its text where no declaration of that text
	/// stands before it.
	/// </summary>
	static int From(GramPragma pragma, List<Decl> declarations)
	{
		foreach (var declaration in declarations)
			if (declaration.At.Position >= pragma.Text.Position && declaration.At.Position < pragma.At.Position)
				return pragma.At.End;

		return pragma.Text.Position;
	}

	/// <summary>The declaration after a line, in the line's own text; null where the text has none after it.</summary>
	static Decl? Next(GramPragma pragma, List<Decl> declarations)
	{
		foreach (var declaration in declarations)
			if (declaration.At.Position >= pragma.At.End)
				return declaration.At.Position < pragma.Text.End ? declaration : null;

		return null;
	}

	static string What(Decl declaration)
	{
		return declaration switch
		{
			Decl.Namespace => "namespace block",
			Decl.Publish   => "publication",
			Decl.Context   => "'context' declaration",
			Decl.State     => "'state' declaration",
			_              => "declaration",
		};
	}

	/// <summary>Every declaration, those inside a namespace block with it.</summary>
	static void Declarations(IReadOnlyList<Decl> items, List<Decl> into)
	{
		foreach (var declaration in items)
		{
			into.Add(declaration);

			if (declaration is Decl.Namespace block)
				Declarations(block.Decls, into);
		}
	}
}
