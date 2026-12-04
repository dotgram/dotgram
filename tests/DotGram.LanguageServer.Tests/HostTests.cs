using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;

using DotGram.Language;

using Xunit;

namespace DotGram.LanguageServer.Tests;

/// <summary>
/// A grammar's host found without a build: in the workspace folder's C# that declares grammars, read
/// as the generator reads it — its <c>Lexical</c>, what it includes, and a C# name in the grammar
/// going to its declaration.
/// </summary>
public sealed class HostTests : IDisposable
{
	readonly string _folder = Path.Combine(Path.GetTempPath(), "DotGram.LanguageServer.Tests", Guid.NewGuid().ToString("N"));

	public HostTests()
	{
		Directory.CreateDirectory(_folder);
	}

	public void Dispose()
	{
		Directory.Delete(_folder, recursive: true);
	}

	const string Hosts = """
		using DotGram;

		namespace Parsers;

		[Gram("Base.gram", DefaultAlias = "B")]
		public partial class Base;

		[Gram("Missing.gram", DefaultAlias = "C")]
		[GramSource("Letter = ['a'..'z']\n")]
		public partial class Carried;

		[Gram("Dialect.gram", Lexical = true)]
		[GramInclude(typeof(Base))]
		[GramInclude(typeof(Carried))]
		public partial class Dialect;
		""";

	const string Base    = "Word = ['a'..'z']+\n";
	const string Dialect = "trivia = [' ']*\nStart = B.Word & C.Letter\nparse Start\n";

	[Fact]
	public async Task The_playground_grammars_find_their_hosts_and_their_csharp()
	{
		var project = Path.Combine(LspClient.SourceRoot(), "tests", "DotGram.VisualStudio.Tests");
		var path    = Path.Combine(project, "Playground", "VisualStudioToolingPlayground.gram");
		var text    = File.ReadAllText(path);
		var uri     = LspClient.Uri(path);

		await using var client = await LspClient.StartAsync(new ServerOptions(), project);

		await client.OpenAsync(uri, text);

		var session = client.Server.Document(uri)!.Session;

		await ResolvedAsync(client, session);

		// F12 on a C# name in the grammar: the host's method, in the host's file.
		var raise      = text.IndexOf("Raise(", StringComparison.Ordinal);
		var definition = await client.RequestAsync("textDocument/definition", LspClient.At(uri, text, raise + 1));
		var target     = definition.EnumerateArray().Single();
		var host       = Path.Combine(project, "Playground", "VisualStudioToolingPlayground.gram.cs");

		Assert.Equal(LspClient.Uri(host), target.GetProperty("uri").GetString());
		Assert.Equal(
			File.ReadAllLines(host).Select((line, index) => (line, index)).First(static pair => pair.line.Contains("static decimal Raise(", StringComparison.Ordinal)).index,
			target.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());

		// Completion in the grammar's C#, from Roslyn: the members of a framework type.
		var math       = text.IndexOf("decimal.Parse", StringComparison.Ordinal);
		var completion = await client.RequestAsync("textDocument/completion", LspClient.At(uri, text, math + "decimal.".Length));

		Assert.Contains("Parse", completion.GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("label").GetString()));

		// Quick Info there, from Roslyn too.
		var hover = await client.RequestAsync("textDocument/hover", LspClient.At(uri, text, math + "decimal.".Length + 1));

		Assert.Contains("```csharp", hover.GetProperty("contents").GetProperty("value").GetString(), StringComparison.Ordinal);
	}

	[Fact]
	public async Task A_host_in_the_folder_gives_its_options_and_what_it_includes()
	{
		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), Hosts);
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), Dialect);

		var uri = LspClient.Uri(Path.Combine(_folder, "Dialect.gram"));

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.OpenAsync(uri, Dialect);

		var result  = await ResolvedAsync(client, client.Server.Document(uri)!.Session);
		var context = result.Resolution.Context!.Value;

		Assert.True(context.Lexical);
		Assert.Equal(["B", "C"], context.Included.Select(static item => item.Name));

		// Into the included grammar's file, and into the read-only copy of the one only a class carries.
		var word   = await client.RequestAsync("textDocument/definition", LspClient.At(uri, Dialect, Dialect.IndexOf("Word", StringComparison.Ordinal)));
		var letter = await client.RequestAsync("textDocument/definition", LspClient.At(uri, Dialect, Dialect.IndexOf("Letter", StringComparison.Ordinal)));

		Assert.Equal(LspClient.Uri(Path.Combine(_folder, "Base.gram")), word.EnumerateArray().Single().GetProperty("uri").GetString());

		var copy = FileUris.ToPath(letter.EnumerateArray().Single().GetProperty("uri").GetString())!;

		Assert.Equal("Letter = ['a'..'z']\n", File.ReadAllText(copy));
		Assert.True(TempDirectoryIncludedGrammarStore.Instance.IsCopy(copy));

		// References reach into the included grammar.
		var references = await client.RequestAsync("textDocument/references", new
		{
			textDocument = new { uri },
			position     = LspClient.Position(Dialect, Dialect.IndexOf("Word", StringComparison.Ordinal)),
			context      = new { includeDeclaration = true },
		});

		Assert.Contains(LspClient.Uri(Path.Combine(_folder, "Base.gram")), references.EnumerateArray().Select(static item => item.GetProperty("uri").GetString()));

		// A rule an included grammar declares is not renamed from here.
		var rename = await client.RequestRawAsync("textDocument/prepareRename", LspClient.At(uri, Dialect, Dialect.IndexOf("Word", StringComparison.Ordinal)));

		Assert.Equal(Lsp.RequestFailed, rename.GetProperty("error").GetProperty("code").GetInt32());
	}

	[Fact]
	public async Task A_host_written_after_the_grammar_is_opened_is_found()
	{
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), Dialect);

		var uri = LspClient.Uri(Path.Combine(_folder, "Dialect.gram"));

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.OpenAsync(uri, Dialect);

		var session = client.Server.Document(uri)!.Session;

		await StateAsync(client, session, StandaloneGrammarState.NoHost);

		var hosts = Path.Combine(_folder, "Hosts.cs");

		File.WriteAllText(hosts, Hosts);

		await client.NotifyAsync("workspace/didChangeWatchedFiles", new { changes = new[] { new { uri = LspClient.Uri(hosts), type = Lsp.FileCreated } } });

		await ResolvedAsync(client, session);
	}

	[Fact]
	public async Task A_folder_past_the_cap_reads_its_grammars_as_they_stand()
	{
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), Dialect);
		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), Hosts);

		for (var index = 0; index < FolderWorkspace.MaxSourceFiles; index++)
			File.WriteAllText(Path.Combine(_folder, $"File{index}.cs"), "class C {}");

		var path = Path.Combine(_folder, "Dialect.gram");
		var uri  = LspClient.Uri(path);

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.OpenAsync(uri, Dialect);
		await client.DiagnosticsAsync(uri, 1);

		var log = await client.WaitForAsync("window/logMessage", static item =>
			item.GetProperty("message").GetString()!.Contains($"more than {FolderWorkspace.MaxSourceFiles}", StringComparison.Ordinal));

		Assert.Equal(1, log.GetProperty("message").GetString()!.Count(static character => character == '\n') + 1);
		Assert.True(client.Server.Document(uri)!.Session.Store.IsCopy(path));
	}

	/// <summary>
	/// An included grammar open in the editor is its editor's text for the grammars that include it,
	/// unsaved edits and all, and a change to its file on disk does not take that back.
	/// </summary>
	[Fact]
	public async Task An_open_included_grammar_is_its_editors_text()
	{
		const string extended = Base + "Extra = 'x'\n";
		const string uses     = "trivia = [' ']*\nStart = B.Word & B.Extra & C.Letter\nparse Start\n";

		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), Hosts);
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), uses);

		var basePath = Path.Combine(_folder, "Base.gram");
		var baseUri  = LspClient.Uri(basePath);
		var uri      = LspClient.Uri(Path.Combine(_folder, "Dialect.gram"));

		await using var client = await LspClient.StartAsync(null, _folder);

		// Opened already edited: B.Extra is in the editor and not on disk.
		await client.OpenAsync(baseUri, extended);
		await client.OpenAsync(uri, uses);

		await ResolvedAsync(client, client.Server.Document(uri)!.Session);
		await NoErrorsAsync(client, uri);

		// The file changes on disk, back to what it was; the editor's text stays what B is.
		File.WriteAllText(basePath, Base);
		await client.NotifyAsync("workspace/didChangeWatchedFiles", new { changes = new[] { new { uri = baseUri, type = Lsp.FileChanged } } });
		await client.NotifyAsync("textDocument/didChange", new
		{
			textDocument   = new { uri, version = 2 },
			contentChanges = new[] { new { text = uses + "// edited\n" } },
		});

		await client.DiagnosticsAsync(uri, 2);
		await NoErrorsAsync(client, uri);
	}

	/// <summary>
	/// A type built by names that cover none of its constructors, which the build refuses (GRAM4008) whether
	/// it has settable properties or not, as it cannot be made without arguments: the editor resolves no C#
	/// type a grammar names, so it leaves both to the build alike, and says nothing of either.
	/// </summary>
	[Fact]
	public async Task A_type_made_only_with_arguments_is_left_to_the_build()
	{
		const string hosts = """
			using DotGram;

			namespace Parsers;

			public sealed class Settable { public Settable(string x, string y = "d") { X = x; } public string X { get; set; } public string Y { get; set; } = ""; }

			public sealed class Bare { public Bare(string x, string y = "d") { } }

			[Gram("Settable.gram")]
			public partial class SettableHost;

			[Gram("Bare.gram")]
			public partial class BareHost;
			""";

		string[] types = ["Settable", "Bare"];

		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), hosts);

		foreach (var type in types)
			File.WriteAllText(Path.Combine(_folder, type + ".gram"), Grammar(type));

		await using var client = await LspClient.StartAsync(null, _folder);

		foreach (var type in types)
		{
			var uri = LspClient.Uri(Path.Combine(_folder, type + ".gram"));

			await client.OpenAsync(uri, Grammar(type));
			await ResolvedAsync(client, client.Server.Document(uri)!.Session);
			await NoErrorsAsync(client, uri);
		}

		static string Grammar(string type)
		{
			return $"Num = ['0'..'9']+\nG : @{type} = x: Num\nparse G\n";
		}
	}

	static async Task NoErrorsAsync(LspClient client, string uri)
	{
		var session = client.Server.Document(uri)!.Session;

		// The host's resolution and the analyses it starts settle; then the last published is the truth.
		await client.UntilAsync(
			() => session.Result?.Document.Diagnostics.Any(static diagnostic => diagnostic.Severity == DotGram.Grammar.GramSeverity.Error) == false,
			() => "The grammar still has errors: " + string.Join("; ", session.Result?.Document.Diagnostics.Select(static diagnostic => diagnostic.Message) ?? []));

		Assert.DoesNotContain(
			session.Result!.Document.Diagnostics,
			static diagnostic => diagnostic.Severity == DotGram.Grammar.GramSeverity.Error);
	}

	/// <summary>Links back up the folder are not followed: the walk ends, and the grammar is told about.</summary>
	[Fact]
	public async Task A_link_to_a_parent_folder_is_not_followed()
	{
		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), Hosts);
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), Dialect);

		try
		{
			// Two, so that a walk that follows them meets every path through both: 2^n folders n deep.
			Directory.CreateSymbolicLink(Path.Combine(_folder, "loop"), _folder);
			Directory.CreateSymbolicLink(Path.Combine(_folder, "again"), _folder);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			Assert.Skip("This machine does not let a test make a link: " + exception.Message);
		}

		var uri = LspClient.Uri(Path.Combine(_folder, "Dialect.gram"));

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.OpenAsync(uri, Dialect);
		await ResolvedAsync(client, client.Server.Document(uri)!.Session);
	}

	/// <summary>
	/// A workspace whose reading stalls — an enumeration of a network share that does not come back — is
	/// given up after its time, said so, and read as it stands; what the reading finds later is dropped.
	/// </summary>
	[Fact]
	public void A_reading_that_stalls_is_given_up()
	{
		string? said = null;

		var stalled = new ManualResetEventSlim(false);
		var read    = FolderWorkspace.Load(
			(_, cancellationToken) =>
			{
				stalled.Wait(LspClient.Timeout);
				return FolderWorkspace.Create([_folder], static _ => { }, cancellationToken);
			},
			message => said = message,
			TimeSpan.FromMilliseconds(300));

		Assert.False(read.Hosts);
		Assert.False(stalled.IsSet);
		Assert.Contains("took longer than", said, StringComparison.Ordinal);

		stalled.Set();
	}

	/// <summary>
	/// Two analyses of one version — before its host was found and after — are told in the order they
	/// were made: the last diagnostics the client has for the version are the host's.
	/// </summary>
	[Fact]
	public async Task Two_analyses_of_one_version_are_told_in_order()
	{
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), Dialect);

		var uri = LspClient.Uri(Path.Combine(_folder, "Dialect.gram"));

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.OpenAsync(uri, Dialect);

		var session = client.Server.Document(uri)!.Session;

		await StateAsync(client, session, StandaloneGrammarState.NoHost);

		var hosts = Path.Combine(_folder, "Hosts.cs");

		File.WriteAllText(hosts, Hosts);
		await client.NotifyAsync("workspace/didChangeWatchedFiles", new { changes = new[] { new { uri = LspClient.Uri(hosts), type = Lsp.FileCreated } } });

		var resolved = await ResolvedAsync(client, session);

		await client.SettleAsync();

		var told = client.Notifications("textDocument/publishDiagnostics")
			.Where(item => item.GetProperty("uri").GetString() == uri)
			.ToArray();

		Assert.True(told.Length >= 2, $"The version was told about {told.Length} times.");
		Assert.True(told.All(static item => item.GetProperty("version").GetInt32() == 1));
		Assert.Equal(
			resolved.Document.Diagnostics.Select(static diagnostic => diagnostic.Id),
			told[^1].GetProperty("diagnostics").EnumerateArray().Select(static diagnostic => diagnostic.GetProperty("code").GetString()));
		Assert.NotEqual(
			told[0].GetProperty("diagnostics").GetArrayLength(),
			told[^1].GetProperty("diagnostics").GetArrayLength());
	}

	/// <summary>A reading given up reads no more files: it stops at the next one.</summary>
	[Fact]
	public void A_reading_given_up_reads_no_more()
	{
		for (var index = 0; index < 3; index++)
			File.WriteAllText(Path.Combine(_folder, $"G{index}.gram"), Base);

		using var cancellation = new CancellationTokenSource();
		var read = 0;

		Assert.Throws<OperationCanceledException>(() => FolderWorkspace.Create(
			[_folder],
			static _ => { },
			cancellation.Token,
			read: path =>
			{
				read++;
				cancellation.Cancel();
				return File.ReadAllText(path);
			}));

		Assert.Equal(1, read);
	}

	/// <summary>
	/// A watched file whose read never ends — a pipe here, a share that does not answer elsewhere —
	/// holds up neither the other updates nor the texts behind them: a hundred edits of an open grammar
	/// and its close leave none of its texts alive.
	/// </summary>
	[Fact]
	public async Task A_read_that_stalls_holds_no_edited_text()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "A file whose read blocks is a named pipe, made with mkfifo.");

		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), Hosts);
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);

		var basePath = Path.Combine(_folder, "Base.gram");
		var uri      = LspClient.Uri(basePath);
		var pipe     = Path.Combine(_folder, "Stalled.cs");

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.Server.Folder.WaitAsync(LspClient.Timeout, TestContext.Current.CancellationToken);

		using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", pipe))
			await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);

		try
		{
			await client.NotifyAsync("workspace/didChangeWatchedFiles", new { changes = new[] { new { uri = LspClient.Uri(pipe), type = Lsp.FileCreated } } });
			await client.OpenAsync(uri, Base);

			var texts = await EditAsync(client, uri, 100);

			await client.NotifyAsync("textDocument/didClose", new { textDocument = new { uri } });
			await client.SettleAsync();

			// The workspace keeps one text of the closed grammar, the last, until its file is read again;
			// anything else holding one is a leak. Work set going before the close that the settle does not
			// see may still hold a text for a moment after it, and a single collection then counts it: a
			// collection is asked for again until no more than the one is left, or the bound passes, and a
			// text held that long is one kept, not one not let go yet.
			var alive    = 0;
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);

			do
			{
				GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
				GC.WaitForPendingFinalizers();
				GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

				alive = texts.Count(static text => text.TryGetTarget(out _));

				if (alive <= 1)
					break;

				await Task.Delay(50, TestContext.Current.CancellationToken);
			}
			while (DateTime.UtcNow < deadline);

			Assert.True(alive <= 1, $"{alive} of 100 edited texts are still alive after 10 s.");
		}
		finally
		{
			// The read is let go: a writer that opens the pipe and closes it ends it.
			await File.WriteAllTextAsync(pipe, "", TestContext.Current.CancellationToken);
		}
	}

	/// <summary>
	/// A grammar whose host is followed, closed: nothing the session set going keeps it — the wait
	/// before a grammar still without its host is told about as it stands, twenty seconds, among it — so
	/// its versions are let go at once, not when the waits end.
	/// </summary>
	[Fact]
	public async Task A_closed_grammar_is_let_go_at_once()
	{
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), Dialect);

		var uri = LspClient.Uri(Path.Combine(_folder, "Dialect.gram"));

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.OpenAsync(uri, Dialect);
		await StateAsync(client, client.Server.Document(uri)!.Session, StandaloneGrammarState.NoHost);

		var document = Weak(client, uri);

		await client.NotifyAsync("textDocument/didClose", new { textDocument = new { uri } });
		await client.SettleAsync();

		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);

		while (Alive(document) && DateTime.UtcNow < deadline)
		{
			GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
			GC.WaitForPendingFinalizers();
			await Task.Delay(50, TestContext.Current.CancellationToken);
		}

		Assert.False(Alive(document), "The closed grammar is still alive 5 s after its close.");
	}

	/// <summary>
	/// Whether the document is still alive, asked in a frame of its own: the target a check takes out
	/// is a temporary the test's own frame would otherwise keep, and with it the document.
	/// </summary>
	[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
	static bool Alive(WeakReference<OpenGrammar> document)
	{
		return document.TryGetTarget(out _);
	}

	/// <summary>The open document, held weakly; not inlined, so that no local of the test holds it.</summary>
	[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
	static WeakReference<OpenGrammar> Weak(LspClient client, string uri)
	{
		return new WeakReference<OpenGrammar>(client.Server.Document(uri)!);
	}

	/// <summary>Edits an open document so many times and returns its texts, held weakly.</summary>
	static async Task<List<WeakReference<Microsoft.CodeAnalysis.Text.SourceText>>> EditAsync(LspClient client, string uri, int count)
	{
		var texts = new List<WeakReference<Microsoft.CodeAnalysis.Text.SourceText>>();

		for (var version = 2; version < 2 + count; version++)
		{
			await client.NotifyAsync("textDocument/didChange", new
			{
				textDocument   = new { uri, version },
				contentChanges = new[] { new { range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 0 } }, text = " " } },
			});

			while (client.Server.Document(uri)?.Current.Number != version)
				await Task.Delay(1, TestContext.Current.CancellationToken);

			texts.Add(new WeakReference<Microsoft.CodeAnalysis.Text.SourceText>(client.Server.Document(uri)!.Current.Text));
		}

		return texts;
	}

	/// <summary>
	/// Where the file system ignores case, two spellings of one file are one file to the updates too: a
	/// read of <c>Base.gram</c> that ends after a later read of <c>base.gram</c> does not overwrite it.
	/// The file system's comparer is the test's here, case-insensitive on any machine.
	/// </summary>
	[Fact]
	public async Task Two_spellings_of_one_file_are_one_file_to_the_updates()
	{
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), Base);

		var upper     = Path.Combine(_folder, "Base.gram");
		var lower     = Path.Combine(_folder, "base.gram");
		var workspace = FolderWorkspace.Create([_folder], static _ => { }, TestContext.Current.CancellationToken, paths: StringComparer.OrdinalIgnoreCase);
		var older     = new ManualResetEventSlim(false);
		var reading   = new ManualResetEventSlim(false);
		var updates   = new WorkspaceUpdates(
			() => Task.FromResult(workspace),
			static exception => Assert.Fail(exception.ToString()),
			StringComparer.OrdinalIgnoreCase,
			path =>
			{
				if (path != upper)
					return "Word = 'newer'\n";

				// The older read, held until the newer one is applied.
				reading.Set();
				older.Wait(LspClient.Timeout);
				return "Word = 'older'\n";
			});

		updates.FileChanged(upper, deleted: false);
		reading.Wait(LspClient.Timeout, TestContext.Current.CancellationToken);
		updates.FileChanged(lower, deleted: false);

		await WaitUntilAsync(async () => await GrammarTextAsync(workspace, upper) == "Word = 'newer'\n");

		older.Set();

		// The older read has ended, and was dropped: what is applied stays the newer text.
		await WaitUntilAsync(() => Task.FromResult(updates.Reading == 0));
		await updates.Drained;

		Assert.Equal("Word = 'newer'\n", await GrammarTextAsync(workspace, upper));
	}

	/// <summary>A watched file in a folder the walk skips is not read at all, not even off the queue.</summary>
	[Fact]
	public async Task A_watched_file_the_workspace_ignores_is_not_read()
	{
		Directory.CreateDirectory(Path.Combine(_folder, "obj"));
		File.WriteAllText(Path.Combine(_folder, "obj", "Generated.cs"), Hosts);
		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), Hosts);

		var workspace = FolderWorkspace.Create([_folder], static _ => { }, TestContext.Current.CancellationToken);
		var read      = new List<string>();
		var updates   = new WorkspaceUpdates(
			() => Task.FromResult(workspace),
			static exception => Assert.Fail(exception.ToString()),
			FolderWorkspace.PathComparer,
			path =>
			{
				lock (read)
					read.Add(path);

				return File.ReadAllText(path);
			});

		updates.FileChanged(Path.Combine(_folder, "obj", "Generated.cs"), deleted: false);
		updates.FileChanged(Path.Combine(_folder, "Hosts.cs"), deleted: false);

		await WaitUntilAsync(() => Task.FromResult(updates.Reading == 0));
		await updates.Drained;

		Assert.Equal([Path.Combine(_folder, "Hosts.cs")], read);
	}

	static async Task<string?> GrammarTextAsync(FolderWorkspace workspace, string path)
	{
		var document = workspace.Workspace.CurrentSolution.Projects.SelectMany(static project => project.AdditionalDocuments)
			.SingleOrDefault(item => string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase));

		return document is null ? null : (await document.GetTextAsync(TestContext.Current.CancellationToken)).ToString();
	}

	static async Task WaitUntilAsync(Func<Task<bool>> condition)
	{
		var deadline = DateTime.UtcNow + LspClient.Timeout;

		while (!await condition())
		{
			Assert.True(DateTime.UtcNow < deadline, "The condition did not come true.");
			await Task.Delay(5, TestContext.Current.CancellationToken);
		}
	}

	/// <summary>A folder that holds more entries than the walk looks at is given up, and said so.</summary>
	[Fact]
	public void A_walk_past_its_bound_gives_the_folders_up()
	{
		for (var index = 0; index < 10; index++)
			File.WriteAllText(Path.Combine(_folder, $"File{index}.txt"), "");

		string? said = null;

		var workspace = FolderWorkspace.Create([_folder], message => said = message, TestContext.Current.CancellationToken, maxEntries: 5);

		Assert.False(workspace.Hosts);
		Assert.Contains("more than 5 files and folders", said, StringComparison.Ordinal);
	}

	/// <summary>Two C# files whose names differ in case are two files where the file system says so.</summary>
	[Fact]
	public async Task Files_whose_names_differ_in_case_are_two_on_a_case_sensitive_system()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "The file system ignores case.");

		var upper = Path.Combine(_folder, "Hosts.cs");
		var lower = Path.Combine(_folder, "hosts.cs");

		File.WriteAllText(upper, Hosts);

		var workspace = FolderWorkspace.Create([_folder], static _ => { }, TestContext.Current.CancellationToken);

		File.WriteAllText(lower, "[DotGram.Gram(\"Other.gram\")] partial class Other;");
		workspace.FileChanged(lower, deleted: false);

		var documents = workspace.Workspace.CurrentSolution.Projects.SelectMany(static project => project.Documents)
			.Where(static document => document.FilePath is not null)
			.ToDictionary(static document => document.FilePath!, StringComparer.Ordinal);

		Assert.Equal(Hosts, (await documents[upper].GetTextAsync(TestContext.Current.CancellationToken)).ToString());
		Assert.True(documents.ContainsKey(lower));
	}

	/// <summary>
	/// Go To Definition into an included grammar lands where the protocol counts the line: a U+2028
	/// in a comment there breaks a line for Roslyn and not for the client.
	/// </summary>
	[Fact]
	public async Task A_definition_in_an_included_grammar_is_on_the_clients_line()
	{
		const string withSeparator = "// one\u2028two\nWord = ['a'..'z']+\n";

		File.WriteAllText(Path.Combine(_folder, "Hosts.cs"), Hosts);
		File.WriteAllText(Path.Combine(_folder, "Base.gram"), withSeparator);
		File.WriteAllText(Path.Combine(_folder, "Dialect.gram"), Dialect);

		var uri = LspClient.Uri(Path.Combine(_folder, "Dialect.gram"));

		await using var client = await LspClient.StartAsync(null, _folder);

		await client.OpenAsync(uri, Dialect);
		await ResolvedAsync(client, client.Server.Document(uri)!.Session);

		var definition = await client.RequestAsync("textDocument/definition", LspClient.At(uri, Dialect, Dialect.IndexOf("Word", StringComparison.Ordinal)));
		var start      = definition.EnumerateArray().Single().GetProperty("range").GetProperty("start");

		Assert.Equal(1, start.GetProperty("line").GetInt32());
		Assert.Equal(0, start.GetProperty("character").GetInt32());
	}

	/// <summary>
	/// A grammar closed before the server started it — the folders were still being read — is never
	/// started: nothing is analysed, followed or told of it.
	/// </summary>
	[Fact]
	public async Task A_grammar_closed_before_it_starts_is_never_started()
	{
		await using var client = await LspClient.StartAsync();

		var workspace = FolderWorkspace.Empty();
		var document  = new OpenGrammar(
			"untitled:Closed.gram", null, new GramVersion(1, Microsoft.CodeAnalysis.Text.SourceText.From(Dialect)), client.Server);
		var told      = 0;

		document.Close(() => told++);

		Assert.False(document.Start(workspace));
		Assert.Equal(1, told);

		await client.SettleAsync();

		Assert.Null(document.Session.Result);
	}

	internal static async Task<GramAnalysisResult<GramVersion>> ResolvedAsync(LspClient client, GramAnalysisSession<GramVersion> session)
	{
		return await StateAsync(client, session, StandaloneGrammarState.Resolved);
	}

	/// <summary>The session's last published analysis once it was made with its host in a state.</summary>
	internal static async Task<GramAnalysisResult<GramVersion>> StateAsync(LspClient client, GramAnalysisSession<GramVersion> session, StandaloneGrammarState state)
	{
		GramAnalysisResult<GramVersion>? found = null;

		await client.UntilAsync(
			() => (found = session.Result) is { } result && result.Resolution.State == state,
			() => $"The host is {session.Resolution.State}, not {state}.");

		return found!;
	}
}
