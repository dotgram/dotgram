using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

using DotGram.Grammar.Ir;

namespace DotGram.Ir.Prototype;

/// <summary>
/// What a construction of the shipped parser built, carried beside the spelling the recording host
/// would have given it: the value is handed to the shipped host's code, the spelling is what the
/// parsers printed in other languages are compared in.
/// </summary>
sealed class Built(object? value, string spelled)
{
	public object? Value { get; } = value;

	public string Spelled { get; } = spelled;

	public override string ToString()
	{
		return Spelled;
	}
}

/// <summary>Thrown where a reading reaches a fragment that names what the parser supplies, which the tree does not hand its host.</summary>
sealed class UnansweredFragmentException(string message) : Exception(message);

/// <summary>
/// The host of a grammar DotGram.Web ships, answered by the shipped parser's own code: every
/// construction and every guard of the tree is the method the generator lifted out of that
/// fragment into the shipped parser, called over the values the tree built. So a guard answers
/// what the shipped parser's guard answers over the same captures, and the tree can be held to a
/// grammar that asks one.
/// </summary>
/// <remarks>
/// <para>
/// A fragment is found by where it was written: the shipped assembly's symbols say the line of the
/// grammar each lifted method's text stands on (the generator writes <c>#line</c> before it), and
/// the tree's fragment knows its place in the grammar. A guard is lifted once per reader that asks
/// it; every copy holds the same text.
/// </para>
/// <para>
/// Every call is written down as <see cref="RecordingHost"/> writes it, a guard with its answer, so
/// the guards' answers can be handed to the parsers printed in other languages, whose recording
/// hosts answer from them. <c>parserText</c> is the text the rule has read, which the tree hands a fragment
/// that names it; anything else the parser supplies (<c>parserSpan</c>, <c>context</c>) is not answered: the
/// tree hands its host no such thing.
/// </para>
/// </remarks>
sealed partial class ShippedHost : IIrHost
{
	readonly Dictionary<int, Lifted> _lifted;

	ShippedHost(Dictionary<int, Lifted> lifted)
	{
		_lifted = lifted;
	}

	public List<string> Log { get; } = [];

	/// <summary>A lifted method: the caller that takes the tree's values, and which of them goes to which parameter.</summary>
	internal sealed record Lifted(Func<object?[], object?> Call, ParameterInfo[] Parameters, int[] From, string? Unanswered);

	/// <summary>The fragments of a program bound to the methods of a shipped parser; the binding is made once and shared.</summary>
	public sealed class Binding
	{
		internal Dictionary<int, Lifted> Lifted { get; } = [];

		public ShippedHost Host()
		{
			return new ShippedHost(Lifted);
		}
	}

	/// <summary>Binds every fragment of a program to the method lifted out of it in the shipped parser of the file.</summary>
	/// <param name="file">The file of DotGram.Web the grammar is written in, e.g. <c>Rfc6266.cs</c>.</param>
	public static Binding Bind(IrProgram program, string file)
	{
		var assembly = typeof(DotGram.Web.JsonValue).Assembly;
		var source   = File.ReadAllText(Path.Combine(Graphs.Repository, "src", "DotGram.Web", file)).ReplaceLineEndings("\n");
		var grammar  = Graphs.WebGrammar(file);

		// The grammar's first line, numbered from one as the symbols number them: the line after the attribute's opening.
		var first = source[..source.IndexOf("[Gram(\"\"\"\n", StringComparison.Ordinal)].Count(static c => c == '\n') + 2;

		var lines   = LinesOfLifted(assembly, file);
		var binding = new Binding();

		foreach (var fragment in program.Fragments)
		{
			var line       = first + grammar.AsSpan(0, fragment.At).Count('\n');
			var candidates = lines.Where(one => one.Line == line && one.IsGuard == fragment.IsGuard).Select(static one => one.Method).ToList();

			// The copies of one guard hold one text; two fragments on one line are told apart by what they take.
			var method = candidates.FirstOrDefault(one => one.GetParameters().Select(static parameter => parameter.Name!).Where(name => !IsSupplied(name) || fragment.Parameters.Contains(name)).Order(StringComparer.Ordinal).SequenceEqual(fragment.Parameters.Order(StringComparer.Ordinal)))
				?? throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
					$"{file}: no method of the shipped parser was lifted out of {fragment.Name} `{fragment.Text}` on line {line} ({candidates.Count} there)."));

			var parameters = method.GetParameters();
			var from       = parameters.Select(parameter => fragment.Parameters.ToList().IndexOf(parameter.Name!)).ToArray();
			var unanswered = parameters.FirstOrDefault(parameter => IsSupplied(parameter.Name!) && !fragment.Parameters.Contains(parameter.Name!))?.Name;

			binding.Lifted[fragment.Id] = new Lifted(Caller(method), parameters, from, unanswered);
		}

		return binding;
	}

	static bool IsSupplied(string name)
	{
		return name.StartsWith("parser", StringComparison.Ordinal) || name == "context";
	}

	public object? Construct(IrFragment fragment, object?[] arguments)
	{
		var call = fragment.Name + "(" + string.Join(",", arguments.Select(Spelled)) + ")";

		Log.Add(call);

		return new Built(Invoke(fragment, arguments), call);
	}

	public bool Guard(IrFragment fragment, object?[] arguments)
	{
		var answer = (bool)Invoke(fragment, arguments)!;

		Log.Add(Twin.GuardCall(fragment.Id, arguments.Select(Spelled)) + "=" + (answer ? "true" : "false"));

		return answer;
	}

	object? Invoke(IrFragment fragment, object?[] arguments)
	{
		var lifted = _lifted[fragment.Id];

		if (lifted.Unanswered is { } name)
			throw new UnansweredFragmentException(fragment.Name + " names " + name + ", which the tree does not hand its host.");

		var values = new object?[lifted.Parameters.Length];

		for (var i = 0; i < values.Length; i++)
			values[i] = As(arguments[lifted.From[i]], lifted.Parameters[i].ParameterType);

		return lifted.Call(values);
	}

	/// <summary>A value of the tree as the parameter's type takes it: what a construction built, a text, a sequence as an array of its element.</summary>
	static object? As(object? value, Type type)
	{
		if (value is Built built)
			value = built.Value;

		if (value is object?[] items && type.IsArray)
		{
			var element = type.GetElementType()!;
			var array   = Array.CreateInstance(element, items.Length);

			for (var i = 0; i < items.Length; i++)
				array.SetValue(As(items[i], element), i);

			return array;
		}

		return value;
	}

	/// <summary>The spelling of a value as <see cref="Twin.Canon"/> gives it, what was built spelled as when it was built.</summary>
	static string Spelled(object? value)
	{
		return value switch
		{
			Built built          => built.Spelled,
			object?[] items      => "[" + string.Join(",", items.Select(Spelled)) + "]",
			_                    => Twin.Canon(value),
		};
	}

	/// <summary>
	/// A caller of a lifted method over an array of its arguments. Reflection cannot hand a method a
	/// span, and the timestamp checks take spans of the text: a text goes to such a parameter as the
	/// span over it.
	/// </summary>
	static Func<object?[], object?> Caller(MethodInfo method)
	{
		var caller = new DynamicMethod(method.Name + "_Caller", typeof(object), [typeof(object?[])], method.Module, skipVisibility: true);
		var il     = caller.GetILGenerator();
		var asSpan = typeof(MemoryExtensions).GetMethod(nameof(MemoryExtensions.AsSpan), [typeof(string)])!;

		if (asSpan.ReturnType != typeof(ReadOnlySpan<char>))
			throw new InvalidOperationException("AsSpan(string) no longer gives a read-only span.");

		foreach (var (parameter, i) in method.GetParameters().Select(static (parameter, i) => (parameter, i)))
		{
			il.Emit(OpCodes.Ldarg_0);
			il.Emit(OpCodes.Ldc_I4, i);
			il.Emit(OpCodes.Ldelem_Ref);

			if (parameter.ParameterType == typeof(ReadOnlySpan<char>))
			{
				il.Emit(OpCodes.Castclass, typeof(string));
				il.Emit(OpCodes.Call, asSpan);
			}
			else if (parameter.ParameterType.IsValueType)
				il.Emit(OpCodes.Unbox_Any, parameter.ParameterType);
			else
				il.Emit(OpCodes.Castclass, parameter.ParameterType);
		}

		il.Emit(OpCodes.Call, method);

		if (method.ReturnType.IsValueType)
			il.Emit(OpCodes.Box, method.ReturnType);

		il.Emit(OpCodes.Ret);

		return (Func<object?[], object?>)caller.CreateDelegate(typeof(Func<object?[], object?>));
	}

	/// <summary>The methods of the shipped assembly the generator lifted out of the fragments of one file, each with the line of the grammar its text stands on.</summary>
	static List<(MethodInfo Method, bool IsGuard, int Line)> LinesOfLifted(Assembly assembly, string file)
	{
		// The package embeds its symbols in the assembly.
		using var stream   = File.OpenRead(assembly.Location);
		using var image    = new PEReader(stream);
		using var provider = image.ReadEmbeddedPortablePdbDebugDirectoryData(
			image.ReadDebugDirectory().Single(static entry => entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb));

		var symbols = provider.GetMetadataReader();
		var lifted  = new List<(MethodInfo, bool, int)>();

		foreach (var type in assembly.GetTypes())
		{
			foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
			{
				// A construction is lifted as New_ and, where a rule has more than one, New1_, New2_ and on.
				var isGuard = method.Name.StartsWith("RecognizeGuard", StringComparison.Ordinal);

				if (!isGuard && !LiftedConstruction().IsMatch(method.Name))
					continue;

				var handle = MetadataTokens.MethodDefinitionHandle(method.MetadataToken);

				foreach (var point in symbols.GetMethodDebugInformation(handle).GetSequencePoints())
				{
					if (point.IsHidden)
						continue;

					var document = symbols.GetString(symbols.GetDocument(point.Document).Name);

					if (Path.GetFileName(document) == file)
						lifted.Add((method, isGuard, point.StartLine));

					break;
				}
			}
		}

		return lifted;
	}

	[GeneratedRegex("^New[0-9]*_")]
	private static partial Regex LiftedConstruction();
}
