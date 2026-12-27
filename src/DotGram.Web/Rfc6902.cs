using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;

using DotGram.Grammar;

namespace DotGram.Web;

/// <summary>A JSON Patch document as RFC 6902 defines one: operations applied in order.</summary>
/// <remarks>
/// <para>
/// A patch is read from JSON by <see cref="Parse"/> or <see cref="Read"/> and applied by <see cref="Apply"/>. Applying
/// changes nothing it is given, and a patch that fails leaves no half-patched document behind (§5). The result shares
/// with the document it was made of every object and array the patch did not touch, so writing into one of those
/// changes the document too; what the patch put in is a copy, which shares nothing with the patch or with another
/// result. For a result that shares nothing, take <c>patch.Apply(document).DeepClone()</c>.
/// </para>
/// </remarks>
/// <param name="Operations">In the order they are applied.</param>
public sealed record JsonPatch(JsonPatch.Operation[] Operations)
{
	/// <summary>The patch a JSON text holds (RFC 6902 §3): an array of operation objects.</summary>
	/// <exception cref="FormatException">The text is not JSON.</exception>
	/// <exception cref="JsonPatchException">The text is JSON but no patch; the message says where.</exception>
	public static JsonPatch Parse(string text)
	{
		return Rfc6902.ReadPatch(JsonValue.Parse(text));
	}

	/// <summary>The patch a JSON document holds.</summary>
	/// <remarks>
	/// The operations hold the document's own values, not copies: writing into <paramref name="document"/> afterwards
	/// changes the patch. <c>JsonPatch.Read(document.DeepClone())</c> reads a patch that shares nothing.
	/// </remarks>
	/// <exception cref="JsonPatchException">The document is no patch; the message says where.</exception>
	public static JsonPatch Read(JsonValue document)
	{
		return Rfc6902.ReadPatch(document);
	}

	/// <summary>The patch a JSON document holds, or why it holds none.</summary>
	/// <remarks>
	/// The operations hold the document's own values, not copies: writing into <paramref name="document"/> afterwards
	/// changes the patch. <c>JsonPatch.Read(document.DeepClone())</c> reads a patch that shares nothing.
	/// </remarks>
	public static bool TryRead(JsonValue document, [NotNullWhen(true)] out JsonPatch? patch, [NotNullWhen(false)] out string? error)
	{
		return Rfc6902.TryReadPatch(document, out patch, out error);
	}

	/// <summary>Whether two values are equal as §4.6 compares them for <c>test</c>.</summary>
	/// <remarks>
	/// Strings by their code units; numbers by value, so <c>1</c>, <c>1.0</c> and <c>10e-1</c> are equal, at any
	/// precision; arrays element by element; objects by members whatever their order, each matched once by name
	/// and value; literals by being the same.
	/// </remarks>
	public static bool AreEqual(JsonValue left, JsonValue right)
	{
		return Rfc6902.AreEqual(left, right);
	}

	/// <summary>Equal to another patch with equal operations in the same order.</summary>
	public bool Equals(JsonPatch? other)
	{
		return other is not null && Structural.Same(Operations, other.Operations);
	}

	/// <summary>A hash over the operations, in order.</summary>
	public override int GetHashCode()
	{
		return Structural.Hash(Operations);
	}

	/// <summary>One of §4's six operations. A closed set: the six are nested here and nothing outside can add a seventh.</summary>
	public abstract record Operation
	{
		Operation(JsonPointer path)
		{
			Path = path;
		}

		/// <summary>The target location.</summary>
		public JsonPointer Path { get; }

		/// <summary>§4.1: <see cref="Value"/> at the target location — a new member, a replaced one, or an element inserted.</summary>
		/// <param name="Path">The target location, the operation's <c>path</c> member.</param>
		/// <param name="Value">The value to add, the operation's <c>value</c> member.</param>
		public sealed record Add(JsonPointer Path, JsonValue Value) : Operation(Path);

		/// <summary>§4.2: the value at the target location taken out.</summary>
		/// <param name="Path">The target location, the operation's <c>path</c> member.</param>
		public sealed record Remove(JsonPointer Path) : Operation(Path);

		/// <summary>§4.3: the value at the target location, which has to exist, replaced by <see cref="Value"/>.</summary>
		/// <param name="Path">The target location, the operation's <c>path</c> member.</param>
		/// <param name="Value">The value that takes the old one's place, the operation's <c>value</c> member.</param>
		public sealed record Replace(JsonPointer Path, JsonValue Value) : Operation(Path);

		/// <summary>§4.4: the value at <see cref="From"/> taken out and added at the target location.</summary>
		/// <param name="From">
		/// Where the value is taken from, the operation's <c>from</c> member. Applying the patch fails where it is a proper
		/// prefix of <paramref name="Path"/>: a value cannot be moved into its own child.
		/// </param>
		/// <param name="Path">The target location, the operation's <c>path</c> member.</param>
		public sealed record Move(JsonPointer From, JsonPointer Path) : Operation(Path);

		/// <summary>§4.5: the value at <see cref="From"/> added at the target location.</summary>
		/// <param name="From">Where the value is copied from, the operation's <c>from</c> member.</param>
		/// <param name="Path">The target location, the operation's <c>path</c> member.</param>
		public sealed record Copy(JsonPointer From, JsonPointer Path) : Operation(Path);

		/// <summary>§4.6: whether the value at the target location equals <see cref="Value"/>, as <see cref="AreEqual"/> compares.</summary>
		/// <param name="Path">The target location, the operation's <c>path</c> member.</param>
		/// <param name="Value">The value the target is held to, the operation's <c>value</c> member.</param>
		public sealed record Test(JsonPointer Path, JsonValue Value) : Operation(Path);

		/// <summary>The operation as a patch document writes it.</summary>
		/// <remarks>
		/// The value member is the operation's own <see cref="Add.Value"/>, <see cref="Replace.Value"/> or
		/// <see cref="Test.Value"/>, not a copy: writing into it changes the operation. Take <c>ToJson().DeepClone()</c>
		/// for one that shares nothing.
		/// </remarks>
		public JsonValue ToJson()
		{
			var members = new List<KeyValuePair<string, JsonValue>>(3)
			{
				Member("op", Name),
			};

			if (this is Move { From: var movedFrom })
				members.Add(Member("from", movedFrom.ToString()));
			else if (this is Copy { From: var copiedFrom })
				members.Add(Member("from", copiedFrom.ToString()));

			members.Add(Member("path", Path.ToString()));

			if (this is Add { Value: var added })
				members.Add(new("value", added));
			else if (this is Replace { Value: var replacement })
				members.Add(new("value", replacement));
			else if (this is Test { Value: var expected })
				members.Add(new("value", expected));

			return new JsonValue.Object([.. members]);
		}

		/// <summary>The operation as compact JSON text.</summary>
		/// <remarks>Sealed, or each case would print itself the way a record does instead.</remarks>
		public sealed override string ToString()
		{
			return ToJson().ToString();
		}

		string Name => this switch
		{
			Add     => "add",
			Remove  => "remove",
			Replace => "replace",
			Move    => "move",
			Copy    => "copy",
			_       => "test",
		};

		static KeyValuePair<string, JsonValue> Member(string name, string value)
		{
			return new(name, new JsonValue.String(value));
		}
	}

	/// <summary>The document this patch makes of <paramref name="document"/>.</summary>
	/// <remarks>
	/// The result shares every object and array the patch did not touch with <paramref name="document"/>: writing
	/// into one of those changes <paramref name="document"/> as well, and two results of the same document share them
	/// with each other. What the patch put in, from a value of its own or by <c>copy</c> or <c>move</c>, is a copy,
	/// and shares nothing with the patch or with another result. For a
	/// result that shares nothing, write <c>patch.Apply(document).DeepClone()</c>.
	/// </remarks>
	/// <exception cref="JsonPatchException">An operation was not successful; the message says which and why.</exception>
	public JsonValue Apply(JsonValue document)
	{
		return TryApply(document, out var result, out var error) ? result : throw new JsonPatchException(error);
	}

	/// <summary>The document this patch makes of <paramref name="document"/>, or why it makes none.</summary>
	/// <remarks>The result shares what the patch did not touch with <paramref name="document"/>, as <see cref="Apply"/>'s does.</remarks>
	public bool TryApply(JsonValue document, [NotNullWhen(true)] out JsonValue? result, [NotNullWhen(false)] out string? error)
	{
		if (document is null)
			throw new ArgumentNullException(nameof(document));

		result = document;

		for (var index = 0; index < Operations.Length; index++)
		{
			if (Rfc6902.Applied(result, Operations[index], out error) is not { } next)
			{
				error = $"Operation {index} ({RefusalText.Quoted(Operations[index].ToString())}): {error}";
				result = null;
				return false;
			}

			result = next;
		}

		error = null;
		return true;
	}

	/// <summary>The patch as a patch document writes it: an array of operation objects.</summary>
	/// <remarks>
	/// The values in it are the operations' own, as <see cref="Operation.ToJson"/> says: writing into them changes
	/// the patch. Take <c>ToJson().DeepClone()</c> for one that shares nothing.
	/// </remarks>
	public JsonValue ToJson()
	{
		var items = new JsonValue[Operations.Length];

		for (var index = 0; index < items.Length; index++)
			items[index] = Operations[index].ToJson();

		return new JsonValue.Array(items);
	}

	/// <summary>The patch as compact JSON text.</summary>
	public override string ToString()
	{
		return ToJson().ToString();
	}
}

/// <summary>A JSON Patch document that is not one, or an operation that was not successful (RFC 6902 §5).</summary>
public sealed class JsonPatchException(string message) : Exception(message);

// RFC 6902, JavaScript Object Notation (JSON) Patch. There is no grammar here: a patch document's syntax is
// JSON's, which Rfc8259 reads, and a path is a JSON Pointer, which Rfc6901 reads. What is here is §4's
// meaning of the operations and §5's rule that a patch is applied whole or not at all.
//
// Where the RFC leaves room:
//
//   * `op` and `path` appear once, and so does `value` or `from` where the operation takes one; a member
//     written twice is an error, since JSON keeps both and the RFC says which counts for neither. Members
//     an operation does not define are ignored, however often they are written (§4).
//   * A member name an object holds twice is a location that does not exist, as Rfc6901 resolves it (§4 of
//     RFC 6901 calls it undefined), so adding there replaces nothing, and removing there fails.
//   * `remove` of the whole document is an error. Erratum 4787, held for document update, asks for that,
//     and a document with nothing in it is not a JSON value.

/// <summary>RFC 6902's JSON Patch: reading a patch document, and the equality its <c>test</c> operation asks.</summary>
static class Rfc6902
{
	/// <summary>The patch a JSON Patch document holds.</summary>
	/// <exception cref="JsonPatchException">The document is not a patch; the message says where.</exception>
	public static JsonPatch ReadPatch(JsonValue document)
	{
		return TryReadPatch(document, out var patch, out var error) ? patch : throw new JsonPatchException(error);
	}

	/// <summary>The patch a JSON text holds.</summary>
	/// <exception cref="JsonPatchException">The text is JSON but not a patch.</exception>
	public static JsonPatch ParsePatch(string text)
	{
		return ReadPatch(Rfc8259.ParseJson(text));
	}

	/// <summary>The patch a JSON Patch document holds, or why it holds none.</summary>
	public static bool TryReadPatch(JsonValue document, [NotNullWhen(true)] out JsonPatch? patch, [NotNullWhen(false)] out string? error)
	{
		if (document is null)
			throw new ArgumentNullException(nameof(document));

		patch = null;

		if (document is not JsonValue.Array items)
		{
			error = "A patch document is an array of operations (§3).";
			return false;
		}

		var operations = new JsonPatch.Operation[items.Items.Length];

		for (var index = 0; index < operations.Length; index++)
		{
			if (Operation(items.Items[index], out error) is not { } operation)
			{
				error = $"Operation {index}: {error}";
				return false;
			}

			operations[index] = operation;
		}

		patch = new JsonPatch(operations);
		error = null;
		return true;
	}

	/// <summary>Whether two values are equal as §4.6 compares them for <c>test</c>.</summary>
	/// <remarks>
	/// Strings by their code units; numbers by value, so <c>1</c>, <c>1.0</c> and <c>10e-1</c> are equal, at any
	/// precision; arrays element by element; objects by members whatever their order, each matched once by name
	/// and value; literals by being the same.
	/// </remarks>
	public static bool AreEqual(JsonValue left, JsonValue right)
	{
		if (left is null)
			throw new ArgumentNullException(nameof(left));

		if (right is null)
			throw new ArgumentNullException(nameof(right));

		switch (left, right)
		{
			case (JsonValue.String one, JsonValue.String other):
				return string.Equals(one.Value, other.Value, StringComparison.Ordinal);

			case (JsonValue.Number one, JsonValue.Number other):
				return Normal(one.Text) == Normal(other.Text);

			case (JsonValue.Boolean one, JsonValue.Boolean other):
				return one.Value == other.Value;

			case (JsonValue.Null, JsonValue.Null):
				return true;

			case (JsonValue.Array one, JsonValue.Array other):
				if (one.Items.Length != other.Items.Length)
					return false;

				for (var index = 0; index < one.Items.Length; index++)
					if (!AreEqual(one.Items[index], other.Items[index]))
						return false;

				return true;

			case (JsonValue.Object one, JsonValue.Object other):
				if (one.Members.Length != other.Members.Length)
					return false;

				var unmatched = new Dictionary<string, List<JsonValue>>(StringComparer.Ordinal);

				foreach (var member in other.Members)
				{
					if (!unmatched.TryGetValue(member.Key, out var values))
						unmatched.Add(member.Key, values = []);

					values.Add(member.Value);
				}

				foreach (var member in one.Members)
				{
					if (!unmatched.TryGetValue(member.Key, out var values))
						return false;

					var found = values.FindIndex(value => AreEqual(member.Value, value));

					if (found < 0)
						return false;

					values.RemoveAt(found);
				}

				return true;

			default:
				return false;
		}
	}

	// ── Reading ──────────────────────────────────────────────────────────────────

	static JsonPatch.Operation? Operation(JsonValue item, out string? error)
	{
		if (item is not JsonValue.Object members)
		{
			error = "An operation is an object (§3).";
			return null;
		}

		if (Single(members, "op", out error) is not { } op)
			return null;

		if (op is not JsonValue.String { Value: var name })
		{
			error = "'op' is a string (§4).";
			return null;
		}

		if (name is not ("add" or "remove" or "replace" or "move" or "copy" or "test"))
		{
			error = $"'{RefusalText.Quoted(name)}' is no operation (§4).";
			return null;
		}

		if (Pointer(members, "path", out error) is not { } path)
			return null;

		switch (name)
		{
			case "remove":
				return new JsonPatch.Operation.Remove(path);

			case "move" or "copy":
				if (Pointer(members, "from", out error) is not { } from)
					return null;

				return name == "move" ? new JsonPatch.Operation.Move(from, path) : new JsonPatch.Operation.Copy(from, path);

			default:
				if (Single(members, "value", out error) is not { } value)
					return null;

				return name switch
				{
					"add"     => new JsonPatch.Operation.Add(path, value),
					"replace" => new JsonPatch.Operation.Replace(path, value),
					_         => new JsonPatch.Operation.Test(path, value),
				};
		}
	}

	/// <summary>The value of the one member of a name, or null with the reason where there is none or more than one.</summary>
	static JsonValue? Single(JsonValue.Object members, string name, out string? error)
	{
		JsonValue? found = null;

		foreach (var member in members.Members)
		{
			if (!string.Equals(member.Key, name, StringComparison.Ordinal))
				continue;

			if (found is not null)
			{
				error = $"'{name}' is written more than once.";
				return null;
			}

			found = member.Value;
		}

		error = found is null ? $"'{name}' is missing." : null;
		return found;
	}

	static JsonPointer? Pointer(JsonValue.Object members, string name, out string? error)
	{
		if (Single(members, name, out error) is not { } value)
			return null;

		if (value is not JsonValue.String { Value: var text })
		{
			error = $"'{name}' is a string holding a JSON Pointer.";
			return null;
		}

		if (!Rfc6901.TryParsePointer(text, out var pointer))
		{
			error = $"'{name}' is no JSON Pointer: '{RefusalText.Quoted(text)}'.";
			return null;
		}

		return pointer;
	}

	// ── Applying ─────────────────────────────────────────────────────────────────

	enum Change
	{
		Add,
		Remove,
		Replace,
	}

	/// <summary>
	/// The document one operation makes of <paramref name="document"/>, or null with the reason. What the operation
	/// puts in is a copy, so it shares nothing with the patch, with the place it was copied from or with another
	/// result; everything the operation does not touch is shared.
	/// </summary>
	internal static JsonValue? Applied(JsonValue document, JsonPatch.Operation operation, out string? error)
	{
		switch (operation)
		{
			case JsonPatch.Operation.Add add:
				return Changed(document, add.Path.Tokens, 0, Change.Add, add.Value.DeepClone(), out error);

			case JsonPatch.Operation.Remove remove:
				return Changed(document, remove.Path.Tokens, 0, Change.Remove, null, out error);

			case JsonPatch.Operation.Replace replace:
				return Changed(document, replace.Path.Tokens, 0, Change.Replace, replace.Value.DeepClone(), out error);

			case JsonPatch.Operation.Move move:
			{
				if (move.From.Resolve(document) is not { } moved)
				{
					error = $"'{RefusalText.Quoted(move.From.ToString())}' does not exist.";
					return null;
				}

				if (move.From.Equals(move.Path))
				{
					error = null;
					return document;
				}

				if (IsPrefix(move.From, move.Path))
				{
					error = $"'{RefusalText.Quoted(move.From.ToString())}' cannot be moved into its own child '{RefusalText.Quoted(move.Path.ToString())}' (§4.4).";
					return null;
				}

				if (Changed(document, move.From.Tokens, 0, Change.Remove, null, out error) is not { } removed)
					return null;

				return Changed(removed, move.Path.Tokens, 0, Change.Add, moved.DeepClone(), out error);
			}

			case JsonPatch.Operation.Copy copy:
				if (copy.From.Resolve(document) is not { } copied)
				{
					error = $"'{RefusalText.Quoted(copy.From.ToString())}' does not exist.";
					return null;
				}

				return Changed(document, copy.Path.Tokens, 0, Change.Add, copied.DeepClone(), out error);

			case JsonPatch.Operation.Test test:
				if (test.Path.Resolve(document) is not { } actual)
				{
					error = $"'{RefusalText.Quoted(test.Path.ToString())}' does not exist.";
					return null;
				}

				if (!AreEqual(actual, test.Value))
				{
					error = $"'{RefusalText.Quoted(test.Path.ToString())}' is {RefusalText.Quoted(actual.ToString())}, not {RefusalText.Quoted(test.Value.ToString())}.";
					return null;
				}

				error = null;
				return document;

			default:
				throw new ArgumentOutOfRangeException(nameof(operation));
		}
	}

	/// <summary>
	/// <paramref name="node"/> with the change made at the location <paramref name="tokens"/> reach from
	/// <paramref name="at"/> on: each object and array on the way a new one, everything beside them shared.
	/// </summary>
	static JsonValue? Changed(JsonValue node, IReadOnlyList<string> tokens, int at, Change change, JsonValue? value, out string? error)
	{
		if (at == tokens.Count)
		{
			if (change == Change.Remove)
			{
				error = "The whole document cannot be removed.";
				return null;
			}

			error = null;
			return value;
		}

		var token = tokens[at];
		var last  = at == tokens.Count - 1;

		switch (node)
		{
			case JsonValue.Object members:
			{
				var index = -1;

				for (var place = 0; place < members.Members.Length; place++)
				{
					if (!string.Equals(members.Members[place].Key, token, StringComparison.Ordinal))
						continue;

					if (index >= 0)
					{
						index = -1;
						break;
					}

					index = place;
				}

				var pairs = members.Members;

				if (last && change == Change.Add && index < 0)
				{
					var grown = new KeyValuePair<string, JsonValue>[pairs.Length + 1];

					System.Array.Copy(pairs, grown, pairs.Length);

					grown[pairs.Length] = new(token, value!);
					error = null;
					return new JsonValue.Object(grown);
				}

				if (index < 0)
				{
					error = $"'{RefusalText.Quoted(Location(tokens, at + 1))}' does not exist.";
					return null;
				}

				if (last && change == Change.Remove)
				{
					error = null;
					return new JsonValue.Object(Without(pairs, index));
				}

				if (Changed(pairs[index].Value, tokens, at + 1, change, value, out error) is not { } inner)
					return null;

				var replaced = new KeyValuePair<string, JsonValue>[pairs.Length];

				System.Array.Copy(pairs, replaced, pairs.Length);

				replaced[index] = new(token, inner);
				error = null;
				return new JsonValue.Object(replaced);
			}

			case JsonValue.Array items:
			{
				var count = items.Items.Length;

				int? index = last && change == Change.Add && JsonPointer.IsPastTheEnd(token) ? count : JsonPointer.ArrayIndex(token);

				if (index is not { } place || place > count || place == count && !(last && change == Change.Add))
				{
					error = $"'{RefusalText.Quoted(token)}' is no element of the array at '{RefusalText.Quoted(Location(tokens, at))}' that can be {(last ? change.ToString().ToLowerInvariant() + "d" : "reached")}.";
					return null;
				}

				var elements = items.Items;

				if (last && change == Change.Add)
				{
					var grown = new JsonValue[count + 1];

					System.Array.Copy(elements, grown, place);
					System.Array.Copy(elements, place, grown, place + 1, count - place);

					grown[place] = value!;
					error = null;
					return new JsonValue.Array(grown);
				}

				if (last && change == Change.Remove)
				{
					error = null;
					return new JsonValue.Array(Without(elements, place));
				}

				if (Changed(elements[place], tokens, at + 1, change, value, out error) is not { } inner)
					return null;

				var replaced = new JsonValue[count];

				System.Array.Copy(elements, replaced, count);

				replaced[place] = inner;
				error = null;
				return new JsonValue.Array(replaced);
			}

			default:
				error = $"'{RefusalText.Quoted(Location(tokens, at))}' is {RefusalText.Quoted(node.ToString())}, which has no members or elements.";
				return null;
		}
	}

	/// <summary>A new array of what <paramref name="from"/> holds but the element at <paramref name="index"/>.</summary>
	static T[] Without<T>(T[] from, int index)
	{
		var shrunk = new T[from.Length - 1];

		System.Array.Copy(from, shrunk, index);
		System.Array.Copy(from, index + 1, shrunk, index, from.Length - index - 1);

		return shrunk;
	}

	static bool IsPrefix(JsonPointer prefix, JsonPointer path)
	{
		if (prefix.Tokens.Length >= path.Tokens.Length)
			return false;

		for (var index = 0; index < prefix.Tokens.Length; index++)
			if (!string.Equals(prefix.Tokens[index], path.Tokens[index], StringComparison.Ordinal))
				return false;

		return true;
	}

	static string Location(IReadOnlyList<string> tokens, int count)
	{
		var part = new string[count];

		for (var index = 0; index < count; index++)
			part[index] = tokens[index];

		return new JsonPointer(part).ToString();
	}

	/// <summary>A number's value, written one way: its sign, its significant digits and the power of ten after the last.</summary>
	static (bool Negative, string Digits, BigInteger Exponent) Normal(string text)
	{
		var negative = text[0] == '-';
		var start    = negative ? 1 : 0;
		var e        = text.IndexOfAny(['e', 'E']);
		var end      = e < 0 ? text.Length : e;
		var dot      = text.IndexOf('.', start, end - start);

		var digits   = dot < 0 ? text.Substring(start, end - start) : text.Substring(start, dot - start) + text.Substring(dot + 1, end - dot - 1);
		var exponent = (e < 0 ? BigInteger.Zero : BigInteger.Parse(text.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
			- (dot < 0 ? 0 : end - dot - 1);

		digits = digits.TrimStart('0');

		if (digits.Length == 0)
			return (false, "", BigInteger.Zero);

		var trimmed = digits.TrimEnd('0');

		return (negative, trimmed, exponent + (digits.Length - trimmed.Length));
	}
}
