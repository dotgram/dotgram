using System;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	/// <summary>
	/// What a joined string read as a part of another is carried as: its text and the trivia it read after its last piece
	/// (GrammarNormalizer.JoinedPair), a pair whose parts are <c>Item1</c> and <c>Item2</c> as the tuple's were.
	/// </summary>
	internal const string JoinedPairType = "JoinedPair_DotGram";

	/// <summary>
	/// The pair <see cref="JoinedPairType"/> names, and the pieces it holds its text as until the text is read.
	/// </summary>
	/// <remarks>
	/// A joined string that holds another as a part holds the part as it stands, not its text: a string nested in its own
	/// rule copied every level's text into the level around it, the square of the depth, where now each level holds the
	/// one inside it and the text is written once, where it leaves the joins — the string the rule hands out, a guard that
	/// reads the part, a construction that takes it. A part made of nothing but text is its text, as it was.
	/// </remarks>
	internal const string JoinedPairSupport = """
		/// <summary>
		/// A joined string read as a part of another: its text, built where it is read, and the trivia it read after its
		/// last piece.
		/// </summary>
		readonly struct JoinedPair_DotGram : global::System.IEquatable<JoinedPair_DotGram>
		{
			/// <summary>The text: a string, the pieces it is joined from, or null where the pair is nobody's.</summary>
			internal readonly object? Held;

			/// <summary>The trivia read after the last piece.</summary>
			public readonly string Item2;

			internal JoinedPair_DotGram(object? held, string after)
			{
				Held  = held;
				Item2 = after;
			}

			/// <summary>The text, joined the first time it is asked for.</summary>
			public string Item1
			{
				get
				{
					return Held as string ?? (Held is JoinedPieces_DotGram pieces ? pieces.Text : null!);
				}
			}

			/// <summary>How long the text is, without joining it.</summary>
			internal int Length
			{
				get
				{
					return Held is string text ? text.Length : Held is JoinedPieces_DotGram pieces ? pieces.Length : 0;
				}
			}

			public void Deconstruct(out string item1, out string item2)
			{
				item1 = Item1;
				item2 = Item2;
			}

			public bool Equals(JoinedPair_DotGram other)
			{
				return string.Equals(Item1, other.Item1) && string.Equals(Item2, other.Item2);
			}

			public override bool Equals(object? other)
			{
				return other is JoinedPair_DotGram pair && Equals(pair);
			}

			public override int GetHashCode()
			{
				return ((Item1?.GetHashCode() ?? 0) * 31) ^ (Item2?.GetHashCode() ?? 0);
			}

			public override string ToString()
			{
				return "(" + Item1 + ", " + Item2 + ")";
			}

			public static implicit operator JoinedPair_DotGram(global::System.ValueTuple<string, string> pair)
			{
				return new JoinedPair_DotGram(pair.Item1, pair.Item2);
			}

			public static implicit operator global::System.ValueTuple<string, string>(JoinedPair_DotGram pair)
			{
				return (pair.Item1, pair.Item2);
			}
		}

		/// <summary>
		/// The pieces a joined string is made of, in order: strings and the pieces of the parts it read, held as they are and
		/// written into one string once, the first time the text is asked for.
		/// </summary>
		sealed class JoinedPieces_DotGram
		{
			object[] _items = new object[4];
			int      _count;
			string?  _text;

			/// <summary>How long the text is.</summary>
			internal int Length;

			/// <summary>A piece: a string, or the pieces of a part. An empty one adds nothing.</summary>
			internal void Add(object? piece)
			{
				if (piece is string text)
				{
					if (text.Length == 0)
						return;

					Length += text.Length;
				}
				else if (piece is JoinedPieces_DotGram pieces)
				{
					if (pieces.Length == 0)
						return;

					Length += pieces.Length;
				}
				else
				{
					return;
				}

				if (_count == _items.Length)
					global::System.Array.Resize(ref _items, _count * 2);

				_items[_count++] = piece;
			}

			/// <summary>What a pair holds: nothing, the one string there is, or these pieces.</summary>
			internal object Closed()
			{
				if (_count == 0)
					return "";

				if (_count == 1 && _items[0] is string one)
					return one;

				return this;
			}

			/// <summary>The text, written once: every piece copied into one string, the parts walked without recursion.</summary>
			internal string Text
			{
				get
				{
					if (_text != null)
						return _text;

					var buffer = global::System.Buffers.ArrayPool<char>.Shared.Rent(global::System.Math.Max(Length, 1));
					var at     = 0;
					var stack  = new global::System.Collections.Generic.Stack<global::System.ValueTuple<JoinedPieces_DotGram, int>>();

					stack.Push((this, 0));

					while (stack.Count > 0)
					{
						var (pieces, next) = stack.Pop();

						if (next == pieces._count)
							continue;

						stack.Push((pieces, next + 1));

						var piece = pieces._items[next];

						if (piece is string text)
						{
							text.CopyTo(0, buffer, at, text.Length);
							at += text.Length;
						}
						else
						{
							var inner = (JoinedPieces_DotGram)piece;

							if (inner._text != null)
							{
								inner._text.CopyTo(0, buffer, at, inner._text.Length);
								at += inner._text.Length;
							}
							else
							{
								stack.Push((inner, 0));
							}
						}
					}

					_text = new string(buffer, 0, at);
					global::System.Buffers.ArrayPool<char>.Shared.Return(buffer);

					return _text;
				}
			}
		}
		""";
}
