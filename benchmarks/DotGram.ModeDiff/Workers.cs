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
sealed record Request(string Method, string Text);

/// <summary>
/// The parsers read in a process of their own, so that a reading that does not end in time can be given up: a generated
/// parser cannot be interrupted, and reading over characters takes exponential time on some refused texts.
/// </summary>
sealed class Worker : IDisposable
{
	readonly string   _tokens;
	readonly string   _characters;
	readonly string   _host;
	readonly TimeSpan _limit;

	Process? _process;
	bool     _warm;

	public Worker(string tokens, string characters, string host, TimeSpan limit)
	{
		_tokens     = tokens;
		_characters = characters;
		_host       = host;
		_limit      = limit;
	}

	/// <summary>The input over tokens and over characters; <see cref="Answer.OverLimit"/> for a reading given up.</summary>
	public (Answer Tokens, Answer Characters) Read(Request request)
	{
		_process ??= Start();
		_process.StandardInput.WriteLine(JsonSerializer.Serialize(request));
		_process.StandardInput.Flush();

		var tokens     = Next();
		var characters = tokens == Answer.OverLimit || tokens == Answer.Died ? tokens : Next();

		if (characters == Answer.OverLimit || characters == Answer.Died)
			Stop();
		else
			_warm = true;

		return (tokens, characters);
	}

	public void Dispose()
	{
		Stop();
	}

	Answer Next()
	{
		var line = _process!.StandardOutput.ReadLineAsync();

		// The first reading of a process also compiles the parser, which is not the reading's time.
		if (!line.Wait(_warm ? _limit : _limit + TimeSpan.FromSeconds(60)))
			return Answer.OverLimit;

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
		_warm = false;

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

	/// <summary>The worker's own side: a request a line, then its two answers, a line each.</summary>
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

				foreach (var read in pair)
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
