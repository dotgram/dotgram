using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;

namespace DotGram.ModeDiff;

/// <summary>What a worker is asked to read.</summary>
sealed record Request(string Method, string Text, bool OverTokensOnly);

/// <summary>
/// The parsers read in a process of their own, so that one that dies, by a stack overflow or for lack of memory, costs
/// one input. No reading is given up by the clock, so that two runs of the same sources count the same: what does not end
/// in a usable time is listed in excluded.txt.
/// </summary>
sealed class Worker : IDisposable
{
	readonly string _tokens;
	readonly string _characters;
	readonly string _host;

	Process? _process;

	public Worker(string tokens, string characters, string host)
	{
		_tokens     = tokens;
		_characters = characters;
		_host       = host;
	}

	/// <summary>
	/// The input over tokens and over characters; <see cref="Answer.Excluded"/> for a reading not asked. Every minute a
	/// reading goes on, <paramref name="id"/> is said, so that a run that does not end names what holds it.
	/// </summary>
	public (Answer Tokens, Answer Characters) Read(Request request, string id)
	{
		_process ??= Start();
		_process.StandardInput.WriteLine(JsonSerializer.Serialize(request));
		_process.StandardInput.Flush();

		var tokens     = Next(id);
		var characters = tokens == Answer.Died ? tokens : request.OverTokensOnly ? Answer.Excluded : Next(id);

		if (characters == Answer.Died)
			Stop();

		return (tokens, characters);
	}

	public void Dispose()
	{
		Stop();
	}

	Answer Next(string id)
	{
		var line = _process!.StandardOutput.ReadLineAsync();

		while (!line.Wait(TimeSpan.FromMinutes(1)))
			Console.WriteLine($"still reading: {id}");

		return line.Result is { } text ? JsonSerializer.Deserialize<Answer>(text)! : Answer.Died;
	}

	Process Start()
	{
		var start = new ProcessStartInfo(Environment.ProcessPath!)
		{
			RedirectStandardInput  = true,
			RedirectStandardOutput = true,
		};

		if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
			start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);

		start.ArgumentList.Add("--worker");
		start.ArgumentList.Add(_tokens);
		start.ArgumentList.Add(_characters);
		start.ArgumentList.Add(_host);

		return Process.Start(start)!;
	}

	void Stop()
	{
		if (_process is null)
			return;

		_process.Kill();
		_process.WaitForExit();
		_process.Dispose();
		_process = null;
	}

	/// <summary>The worker's own side: a request a line, then its answers, a line each, over tokens first.</summary>
	public static void Serve(string tokens, string characters, string host)
	{
		var packages = new[] { new AssemblyLoadContext("tokens").LoadFromAssemblyPath(tokens), new AssemblyLoadContext("characters").LoadFromAssemblyPath(characters) };
		var readers  = new Dictionary<string, Func<string,Answer>[]>(StringComparer.Ordinal);
		var output   = Console.Out;

		// A stack of its own, deep: a parser reads by recursion, as deep as the text nests.
		var thread = new Thread(() =>
		{
			while (Console.In.ReadLine() is { } line)
			{
				var request = JsonSerializer.Deserialize<Request>(line)!;

				if (!readers.TryGetValue(request.Method, out var pair))
					readers[request.Method] = pair = [Readers.Parser(packages[0], host, request.Method), Readers.Parser(packages[1], host, request.Method)];

				foreach (var read in request.OverTokensOnly ? pair[..1] : pair)
				{
					output.WriteLine(JsonSerializer.Serialize(read(request.Text)));
					output.Flush();
				}
			}
		}, 256 * 1024 * 1024);

		thread.Start();
		thread.Join();
	}
}
