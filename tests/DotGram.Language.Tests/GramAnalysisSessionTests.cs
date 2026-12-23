using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using DotGram.Tests;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

using Xunit;

namespace DotGram.Language.Tests;

/// <summary>
/// The analysis session's lifecycle, on a clock the test moves: what is analysed after a burst of
/// typing, what is dropped as stale, when the grammar's host is looked for, and when a grammar whose
/// host is not settled is told about as it stands.
/// </summary>
public sealed class GramAnalysisSessionTests
{
	const string FilePath = @"P:\Parsers\Dialect.gram";

	[Fact]
	public void Rapid_edits_publish_only_the_last_version()
	{
		var host    = new FakeHost("A = 'a'");
		var session = host.Session();
		var changed = new List<FakeVersion>();

		session.Changed += changed.Add;

		var first  = host.Edit(session, "A = 'b'");
		host.Scheduler.Advance(100);
		var second = host.Edit(session, "A = 'c'");
		host.Scheduler.Advance(100);
		var last   = host.Edit(session, "A = 'd'");

		Assert.Empty(host.Analysed);

		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Equal(["A = 'd'"], host.Analysed.Select(static item => item.Text));
		Assert.Same(last, session.Result?.Version);
		Assert.True(session.Result!.Timing.Published);
		Assert.Equal("A = 'd'".Length, session.Result.Timing.TextLength);

		// Each edit is told about at once, its analysis carried over; only the last is told about again.
		Assert.Equal([first, second, last, last], changed);
		Assert.Same(host.Documents[0], session.Document(last));
	}

	/// <summary>
	/// A question about a version the document has moved past is answered with nothing, and does not
	/// start that version's analysis in place of the current one's.
	/// </summary>
	[Fact]
	public void Asking_about_a_superseded_version_leaves_the_current_analysis_alone()
	{
		var host    = new FakeHost("A = 'a'");
		var session = host.Session();
		var first   = host.Edit(session, "A = 'b'");
		var last    = host.Edit(session, "A = 'c'");

		Assert.Empty(session.Document(first).Classifications);

		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Equal(["A = 'c'"], host.Analysed.Select(static item => item.Text));
		Assert.Same(last, session.Result?.Version);
	}

	/// <summary>
	/// What an analysis published is told about on the editor's main thread, where its taggers and
	/// its dropdown bar may be touched: the host raises the event there, not the session after
	/// awaiting the host, whose switch of thread would not carry over.
	/// </summary>
	[Fact]
	public void Changed_after_an_analysis_is_raised_on_the_editors_main_thread()
	{
		using var main   = new MainThread();
		using var raised = new ManualResetEventSlim();
		var host    = new FakeHost("A = 'a'") { Main = main };
		var session = host.Session();
		int? thread = null;

		session.Changed += _ =>
		{
			thread = Environment.CurrentManagedThreadId;
			raised.Set();
		};

		session.Document(host.Current);

		Assert.True(OwnClock.Within(TimeSpan.FromSeconds(30), left => raised.Wait(left, TestContext.Current.CancellationToken)));
		Assert.Equal(main.ManagedThreadId, thread);
	}

	[Fact]
	public void A_result_for_a_superseded_version_is_dropped()
	{
		var host     = new FakeHost("A = 'a'");
		var session  = host.Session();
		var timings  = new List<GramAnalysisTiming>();
		FakeVersion? newer = null;

		session.Analyzed += timings.Add;

		// The buffer moves on while the first analysis runs.
		host.During = text =>
		{
			if (text == "A = 'b'")
				newer = host.Advance("A = 'c'");
		};

		var stale = host.Edit(session, "A = 'b'");
		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Null(session.Result);
		Assert.Equal([false], timings.Select(static timing => timing.Published));
		Assert.Empty(session.Document(stale).Classifications);

		host.During = null;
		session.Edited(stale, newer!);
		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Same(newer, session.Result?.Version);
		Assert.Equal([false, true], timings.Select(static timing => timing.Published));
	}

	/// <summary>
	/// An analysis an edit cancels while it runs is not published, and what it cost is still
	/// reported, as dropped.
	/// </summary>
	[Fact]
	public void An_analysis_an_edit_cancels_is_reported_as_dropped()
	{
		var host    = new FakeHost("A = 'a'");
		var session = host.Session();
		var timings = new List<GramAnalysisTiming>();
		FakeVersion? newer = null;

		session.Analyzed += timings.Add;

		var stale = host.Edit(session, "A = 'b'");

		// The edit arrives while the analysis of the version before it runs.
		host.During = text =>
		{
			if (text == "A = 'b'")
				newer = host.Edit(session, "A = 'c'");
		};

		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Null(session.Result);
		Assert.Equal([false], timings.Select(static timing => timing.Published));

		host.During = null;
		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Same(newer, session.Result?.Version);
		Assert.Equal([false, true], timings.Select(static timing => timing.Published));
		Assert.Equal(["A = 'b'", "A = 'c'"], host.Analysed.Select(static item => item.Text));
		Assert.NotSame(stale, session.Result?.Version);
	}

	/// <summary>
	/// The same through the session's own analysis: the token reaches the compile, which ends without
	/// answering, and the analysis is reported as dropped, not as a failure.
	/// </summary>
	[Fact]
	public void A_compile_an_edit_cancels_ends_and_is_reported_as_dropped()
	{
		var host    = new FakeHost("A = 'a'") { Compiles = true };
		var session = host.Session();
		var timings = new List<GramAnalysisTiming>();
		FakeVersion? newer = null;

		session.Analyzed += timings.Add;

		host.Edit(session, "A = 'b'");

		host.During = text =>
		{
			if (text == "A = 'b'")
				newer = host.Edit(session, "A = 'c'");
		};

		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Null(session.Result);
		Assert.Equal(["A = 'b'"], host.Ended);
		Assert.Equal([false], timings.Select(static timing => timing.Published));
		Assert.Empty(host.Reported);

		host.During = null;
		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Same(newer, session.Result?.Version);
		Assert.Equal([false, true], timings.Select(static timing => timing.Published));
	}

	[Fact]
	public void A_burst_of_solution_changes_looks_for_the_host_once()
	{
		var host    = new FakeHost("A = 'a'") { Resolution = Resolved() };
		var session = host.Session();

		Assert.True(session.Follow(FilePath));
		host.Scheduler.Advance(0);
		Assert.Equal(1, host.Resolves);

		using var workspace = new AdhocWorkspace();
		var solution = workspace.CurrentSolution;
		var project  = ProjectId.CreateNewId();

		// The solution reloaded, a project added, the host's declaration edited, within half a second.
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(WorkspaceChangeKind.SolutionReloaded, solution, solution));
		host.Scheduler.Advance(200);
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(WorkspaceChangeKind.ProjectChanged, solution, solution, Watched));
		host.Scheduler.Advance(200);
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(
			WorkspaceChangeKind.DocumentChanged, solution, solution, project, HostDeclaration));

		host.Scheduler.Advance(GramAnalysisSession.ResolveDelayMilliseconds - 1);
		Assert.Equal(1, host.Resolves);

		host.Scheduler.Advance(1);
		Assert.Equal(2, host.Resolves);

		// A change to a project the grammar has nothing to do with looks for nothing.
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(WorkspaceChangeKind.ProjectChanged, solution, solution, project));
		host.Scheduler.Advance(GramAnalysisSession.ResolveDelayMilliseconds * 4);
		Assert.Equal(2, host.Resolves);
	}

	[Fact]
	public void An_edit_while_the_host_is_not_ready_asks_the_document_before_the_solution()
	{
		var project = Watched;
		var host    = new FakeHost("A = 'a'") { Resolution = StandaloneGrammarResolution.NotReadyIn(project), MayHost = false };
		var session = host.Session();

		session.Follow(FilePath);
		host.Scheduler.Advance(0);

		using var workspace = new AdhocWorkspace();
		var solution = workspace.CurrentSolution;
		var edited   = DocumentId.CreateNewId(project);

		// Past the retries, so that only the edit can ask again.
		host.Scheduler.Advance(60_000);
		var before = host.Resolves;

		session.WorkspaceChanged(new WorkspaceChangeEventArgs(WorkspaceChangeKind.DocumentChanged, solution, solution, project, edited));
		host.Scheduler.Advance(GramAnalysisSession.ResolveDelayMilliseconds);

		Assert.Equal([edited], host.Asked.Single());
		Assert.Equal(before, host.Resolves);

		host.MayHost = true;
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(WorkspaceChangeKind.DocumentChanged, solution, solution, project, edited));
		host.Scheduler.Advance(GramAnalysisSession.ResolveDelayMilliseconds);

		Assert.Equal(before + 1, host.Resolves);
	}

	[Fact]
	public void A_host_not_found_is_asked_again_and_the_grammar_told_about_as_it_stands_after_the_settling_time()
	{
		var host    = new FakeHost("A = 'a'") { Resolution = StandaloneGrammarResolution.NotReady };
		var session = host.Session();

		session.Follow(FilePath);
		host.Scheduler.Advance(0);
		session.Document(host.Current);
		host.Scheduler.Advance(0);

		// Quiet about what depends on the includes while the host may yet be found.
		Assert.Equal([true], host.Analysed.Select(static item => item.Suppressed));

		// Asked again after 1, 2, 4, 8 and 16 seconds, and then not again until something changes.
		var asked = new List<long>();
		for (var second = 1; second <= 40; second++)
		{
			var before = host.Resolves;
			host.Scheduler.Advance(1000);
			if (host.Resolves > before)
				asked.Add(host.Scheduler.Now / 1000);
		}

		Assert.Equal([1L, 3L, 7L, 15L, 31L], asked);

		// After twenty seconds the grammar is analysed once more, as it stands.
		Assert.Equal([true, false], host.Analysed.Select(static item => item.Suppressed));
	}

	[Fact]
	public void A_host_found_after_the_grammar_was_analysed_analyses_it_again_with_what_it_includes()
	{
		var host    = new FakeHost("A = 'a'") { Resolution = StandaloneGrammarResolution.NotReady };
		var session = host.Session();

		session.Follow(FilePath);
		host.Scheduler.Advance(0);
		session.Document(host.Current);
		host.Scheduler.Advance(0);

		host.Resolution = Resolved();
		host.Scheduler.Advance(1000);

		Assert.Equal(2, host.Analysed.Count);
		Assert.False(host.Analysed[1].Suppressed);
		Assert.NotNull(host.Analysed[1].Context);
		Assert.Equal(StandaloneGrammarState.Resolved, session.Result?.Resolution.State);
	}

	[Fact]
	public void A_copy_never_looks_for_a_host()
	{
		var host    = new FakeHost("A = 'a'") { Resolution = Resolved() };
		var session = host.Session();
		var copy    = host.Store.PathToOpen(new StandaloneIncludedGrammar("Sql92", "W = 'w'", null))!;

		Assert.False(session.Follow(copy));
		host.Scheduler.Advance(60_000);
		session.Document(host.Current);
		host.Scheduler.Advance(0);

		Assert.Equal(0, host.Resolves);
		Assert.Equal([true], host.Analysed.Select(static item => item.Suppressed));

		using var workspace = new AdhocWorkspace();
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(
			WorkspaceChangeKind.SolutionChanged, workspace.CurrentSolution, workspace.CurrentSolution));
		host.Scheduler.Advance(60_000);

		Assert.Equal(0, host.Resolves);
	}

	[Fact]
	public void A_closed_document_looks_for_nothing_more()
	{
		var host    = new FakeHost("A = 'a'") { Resolution = StandaloneGrammarResolution.NotReady };
		var session = host.Session();

		session.Follow(FilePath);
		host.Scheduler.Advance(0);
		session.Close();
		host.Scheduler.Advance(60_000);

		Assert.Equal(1, host.Resolves);
	}

	[Fact]
	public void The_real_analysis_reports_its_parts_and_publishes_the_document()
	{
		var host    = new FakeHost("Digits = ['0'..'9']+\nparse Digits");
		var session = new GramAnalysisSession<FakeVersion>(host);

		session.Document(host.Current);
		host.Scheduler.Advance(0);

		var result = Assert.IsType<GramAnalysisResult<FakeVersion>>(session.Result);

		Assert.NotEmpty(result.Document.Classifications);
		Assert.True(result.Timing.Compile > TimeSpan.Zero);
		Assert.True(result.Timing.PostProcessing >= TimeSpan.Zero);
		Assert.True(result.Timing.AllocatedBytes > 0);
		Assert.Equal(result.Timing.Compile + result.Timing.PostProcessing, result.Timing.Total);
	}

	/// <summary>
	/// A change that comes while the first resolution reads the solution is judged against the
	/// resolution before it, which knows none of the grammars the host includes. The editor opening
	/// an included grammar with unsaved edits as a solution loads is such a change: judged again
	/// against the resolution that comes out, it sends the host to be looked for again, and the
	/// grammar is analysed with the edited text.
	/// </summary>
	[Fact]
	public async Task An_included_grammars_edit_during_the_first_resolution_is_looked_at_again()
	{
		const string edited = "Word = 'a'\nExtra = 'x'\n";

		using var workspace = new AdhocWorkspace();
		var project  = workspace.AddProject("P", LanguageNames.CSharp);
		var baseId   = DocumentId.CreateNewId(project.Id);
		var solution = workspace.CurrentSolution
			.AddAdditionalDocument(baseId, "Base.gram", SourceText.From("Word = 'a'\n"), filePath: @"P:\Parsers\Base.gram")
			.AddAdditionalDocument(DocumentId.CreateNewId(project.Id), "Dialect.gram", SourceText.From("A = B.Word\n"), filePath: FilePath);

		Assert.True(workspace.TryApplyChanges(solution));

		var host  = new FakeHost("A = B.Word\n");
		var first = new TaskCompletionSource<StandaloneGrammarResolution>();

		host.Resolve = () => host.Resolves == 1 ? first.Task : Task.FromResult(Included(project.Id, baseId, edited));

		var session = host.Session();

		session.Follow(FilePath);
		Assert.Equal(1, host.Resolves);

		// The included grammar is edited while the first resolution runs.
		var old = workspace.CurrentSolution;

		Assert.True(workspace.TryApplyChanges(old.WithAdditionalDocumentText(baseId, SourceText.From(edited))));
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(
			WorkspaceChangeKind.AdditionalDocumentChanged, old, workspace.CurrentSolution, project.Id, baseId));

		// The resolution ends with what it read before the edit.
		first.SetResult(Included(project.Id, baseId, "Word = 'a'\n"));
		await Task.Yield();
		host.Scheduler.Advance(GramAnalysisSession.ResolveDelayMilliseconds);

		Assert.Equal(2, host.Resolves);
		Assert.Equal(edited, session.Resolution.Context?.AnalysisTail);
		Assert.Equal(edited, host.Analysed[^1].Context?.AnalysisTail);
	}

	/// <summary>
	/// The same edit while the second resolution runs, the first one cancelled by a change to the
	/// solution while it was still reading: the first one's late end neither publishes nor lets go of
	/// what the second one keeps, and the second one's end with the text from before the edit sends
	/// the host to be looked for a third time, which reads the edited text.
	/// </summary>
	[Fact]
	public async Task An_included_grammars_edit_survives_the_cancelled_resolution_before()
	{
		const string original = "Word = 'a'\n";
		const string edited   = "Word = 'a'\nExtra = 'x'\n";

		using var workspace = new AdhocWorkspace();
		var project  = workspace.AddProject("P", LanguageNames.CSharp);
		var baseId   = DocumentId.CreateNewId(project.Id);
		var solution = workspace.CurrentSolution
			.AddAdditionalDocument(baseId, "Base.gram", SourceText.From(original), filePath: @"P:\Parsers\Base.gram")
			.AddAdditionalDocument(DocumentId.CreateNewId(project.Id), "Dialect.gram", SourceText.From("A = B.Word\n"), filePath: FilePath);

		Assert.True(workspace.TryApplyChanges(solution));

		var host    = new FakeHost("A = B.Word\n");
		var first   = new TaskCompletionSource<StandaloneGrammarResolution>();
		var second  = new TaskCompletionSource<StandaloneGrammarResolution>();

		host.Resolve = () => host.Resolves switch
		{
			1 => first.Task,
			2 => second.Task,
			_ => Task.FromResult(Included(project.Id, baseId, edited)),
		};

		var session = host.Session();

		session.Follow(FilePath);
		Assert.Equal(1, host.Resolves);

		// The solution changes as a whole: the first resolution is cancelled, the second one starts.
		var current = workspace.CurrentSolution;

		session.WorkspaceChanged(new WorkspaceChangeEventArgs(WorkspaceChangeKind.SolutionChanged, current, current));
		host.Scheduler.Advance(GramAnalysisSession.ResolveDelayMilliseconds);
		Assert.Equal(2, host.Resolves);

		// The included grammar is edited while the second one reads the solution.
		Assert.True(workspace.TryApplyChanges(current.WithAdditionalDocumentText(baseId, SourceText.From(edited))));
		session.WorkspaceChanged(new WorkspaceChangeEventArgs(
			WorkspaceChangeKind.AdditionalDocumentChanged, current, workspace.CurrentSolution, project.Id, baseId));

		// The cancelled one ends late, with what it read: nothing of it is published.
		first.SetResult(Included(project.Id, baseId, original));
		await Task.Yield();
		Assert.Equal(StandaloneGrammarState.NotReady, session.Resolution.State);

		// The second one ends with what it read before the edit, and the host is looked for again.
		second.SetResult(Included(project.Id, baseId, original));
		await Task.Yield();
		Assert.Equal(original, session.Resolution.Context?.AnalysisTail);

		host.Scheduler.Advance(GramAnalysisSession.ResolveDelayMilliseconds);

		Assert.Equal(3, host.Resolves);
		Assert.Equal(edited, session.Resolution.Context?.AnalysisTail);
		Assert.Equal(edited, host.Analysed[^1].Context?.AnalysisTail);
	}

	static StandaloneGrammarResolution Included(ProjectId project, DocumentId included, string tail)
	{
		return new StandaloneGrammarResolution(
			StandaloneGrammarState.Resolved,
			new StandaloneGrammarContext(tail, [new StandaloneIncludedGrammar("B", tail, @"P:\Parsers\Base.gram")]),
			[project],
			[included]);
	}

	/// <summary>
	/// An editor that moves to a new version before it tells of the edit may have that version
	/// analysed in between, a request asking about it; the edit told of late keeps that analysis.
	/// </summary>
	[Fact]
	public void An_edit_told_of_after_its_version_was_analysed_keeps_the_analysis()
	{
		var host    = new FakeHost("A = 'a'");
		var session = host.Session();
		var before  = host.Current;

		session.Document(before);

		var after = host.Advance("A = 'b'");

		session.Document(after);
		Assert.Same(after, session.Result?.Version);

		session.Edited(before, after);
		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.NotEmpty(session.Document(after).Classifications);
		Assert.Equal(["A = 'a'", "A = 'b'"], host.Analysed.Select(static item => item.Text));
	}

	/// <summary>
	/// Only the session's own cancellation is passed over: another token's, surfacing after the
	/// session's own was cancelled by the next edit, is reported like any failure.
	/// </summary>
	[Fact]
	public void A_cancellation_that_is_not_the_sessions_own_is_reported()
	{
		var host    = new FakeHost("A = 'a'");
		var session = host.Session();
		var before  = host.Current;

		session.Document(before);

		host.During = text =>
		{
			if (text != "A = 'b'")
				return;

			host.During = null;
			host.Edit(session, "A = 'c'");

			using var foreign = new CancellationTokenSource();

			foreign.Cancel();

			throw new OperationCanceledException(foreign.Token);
		};

		host.Edit(session, "A = 'b'");
		host.Scheduler.Advance(GramAnalysisSession.AnalysisDelayMilliseconds);

		Assert.Contains(host.Reported, static exception => exception is OperationCanceledException);
	}

	/// <summary>
	/// A handler's failure that leaves the process in no state to go on is not caught: here an
	/// out-of-memory wrapped in an aggregate, as a task would wrap it.
	/// </summary>
	[Fact]
	public void A_critical_failure_of_a_handler_is_not_caught()
	{
		var host    = new FakeHost("A = 'a'");
		var session = host.Session();

		session.Changed += static _ => throw new AggregateException(new OutOfMemoryException());

		Assert.Throws<AggregateException>(() => host.Edit(session, "A = 'b'"));
		Assert.Empty(host.Reported);
	}

	/// <summary>
	/// A failing handler of the analysis's timing keeps neither the analysis from being told about
	/// nor its failure from being reported under the step it broke.
	/// </summary>
	[Fact]
	public void A_failing_timing_handler_keeps_nothing_from_being_told()
	{
		var host    = new FakeHost("A = 'a'");
		var session = host.Session();
		var changed = new List<FakeVersion>();

		session.Analyzed += static _ => throw new InvalidOperationException("timing");
		session.Changed  += changed.Add;

		session.Document(host.Current);

		Assert.Equal([host.Current], changed);
		Assert.Equal(["Grammar analysis timing notification"], host.Operations);
	}

	static ProjectId Watched { get; } = ProjectId.CreateNewId();

	static DocumentId HostDeclaration { get; } = DocumentId.CreateNewId(Watched);

	static StandaloneGrammarResolution Resolved()
	{
		var included = new StandaloneIncludedGrammar("Sql92", "W = 'w'", null);

		return new StandaloneGrammarResolution(
			StandaloneGrammarState.Resolved,
			new StandaloneGrammarContext("namespace Sql92\n{\nW = 'w'\n}\n", [included]),
			[Watched],
			[HostDeclaration]);
	}

	internal sealed class FakeVersion(string text)
	{
		public string Text { get; } = text;
	}

	sealed record Analysis(string Text, StandaloneGrammarContext? Context, bool Suppressed);

	sealed class FakeHost(string text) : IGramAnalysisHost<FakeVersion>
	{
		public VirtualScheduler Scheduler { get; } = new();

		public InMemoryIncludedGrammarStore Store { get; } = new();

		public FakeVersion Current { get; private set; } = new(text);

		public string? FilePath { get; set; } = GramAnalysisSessionTests.FilePath;

		public StandaloneGrammarResolution Resolution { get; set; } = StandaloneGrammarResolution.NotReady;

		public bool MayHost { get; set; }

		public int Resolves { get; private set; }

		public List<IReadOnlyList<DocumentId>> Asked { get; } = [];

		public List<Analysis> Analysed { get; } = [];

		public List<GramDocument> Documents { get; } = [];

		public Action<string>? During { get; set; }

		public List<Exception> Reported { get; } = [];

		/// <summary>Whether the analysis is the session's own, the compile included, rather than a document made up.</summary>
		public bool Compiles { get; set; }

		/// <summary>The texts whose real analysis the token ended (<see cref="Compiles"/>).</summary>
		public List<string> Ended { get; } = [];

		IGramScheduler IGramAnalysisHost<FakeVersion>.Scheduler => Scheduler;

		IIncludedGrammarStore IGramAnalysisHost<FakeVersion>.Store => Store;

		public GramAnalysisSession<FakeVersion> Session()
		{
			return new GramAnalysisSession<FakeVersion>(this, Analyze);
		}

		public FakeVersion Advance(string next)
		{
			Current = new FakeVersion(next);
			return Current;
		}

		public FakeVersion Edit(GramAnalysisSession<FakeVersion> session, string next)
		{
			var before = Current;
			var after  = Advance(next);

			session.Edited(before, after);

			return after;
		}

		StandaloneAnalysis Analyze(
			string analysed, StandaloneGrammarContext? context, bool suppressed, GramAnalysisClock clock, CancellationToken cancellationToken)
		{
			Analysed.Add(new Analysis(analysed, context, suppressed));
			During?.Invoke(analysed);

			if (Compiles)
			{
				try
				{
					return GramAnalysisSession.Analyze(analysed, context, suppressed, clock, cancellationToken);
				}
				catch (OperationCanceledException)
				{
					Ended.Add(analysed);
					throw;
				}
			}

			// An edit during the analysis cancels the token, and the analysis stops as the compiler would.
			cancellationToken.ThrowIfCancellationRequested();

			var document = new GramDocument([new GramClassifiedSpan(0, 1, GramSyntaxKind.Identifier, null)], [], [], [], [], [], []);
			Documents.Add(document);

			return new StandaloneAnalysis(document, []);
		}

		public string Text(FakeVersion version)
		{
			return version.Text;
		}

		public GramDocument Translate(GramDocument document, FakeVersion from, FakeVersion to)
		{
			return document;
		}

		/// <summary>What a resolution answers in place of <see cref="Resolution"/>, read after it is counted.</summary>
		public Func<Task<StandaloneGrammarResolution>>? Resolve { get; set; }

		public Task<StandaloneGrammarResolution> ResolveAsync(string filePath, CancellationToken cancellationToken)
		{
			Resolves++;
			return Resolve?.Invoke() ?? Task.FromResult(Resolution);
		}

		public Task<bool> MayHostAsync(IReadOnlyList<DocumentId> documents, string filePath, CancellationToken cancellationToken)
		{
			Asked.Add(documents);
			return Task.FromResult(MayHost);
		}

		/// <summary>The editor's main thread, where the session's event is raised; on the caller's thread where null.</summary>
		public MainThread? Main { get; set; }

		public async Task RaiseAsync(Action raise, CancellationToken cancellationToken)
		{
			if (Main is not null)
				await Main.SwitchTo();

			raise();
		}

		public List<string> Operations { get; } = [];

		public void Report(string operation, Exception exception)
		{
			Operations.Add(operation);
			Reported.Add(exception);
		}
	}
}

/// <summary>A clock that moves only when told to, and runs what it starts at once, on the caller's thread.</summary>
sealed class VirtualScheduler : IGramScheduler
{
	readonly List<(long Due, long Order, TaskCompletionSource<bool> Done)> _timers = [];
	long _order;

	public long Now { get; private set; }

	public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
	{
		if (cancellationToken.IsCancellationRequested)
			return Task.FromCanceled(cancellationToken);

		var done = new TaskCompletionSource<bool>();

		cancellationToken.Register(() => done.TrySetCanceled(cancellationToken));
		_timers.Add((Now + milliseconds, _order++, done));

		return done.Task;
	}

	public void Run(Func<Task> work)
	{
		_ = work();
	}

	/// <summary>Moves the clock on, firing every timer that falls due on the way in the order it falls due.</summary>
	public void Advance(long milliseconds)
	{
		var target = Now + milliseconds;

		while (true)
		{
			_timers.RemoveAll(static timer => timer.Done.Task.IsCompleted);

			var due = _timers.Where(timer => timer.Due <= target).OrderBy(static timer => timer.Due).ThenBy(static timer => timer.Order).ToArray();

			if (due.Length == 0)
				break;

			var next = due[0];

			_timers.Remove(next);
			Now = Math.Max(Now, next.Due);
			next.Done.TrySetResult(true);
		}

		Now = target;
	}
}
