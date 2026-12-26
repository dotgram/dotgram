using System.Collections.Generic;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The characters the runs read, counted where a test asks for it (<see cref="CountsRules"/>, under
/// <c>DOTGRAM_COUNTS</c>).
/// </summary>
/// <remarks>
/// An entry counter says how often a rule was read, and not how far each reading went: a run of a
/// character class costs a step a character, and one scanned again from every place inside itself
/// costs the square of its length while the entries stay linear. These count every character a run
/// steps over, the same characters again on every reading, so that a test can hold that cost to a
/// count rather than to a clock.
/// </remarks>
sealed partial class Machine
{
	/// <summary>The counter of characters a rule's runs stepped over in a direct reader.</summary>
	string ScannedOf(RuleSymbol rule)
	{
		return CSharpEmitter.Inner("CountScanned", CSharpEmitter.IdentifierOf(_graph.Counted(rule)));
	}

	/// <summary>
	/// The rules a direct reader wrote a counted run for, each of which gets its counter: a counter
	/// declared for a rule with no run would be a field nothing assigns.
	/// </summary>
	readonly HashSet<RuleSymbol> _scanning = [];

	/// <summary>The counter of characters the runs of an engine stepped over.</summary>
	string Scanned => Tag.Named("Scanned");

	/// <summary>Whether an engine run was compiled, whose characters <see cref="Scanned"/> counts.</summary>
	bool _scansRuns;

	/// <summary>Counts a character a run of <paramref name="owner"/>'s direct reader stepped over.</summary>
	/// <param name="writer">Where the run's loop is being written, right after its step.</param>
	/// <param name="owner">The rule whose reader the run is in.</param>
	void CountScanned(Writer writer, RuleSymbol owner)
	{
		if (!CountsRules)
			return;

		_scanning.Add(_graph.Counted(owner));

		CountScanned(writer, ScannedOf(owner));
	}

	/// <summary>Counts a character a run stepped over, where the counters are written.</summary>
	/// <param name="writer">Where the run's loop is being written, right after its step.</param>
	/// <param name="counter">The counter the character goes to.</param>
	void CountScanned(Writer writer, string counter)
	{
		if (!CountsRules)
			return;

		writer.Line("#if DOTGRAM_COUNTS");
		writer.Line($"{counter}++;");
		CountLimit(writer);
		writer.Line("#endif");
	}

	/// <summary>
	/// Asks the host whether the counted work has passed what a test allows a reading, where a test that counts compiles
	/// with <c>DOTGRAM_COUNTS_LIMIT</c> as well and declares <c>static void CountLimit()</c>, which throws past its limit:
	/// a reading whose work grows past any bound is stopped in the middle by its own count, and not by a clock. Written
	/// inside the <c>DOTGRAM_COUNTS</c> block of a rule's entry and of every step a counter counts.
	/// </summary>
	/// <param name="writer">Where the count is being written.</param>
	internal static void CountLimit(Writer writer)
	{
		writer.Line("#if DOTGRAM_COUNTS_LIMIT");
		writer.Line("CountLimit();");
		writer.Line("#endif");
	}

	/// <summary>
	/// The counter of an engine's steps: every rule it calls, every failure it goes back from, and every entry its walks
	/// up the calls look at to ask whether a rule stands again where it stood (Machine.Reentry.cs). The direct reader's
	/// entry counters say what a reading by methods cost; this says it of the engine, which has none.
	/// </summary>
	string Stepped => Tag.Named("Stepped");

	/// <summary>Declares <see cref="Stepped"/>, where an engine is written with its counters.</summary>
	/// <param name="file">Where the engine's own fields are written.</param>
	void DeclareStepped(Writer file)
	{
		if (!CountsRules)
			return;

		file.Line("#if DOTGRAM_COUNTS");
		file.Line("// The rules the engine called and the failures it went back from, for a test that counts them;");
		file.Line("// compiled only under DOTGRAM_COUNTS, which no project defines, and not a supported setting.");
		file.Line($"internal static long {Stepped} = 0;");
		file.Line("#endif");
		file.Line();
	}

	/// <summary>
	/// The counter of the characters the scanners an engine calls went over: from where each call began to where its
	/// scan matched or refused, and what each scan gave back on the way (ScanWriter.Counted). A rule the engine scans is one step however far it reads, and a scan begun again from
	/// every place inside a long stretch of text costs the square of its length while the steps stay linear; this
	/// holds that cost to a count, as <see cref="Scanned"/> does the engine's own runs.
	/// </summary>
	/// <remarks>
	/// One for the class, declared beside the failure (CSharpEmitter), and not one for each machine: a machine of lowered
	/// methods alone writes its calls of the scanners as an engine does, and declares none of the engine's fields.
	/// </remarks>
	const string Recognized = "Recognized" + CSharpEmitter.NameMark;

	/// <summary>
	/// Keeps where a scan the engine calls begins, for <see cref="CountRecognized"/>, where the call is written as
	/// an assignment to the position and the position it began at is not there to read after it.
	/// </summary>
	/// <param name="writer">Where the call is being written, right before it.</param>
	void KeepRecognizedFrom(Writer writer)
	{
		if (!CountsRules)
			return;

		writer.Line("#if DOTGRAM_COUNTS");
		writer.Line("var recognizedFrom = p;");
		writer.Line("#endif");
	}

	/// <summary>Counts the characters a scan the engine called went over (<see cref="Recognized"/>).</summary>
	/// <param name="writer">Where the call is being written, right after it.</param>
	/// <param name="from">The position the scan began at.</param>
	/// <param name="scanned">What the scanner answered: where it matched, or the negated place it refused at.</param>
	void CountRecognized(Writer writer, string from, string scanned)
	{
		if (!CountsRules)
			return;

		writer.Line("#if DOTGRAM_COUNTS");
		writer.Line(scanned == "p" ? $"{Recognized} += p - {from};" : $"{Recognized} += ({scanned} < 0 ? -1 - {scanned} : {scanned}) - {from};");
		CountLimit(writer);
		writer.Line("#endif");
	}

	/// <summary>Keeps where a search the engine makes for the end of its turns begins, for <see cref="CountSkipped"/>.</summary>
	/// <param name="writer">Where the search is being written, before the position moves.</param>
	/// <param name="recognized">Whether the search is the engine's, whose characters <see cref="Recognized"/> counts.</param>
	void KeepSkippedFrom(Writer writer, bool recognized)
	{
		if (!CountsRules || !recognized)
			return;

		writer.Line("#if DOTGRAM_COUNTS");
		writer.Line("var skippedFrom = p;");
		writer.Line("#endif");
	}

	/// <summary>
	/// Counts the characters a search the engine made went over in place of its turns (<see cref="Recognized"/>):
	/// they are the turns' characters, read in one go.
	/// </summary>
	/// <param name="writer">Where the search is being written, after the position moved.</param>
	/// <param name="recognized">Whether the search is the engine's.</param>
	void CountSkipped(Writer writer, bool recognized)
	{
		if (!CountsRules || !recognized)
			return;

		writer.Line("#if DOTGRAM_COUNTS");
		writer.Line($"{Recognized} += p - skippedFrom;");
		CountLimit(writer);
		writer.Line("#endif");
	}

	/// <summary>Counts a step of the engine (<see cref="Stepped"/>): a call of a rule, or a failure gone back from.</summary>
	/// <param name="writer">Where the call or the failure is being written.</param>
	void CountStep(Writer writer)
	{
		CountScanned(writer, Stepped);
	}
}
