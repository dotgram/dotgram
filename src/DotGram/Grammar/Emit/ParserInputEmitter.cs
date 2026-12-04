using System;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	/// <summary>What a buffered reader reads its input through, and the view below reads a buffer through.</summary>
	const string ParserInputSource = """
		internal interface IParserInputSource_DotGram<T>
		{
			bool Ensure(int position, int length);
			global::System.ReadOnlySpan<T> Slice(int position, int length);
		}

		""";

	/// <summary>
	/// The view of the input a recognizer of the host takes, written only where one takes it.
	/// <c>{{access}}</c> is what the generated part says of who may see it.
	/// </summary>
	const string ParserInputStruct = """
		/// <summary>Borrowed input for an external recognizer. Positions are absolute.</summary>
		{{access}}readonly ref partial struct ParserInput<T>
		{
			private readonly global::System.ReadOnlySpan<T> _span;
			private readonly IParserInputSource_DotGram<T>? _source;

			internal ParserInput(global::System.ReadOnlySpan<T> span)
			{
				_span   = span;
				_source = null;
			}

			internal ParserInput(IParserInputSource_DotGram<T> source)
			{
				_span   = default;
				_source = source;
			}

			/// <summary>Reads as needed; false means the requested extent reaches past EOF.</summary>
			public bool Ensure(int position, int length)
			{
				if (position < 0) throw new global::System.ArgumentOutOfRangeException(nameof(position));
				if (length < 0) throw new global::System.ArgumentOutOfRangeException(nameof(length));
				if (length > int.MaxValue - position) return false;

				return _source != null ? _source.Ensure(position, length) :
					position <= _span.Length && length <= _span.Length - position;
			}

			/// <summary>Advances only when the entire extent is available.</summary>
			public bool TryAdvance(ref int position, int length)
			{
				if (!Ensure(position, length)) return false;

				position += length;
				return true;
			}

			/// <summary>The item at <paramref name="position"/>, or false where the input ended before it.</summary>
			public bool Peek(int position, out T value)
			{
				if (!Ensure(position, 1))
				{
					value = default!;
					return false;
				}

				value = Slice(position, 1)[0];
				return true;
			}

			/// <summary>The span is valid until the next input operation or callback return.</summary>
			public global::System.ReadOnlySpan<T> Slice(int position, int length)
			{
				if (!Ensure(position, length)) throw new global::System.ArgumentOutOfRangeException(nameof(length));

				return _source != null ? _source.Slice(position, length) : _span.Slice(position, length);
			}
		}
		""";

	/// <summary>
	/// The view as the generated part declares it: <c>internal</c>, the host's own business as the
	/// recognizers that take it are, and with nothing said of its own where the host declares a part of
	/// it, whose accessibility is then the author's (GramCompilerOptions.InputDeclared). A host whose
	/// public recognizer takes the view raises it so: <c>public ref partial struct ParserInput&lt;T&gt; { }</c>.
	/// </summary>
	static string ParserInputOf(bool declared)
	{
		return ParserInputStruct.Replace("{{access}}", declared ? "" : "internal ");
	}
}
