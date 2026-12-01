using System;
using System.Collections.Generic;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// What each rule's value is called in the emitted code.
/// </summary>
/// <remarks>
/// <para>
/// A rule that captures nothing yields the text it matched, and its type is
/// <c>string</c> — which is what every rule yielded before construction existed, so a
/// grammar without captures compiles to the same file it always did.
/// </para>
/// <para>
/// A rule with captures gets a type named after it, nested in the host class: the types
/// belong to the grammar, and nesting them keeps a grammar from claiming names in the
/// consumer's namespace. §7.3 calls for a <c>record</c>; what is emitted is a sealed
/// class with a constructor and get-only properties, because a positional record needs
/// <c>IsExternalInit</c>, and that lives in a namespace this generator must not emit
/// into (.claude/rules/emitted-code.md).
/// </para>
/// </remarks>
sealed class ResultTypes
{
	readonly Dictionary<RuleSymbol, string> _names    = [];
	readonly Dictionary<RuleSymbol, string> _declared = [];
	readonly List<RuleSymbol>               _built    = [];
	readonly IReadOnlyCollection<string>    _optional;
	readonly string                         _prefix;
	readonly RecognitionGraph               _graph;

	/// <summary>The types a rule has over bytes where they are not its own (<see cref="ByteValues"/>); null for the types themselves.</summary>
	readonly IReadOnlyDictionary<RuleSymbol, string>? _bytes;

	ResultTypes? _overBytes;

	Dictionary<(RecognitionGraph Graph, RuleSymbol Rule), IReadOnlyList<Machine.Factory>>? _factories;

	/// <summary>
	/// Shares rule-local factory descriptions across sibling machines of this host.
	/// </summary>
	internal IReadOnlyList<Machine.Factory> FactoriesOf(RecognitionGraph graph, RuleSymbol rule)
	{
		var factories = _factories ??= [];
		var key       = (graph, rule);

		if (!factories.TryGetValue(key, out var found))
			factories[key] = found = CSharpEmitter.BuildFactories(graph, this, rule);

		return found;
	}

	/// <param name="className">
	/// The class the types are nested in, as a chain — <c>Outer.Inner</c>, and a reading's class after
	/// the host's (<c>Url.Traced</c>).
	/// </param>
	/// <param name="lexical">Whether the grammar is read over tokens, whose lexer has a public <c>Scan</c>.</param>
	/// <param name="classes">
	/// The classes a type may not be named after: the host and every class of a reading of it
	/// (<see cref="CSharpEmitter.ClassesOf"/>), the same in each reading, so that a rule's type is one
	/// name in all of them. Null names only the innermost class of <paramref name="className"/>.
	/// </param>
	public ResultTypes(RecognitionGraph graph, string className, string? @namespace, bool lexical = false, IReadOnlyCollection<string>? classes = null)
	{
		_prefix   = "global::" + (@namespace is null ? "" : @namespace + ".") + className + ".";
		_graph    = graph;
		_optional = graph.OptionalTypes;

		var taken  = CSharpEmitter.TypeNamesTaken(classes ?? [SimpleNameOf(className)], graph, lexical);
		var wanted = new List<(RuleSymbol Rule, string Name)>();
		var spans  = BuildsSpans(graph);
		var shared = new List<(RuleSymbol Copy, RuleSymbol From)>();
		var read   = new HashSet<RuleSymbol>(graph.Rules);

		foreach (var rule in graph.Rules)
		{
			// A rule that named its own type gets that one; nothing is generated for it,
			// and what its captures are for is the `=>` that builds it.
			if (graph.Types.TryGetValue(rule, out var declared))
			{
				_declared[rule] = declared == "SourceSpan" && spans ? BuiltSpan : declared;

				continue;
			}

			if (graph.Results[rule].Count == 0)
				continue;

			// A settled copy is another reading of its rule and builds the rule's value: one type, the
			// rule's. Where the rule is read too, the copy takes the type the rule gets; where every call
			// went to the copy, the type is generated for the copy under the rule's name.
			var from = graph.Settled.TryGetValue(rule, out var made) ? made : null;

			if (from is not null && read.Contains(from))
			{
				shared.Add((rule, from));

				continue;
			}

			// Prefixed by namespace, because two namespaces may each declare a rule of the
			// same name — that is what a namespace is for — and two types of the same name
			// is a compile error in the consumer's build rather than a shadowing.
			wanted.Add((rule, CSharpEmitter.IdentifierOf(from ?? rule)));
		}

		// A member may not be named after the type that contains it, and a host class
		// named after the grammar's own root rule is the ordinary case. The types emitted
		// beside the recognizers claim their names the same way: a rule called Failure gets
		// FailureValue rather than colliding with one of ours. The rules that keep their
		// name are settled first, so that the one renamed never takes the name of another:
		// a rule called FailureValue is FailureValue, and the Failure beside it is not.
		var used = new HashSet<string>(StringComparer.Ordinal);

		foreach (var (rule, name) in wanted)
			if (!taken.Contains(name) && used.Add(name))
				_names[rule] = name;

		foreach (var (rule, name) in wanted)
		{
			if (_names.ContainsKey(rule))
				continue;

			var renamed = name + "Value";

			while (taken.Contains(renamed) || !used.Add(renamed))
				renamed += "Value";

			_names[rule] = renamed;
		}

		foreach (var (rule, _) in wanted)
			_built.Add(rule);

		foreach (var (copy, from) in shared)
			if (_names.TryGetValue(from, out var name))
				_names[copy] = name;

		// A rule typed by another's generated type, `Other : Pair`, is spelled as the type itself is,
		// through the class: one type, one spelling. A value is kept and read by the spelling of its
		// type, so a capture that held values of `Pair` and of `Other` read the one table and was
		// handed what the other had written to its own.
		var named = new Dictionary<string, string>(StringComparer.Ordinal);

		foreach (var rule in graph.NamedTypes)
			if (_names.TryGetValue(rule, out var name))
				named[CSharpEmitter.IdentifierOf(rule)] = _prefix + name;

		if (named.Count == 0)
			return;

		foreach (var rule in new List<RuleSymbol>(_declared.Keys))
		{
			var declared = _declared[rule];
			var sequence = declared.EndsWith("[]", StringComparison.Ordinal);

			if (named.TryGetValue(sequence ? declared.Substring(0, declared.Length - 2) : declared, out var spelled))
				_declared[rule] = sequence ? spelled + "[]" : spelled;
		}
	}

	/// <summary>The types again as the byte form has them, where the grammar holds the bytes a string matched as they are (<see cref="ByteValues"/>).</summary>
	ResultTypes(ResultTypes basis, IReadOnlyDictionary<RuleSymbol, string> bytes)
	{
		_names    = basis._names;
		_built    = basis._built;
		_prefix   = basis._prefix;
		_graph    = basis._graph;
		_optional = basis._optional;
		_bytes    = bytes;
		Facade    = basis.Facade;
		_declared = new Dictionary<RuleSymbol, string>(basis._declared);

		foreach (var pair in bytes)
			_declared[pair.Key] = pair.Value;
	}

	/// <summary>
	/// What the byte form's types are: these types, unless the grammar holds a string as the bytes it matched, and then those
	/// types with that string, and the arrays of it, as bytes.
	/// </summary>
	internal ResultTypes ForBytes()
	{
		if (_bytes is not null)
			return this;

		if (_overBytes is null)
		{
			var types = ByteValues.Of(_graph);

			_overBytes = types.Count == 0 ? this : new ResultTypes(this, types);
		}

		return _overBytes;
	}

	/// <summary>The type a rule declared, as this reads it: over bytes, what the byte form holds in its place.</summary>
	internal string TypeOf(RuleSymbol rule)
	{
		return _bytes is not null && _bytes.TryGetValue(rule, out var held) ? held : _graph.Types[rule];
	}

	/// <summary>
	/// A <c>SourceSpan</c> a rule builds rather than the rule's own extent, spelled so that the plain
	/// spelling keeps meaning the extent.
	/// </summary>
	/// <remarks>
	/// The machine reads <c>SourceSpan</c> as "the bounds the rule's record already holds": no value
	/// table, no factory call, the span cut from where the rule began and ended. That is right for the
	/// rule that asked for its own bounds (§4.1 case 4) and wrong for one whose <c>=&gt;</c> builds
	/// some other span — from a capture, say — which was handed back its whole extent instead. The
	/// verbatim identifier names the same type to C#, and to the machine a struct like any other,
	/// kept in a table of its own.
	/// <para>
	/// Every span rule of the grammar is spelled so once one of them builds, the ones that only ask
	/// for their bounds included (their value is then built from <c>parserSpan</c>). One capture
	/// may hold the value of either kind (<c>s: A =&gt; @(s) | s: B =&gt; @(s)</c>), and a value is
	/// read by its type: a built span and an extent under one type are one storage, read one way.
	/// </para>
	/// </remarks>
	public const string BuiltSpan = "@SourceSpan";

	/// <summary>
	/// Whether a <c>SourceSpan</c> rule of the grammar builds its value: a construction that is
	/// anything but the rule's own <c>parserSpan</c>, which is what normalization makes of a rule
	/// that only asked for its bounds.
	/// </summary>
	static bool BuildsSpans(RecognitionGraph graph)
	{
		foreach (var rule in graph.Rules)
			if (graph.Types.TryGetValue(rule, out var type) && type == "SourceSpan" && graph.Bodies.TryGetValue(rule, out var body))
				foreach (var node in NodeWalk.Descendants(body))
					if (node is Node.Construct { How: not Construction.Expression { Text: "parserSpan" } })
						return true;

		return false;
	}

	/// <summary>Every rule that has a type of its own, in declaration order.</summary>
	public IReadOnlyList<RuleSymbol> Built => _built;

	/// <summary>The generated type's own name, or null when none is generated for it.</summary>
	public string? NameOf(RuleSymbol rule)
	{
		return _names.TryGetValue(rule, out var name) ? name : null;
	}

	/// <summary>
	/// The type of a value of this rule, or null when its value is the text it matched.
	/// </summary>
	/// <remarks>
	/// A generated type is written from where the host class is not in scope; a declared
	/// one is written exactly as the grammar wrote it, and the <c>@using</c> directives
	/// carried into the generated file are what make it resolve.
	/// </remarks>
	public string? QualifiedOf(RuleSymbol rule)
	{
		return _declared.TryGetValue(rule, out var declared) ? declared :
		_names.TryGetValue(rule, out var name) ? _prefix + name :
		null;
	}

	/// <summary>
	/// The type of a value of this rule, text included. Null is the text case too: it is
	/// what a capture of anything other than a rule holds.
	/// </summary>
	public string ValueOf(RuleSymbol? rule)
	{
		return rule is null ? "string" : QualifiedOf(rule) ?? "string";
	}

	/// <summary>
	/// The type of what a member holds: its rule's value, or the sequence's element where it
	/// gathers values of several types (<see cref="ResultMember.Element"/>).
	/// </summary>
	public string ValueOf(ResultMember member)
	{
		return member.Element ?? ValueOf(member.Rule);
	}

	/// <summary>
	/// A type that can be nothing: <c>T?</c> for a <c>T</c>, and the type itself where it can be nothing
	/// already — a <c>T?</c>, or the framework's <c>Nullable&lt;T&gt;</c> however the grammar spelled it
	/// (<see cref="RecognitionGraph.OptionalTypes"/>).
	/// </summary>
	/// <remarks>
	/// Every place that declares a value which may be absent asks here, rather than writing <c>?</c>
	/// after the type: a rule typed <c>: @Nullable&lt;int&gt;</c> and captured on some paths only was
	/// declared <c>Nullable&lt;int&gt;?</c>, which C# refuses (CS0453).
	/// </remarks>
	public string Optional(string type)
	{
		return type.EndsWith("?", StringComparison.Ordinal) || _optional.Contains(type) ? type : type + "?";
	}

	/// <summary>
	/// A member of the host class, written through the class: <c>global::Ns.Host.Member</c>.
	/// </summary>
	/// <remarks>
	/// For a call that a form of a publication makes to the publication itself. A publication takes
	/// the name its author gave it, and a form names its parameters <c>input</c> and <c>context</c>,
	/// so the simple name inside the form can be the parameter and not the method (CS0149).
	/// </remarks>
	public string MemberOf(string member)
	{
		return _prefix + (Facade is null ? "" : Facade + ".") + member;
	}

	/// <summary>
	/// The nested class of the per-call door while its methods are being written: a call such a
	/// method makes to a publication is to the one beside it, in that class, and not to the plain
	/// door's.
	/// </summary>
	public string? Facade { get; set; }

	/// <summary>The innermost class, without its type parameters.</summary>
	internal static string SimpleNameOf(string className)
	{
		var name = className;
		var dot  = name.LastIndexOf('.');

		if (dot >= 0)
			name = name.Substring(dot + 1);

		var angle = name.IndexOf('<');

		return angle < 0 ? name : name.Substring(0, angle);
	}

	/// <summary>The property a capture becomes: <c>scheme</c> is <c>Scheme</c> (§7.3).</summary>
	/// <param name="owner">The type it goes into — which it may not be named after.</param>
	public static string PropertyOf(ResultMember member, string owner)
	{
		var name = member.Name.Length == 0
			? member.Name
			: char.ToUpperInvariant(member.Name[0]) + member.Name.Substring(1);

		return name == owner ? name + "Value" : name;
	}

	/// <summary>The constructor parameter a capture becomes — the name as written.</summary>
	public static string ParameterOf(ResultMember member)
	{
		return ParameterOf(member.Name);
	}

	/// <summary>A capture's name as a C# parameter: <c>using</c> is <c>@using</c>.</summary>
	public static string ParameterOf(string name)
	{
		return Keywords.Contains(name) ? "@" + name : name;
	}

	/// <summary>
	/// C#'s reserved words. A capture may be called <c>base</c> or <c>string</c>; the
	/// parameter it becomes then has to be written <c>@base</c>.
	/// </summary>
	static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
	{
		"abstract", "as",       "base",     "bool",     "break",     "byte",      "case",
		"catch",    "char",     "checked",  "class",    "const",     "continue",  "decimal",
		"default",  "delegate", "do",       "double",   "else",      "enum",      "event",
		"explicit", "extern",   "false",    "finally",  "fixed",     "float",     "for",
		"foreach",  "goto",     "if",       "implicit", "in",        "int",       "interface",
		"internal", "is",       "lock",     "long",     "namespace", "new",       "null",
		"object",   "operator", "out",      "override", "params",    "private",   "protected",
		"public",   "readonly", "ref",      "return",   "sbyte",     "sealed",    "short",
		"sizeof",   "stackalloc", "static", "string",   "struct",    "switch",    "this",
		"throw",    "true",     "try",      "typeof",   "uint",      "ulong",     "unchecked",
		"unsafe",   "ushort",   "using",    "virtual",  "void",      "volatile",  "while",
	};
}
