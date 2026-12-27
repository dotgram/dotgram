using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

// ReSharper disable InconsistentNaming

namespace DotGram.Finance.Fix;

/// <summary>
/// One field as the wire had it: its tag, its extent, and its value read as the type the tag has.
/// </summary>
/// <remarks>
/// <para>
/// A field is a class of the type of its value, not of its tag: an <c>OrderQty</c> is a
/// <see cref="Decimal"/> whose <see cref="Tag"/> is <see cref="FixTag.OrderQty"/>, matched as
/// <c>FixField.Decimal { Tag: FixTag.OrderQty } quantity</c>. The type is the standard's for the
/// tags FIX 4.4 defines and a loaded dictionary's for the ones it adds; a tag neither defines is an
/// <see cref="Invalid"/>.
/// </para>
/// <para>
/// The set of classes is closed: the twelve concrete ones are sealed, and the constructors of
/// <see cref="FixField"/> and <see cref="Typed{T}"/> are private protected, so a type outside this
/// package cannot derive from either. A typed class's public constructor makes a valid field and
/// refuses a value the reader would never make. A value of a kind the twelve do not hold is kept in a
/// property of the message that carries it.
/// </para>
/// </remarks>
public abstract class FixField : IFixLocation
{
	// The terminator's length sits in a byte beside IsValid, so the state before the value is four
	// words: Tag, Position, Length and this. One too wide for it, a log separator padded past 254
	// spaces, leaves the byte's maximum as a mark and is kept in Wide. Not in a field of its own:
	// four more bytes are eight with alignment, every field would carry them, and that is the whole
	// saving (a character field 40 bytes against 48) spent on input nobody sends.
	static readonly ConditionalWeakTable<FixField, WideLengths> Wide = new();

	byte _terminatorLength = 1;

	/// <summary>
	/// Initializes the tag and conversion status.
	/// </summary>
	/// <param name="tag">The FIX tag; recovery fields use zero.</param>
	/// <param name="isValid">Whether the supplied primitive value is valid.</param>
	private protected FixField(int tag, bool isValid)
	{
		Tag     = tag;
		IsValid = isValid;
	}

	internal int TerminatorLength => _terminatorLength == byte.MaxValue ? Wide.GetValue(this, NewWide).Terminator : _terminatorLength;

	/// <summary>Whether a separator ends the field, rather than the end of the input.</summary>
	internal bool Terminated => TerminatorLength > 0;

	// The tag, its digits and the equals sign after them; nothing for skipped input, which has no tag.
	int PrefixLength
	{
		get
		{
			if (Tag == 0)
				return 0;

			var length = 2;

			for (var digits = Tag; digits >= 10; digits /= 10)
				length++;

			return length;
		}
	}

	/// <summary>
	/// Gets the FIX tag; an <see cref="Invalid"/> field of skipped input uses zero.
	/// </summary>
	/// <remarks>A tag FIX 4.4 does not name is still its number: <c>25005</c>.</remarks>
	public int Tag           { get; }
	/// <summary>
	/// Gets the zero-based start of the field in the original input.
	/// </summary>
	/// <remarks>Offsets count UTF-16 code units for character input and bytes for byte input.</remarks>
	public int Position      { get; private set; }
	/// <summary>
	/// Gets the number of input units occupied by the value, excluding tag headers and the terminator.
	/// For recovery fields it is the skipped raw length.
	/// </summary>
	public int Length        { get; private set; }
	/// <summary>
	/// Gets the zero-based start of the value in the original input.
	/// For recovery fields this equals <see cref="Position"/>.
	/// </summary>
	public int ValuePosition => Position + PrefixLength;

	/// <summary>
	/// Records source coordinates supplied by the parser and derives the value length.
	/// </summary>
	/// <param name="position">The absolute start of the field.</param>
	/// <param name="length">The complete matched extent, including headers and the configured terminator.</param>
	/// <remarks>
	/// The parser may call this more than once as enclosing rules finish. The final call
	/// supplies the complete field extent. Manually constructed fields have no source
	/// coordinates until this method is called; conversion validity is not changed.
	/// </remarks>
	public void Locate(int position, int length)
	{
		Position = position;
		Length   = length - PrefixLength - TerminatorLength;
	}

	internal FixField WithTerminator(int length)
	{
		if (length < byte.MaxValue)
			_terminatorLength = (byte)length;
		else
		{
			_terminatorLength = byte.MaxValue;
			Wide.GetValue(this, NewWide).Terminator = length;
		}

		return this;
	}

	internal bool HasWideLengths => Wide.TryGetValue(this, out _);

	static WideLengths NewWide(FixField field)
	{
		return new WideLengths();
	}

	sealed class WideLengths
	{
		public int Terminator;
	}

	/// <summary>
	/// Gets whether conversion to the field's primitive value succeeded.
	/// </summary>
	/// <remarks>
	/// This does not validate message structure, required fields or allowed code values.
	/// An invalid primitive remains a typed field with this property set to false;
	/// a syntax error recovered by the parser is represented by <see cref="Invalid"/>.
	/// </remarks>
	public bool IsValid { get; private protected set; }

	/// <summary>
	/// A field that is not one: malformed input skipped while recovering to the next separator, or a
	/// tag nothing builds a field of.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Skipped input has <see cref="Tag"/> zero, and its extent covers what was skipped, the
	/// synchronization separator and any padding it consumes excluded.
	/// </para>
	/// <para>
	/// A tag neither the version nor a dictionary loaded into the context defines keeps its tag and its
	/// value, in the representation it was read in: <see cref="RawText"/> from character input,
	/// <see cref="RawBytes"/> from byte input, and the extent is the field's as any field's is.
	/// </para>
	/// <para>
	/// <see cref="IsValid"/> is false either way. <see cref="IsByteInput"/> says which of the two
	/// holds the value.
	/// </para>
	/// </remarks>
	public sealed class Invalid : FixField
	{
		// A tag nothing defines: its value, kept as it was read.
		internal Invalid(int tag, ReadOnlySpan<char> value) : base(tag, false)
		{
			RawText = value.ToString();
			Message = Unknown(tag);
		}

		internal Invalid(int tag, ReadOnlySpan<byte> value) : base(tag, false)
		{
			RawBytes = value.ToArray();
			Message  = Unknown(tag);
		}

		static string Unknown(int tag)
		{
			return $"Tag {tag} is not a field the version or a loaded dictionary defines.";
		}

		/// <summary>
		/// Creates a recovery field from character input.
		/// </summary>
		/// <param name="raw">The skipped input without the synchronization separator.</param>
		/// <param name="position">The absolute zero-based start of the skipped input.</param>
		/// <param name="message">The diagnostic describing the recognition failure.</param>
		/// <exception cref="ArgumentNullException"><paramref name="raw"/> or <paramref name="message"/> is null.</exception>
		internal Invalid(string raw, int position, string message) : base(0, false)
		{
			RawText = raw ?? throw new ArgumentNullException(nameof(raw));
			Message = message ?? throw new ArgumentNullException(nameof(message));

			_terminatorLength = 0;

			Locate(position, raw.Length);
		}

		/// <summary>
		/// Creates a recovery field from character input, copying the span into a string.
		/// </summary>
		/// <param name="raw">The skipped input without the synchronization separator.</param>
		/// <param name="position">The absolute zero-based start of the skipped input.</param>
		/// <param name="message">The diagnostic describing the recognition failure.</param>
		/// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
		internal Invalid(ReadOnlySpan<char> raw, int position, string message) : this(raw.ToString(), position, message) { }

		/// <summary>
		/// Creates a recovery field from byte input, copying the span into owned storage.
		/// </summary>
		/// <param name="raw">The skipped input without the synchronization separator.</param>
		/// <param name="position">The absolute zero-based start of the skipped input.</param>
		/// <param name="message">The diagnostic describing the recognition failure.</param>
		/// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
		internal Invalid(ReadOnlySpan<byte> raw, int position, string message) : base(0, false)
		{
			RawBytes = raw.ToArray();
			Message  = message ?? throw new ArgumentNullException(nameof(message));

			_terminatorLength = 0;

			Locate(position, raw.Length);
		}

		/// <summary>
		/// Gets the skipped character input, or the value of a tag nothing defines read as characters; null when the source was bytes.
		/// </summary>
		public string?              RawText { get; }
		/// <summary>
		/// Gets an owned copy of the skipped bytes, or of the value of a tag nothing defines read as bytes; empty memory when the source was characters.
		/// </summary>
		public ReadOnlyMemory<byte> RawBytes { get; }
		/// <summary>
		/// Gets whether this field was created from bytes, including an empty byte span: the value is
		/// in <see cref="RawBytes"/>, otherwise in <see cref="RawText"/>.
		/// </summary>
		public bool                 IsByteInput => RawText == null;
		/// <summary>
		/// Gets the recognition diagnostic. Its wording depends on the parser implementation.
		/// </summary>
		public string               Message { get; }
	}

	/// <summary>
	/// Provides typed value storage and conversion status for concrete FIX field cases.
	/// </summary>
	/// <typeparam name="T">The CLR representation of the field's primitive value.</typeparam>
	/// <remarks>
	/// Value access does not perform message validation or retry a failed conversion.
	/// Use <see cref="TryGetValue"/> when conversion failure is an expected outcome.
	/// </remarks>
	public abstract class Typed<T> : FixField
	{
		readonly T _value;

		/// <summary>
		/// Initializes a field with a value already considered valid.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The typed value to store.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		private protected Typed(int tag, T value) : base(tag, true)
		{
			if (tag < 1)
				throw new ArgumentOutOfRangeException(nameof(tag), tag, "A FIX tag is 1 or above.");

			_value = value;
		}

		/// <summary>
		/// Initializes a field from the result of a primitive conversion.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="parsed">The conversion status and its resulting value.</param>
		private protected Typed(int tag, (bool Valid, T Value) parsed)
			: base(tag, parsed.Valid)
		{
			_value = parsed.Value;
		}

		/// <summary>
		/// Gets the stored typed value when primitive conversion succeeded.
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="IsValid"/> is false.</exception>
		public T Value => IsValid ? _value : throw new InvalidOperationException("The field has no valid typed value; inspect its original wire value.");

		/// <summary>
		/// Returns the stored value and reports whether primitive conversion succeeded.
		/// </summary>
		/// <param name="result">
		/// The stored conversion result. When this method returns false, do not treat this value
		/// as a successfully parsed value; it is still assigned and is not guaranteed to be default.
		/// </param>
		/// <returns>The value of <see cref="IsValid"/>.</returns>
		public bool TryGetValue([MaybeNullWhen(false)] out T result)
		{
			result = _value;
			return IsValid;
		}
	}

	/// <summary>
	/// A field whose value is text: FIX <c>String</c>, <c>Currency</c>, <c>Exchange</c>, <c>Country</c>.
	/// </summary>
	/// <remarks>
	/// The value is the text itself, kept as the wire had it; it is always valid.
	/// </remarks>
	public sealed class Text : Typed<string>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The field text.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		/// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
		public Text(int tag, string value) : base(tag, value)
		{
			if (value is null)
				throw new ArgumentNullException(nameof(value));
		}

		/// <summary>
		/// Initializes a field from what a conversion read, which text always is.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Text(int tag, (bool Valid, string Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a single character: FIX <c>char</c>.
	/// </summary>
	public sealed class Character : Typed<char>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Character(int tag, char value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Character(int tag, (bool Valid, char Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a boolean, <c>Y</c> or <c>N</c>: FIX <c>Boolean</c>.
	/// </summary>
	public sealed class Boolean : Typed<bool>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Boolean(int tag, bool value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Boolean(int tag, (bool Valid, bool Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is an integer: FIX <c>int</c>, <c>Length</c>, <c>SeqNum</c>, <c>NumInGroup</c>.
	/// </summary>
	public sealed class Integer : Typed<long>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Integer(int tag, long value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Integer(int tag, (bool Valid, long Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a decimal number: FIX <c>float</c>, <c>Qty</c>, <c>Price</c>, <c>PriceOffset</c>, <c>Amt</c>, <c>Percentage</c>.
	/// </summary>
	public sealed class Decimal : Typed<decimal>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Decimal(int tag, decimal value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Decimal(int tag, (bool Valid, decimal Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is an instant: FIX <c>UTCTimestamp</c>, at offset zero, and <c>TZTimestamp</c>, at the offset it was written with.
	/// </summary>
	public sealed class Timestamp : Typed<DateTimeOffset>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Timestamp(int tag, DateTimeOffset value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Timestamp(int tag, (bool Valid, DateTimeOffset Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a UTC time of day: FIX <c>UTCTimeOnly</c>.
	/// </summary>
	public sealed class Time : Typed<TimeOnly>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Time(int tag, TimeOnly value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Time(int tag, (bool Valid, TimeOnly Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a time of day and its offset from UTC: FIX <c>TZTimeOnly</c>.
	/// </summary>
	public sealed class ZonedTime : Typed<(TimeOnly Time, TimeSpan Offset)>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		/// <exception cref="ArgumentException">The offset is not whole minutes, or is more than fourteen hours either way.</exception>
		public ZonedTime(int tag, (TimeOnly Time, TimeSpan Offset) value) : base(tag, value)
		{
			var limit = TimeSpan.FromHours(14);

			if (value.Offset < -limit || value.Offset > limit || value.Offset.Ticks % TimeSpan.TicksPerMinute != 0)
				throw new ArgumentException("An offset from UTC is whole minutes, at most fourteen hours either way.", nameof(value));
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal ZonedTime(int tag, (bool Valid, (TimeOnly Time, TimeSpan Offset) Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a date: FIX <c>UTCDateOnly</c>, <c>LocalMktDate</c>.
	/// </summary>
	public sealed class Date : Typed<DateOnly>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Date(int tag, DateOnly value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Date(int tag, (bool Valid, DateOnly Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a month and year: FIX <c>MonthYear</c>.
	/// </summary>
	/// <remarks>
	/// The value is the text itself, <c>YYYYMM</c>, <c>YYYYMMDD</c> or <c>YYYYMMwN</c>.
	/// </remarks>
	public sealed class MonthYear : Typed<string>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		/// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
		/// <exception cref="ArgumentException"><paramref name="value"/> does not read as a month and year.</exception>
		public MonthYear(int tag, string value) : base(tag, value)
		{
			if (value is null)
				throw new ArgumentNullException(nameof(value));

			if (!FixConvert.ToMonthYear(value.AsSpan(), out _))
				throw new ArgumentException("A month and year is YYYYMM, YYYYMMDD or YYYYMMwN.", nameof(value));
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal MonthYear(int tag, (bool Valid, string Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is a list of values separated by spaces: FIX <c>MultipleValueString</c>.
	/// </summary>
	public sealed class Multiple : Typed<string[]>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		/// <exception cref="ArgumentNullException"><paramref name="value"/> or one of its items is null.</exception>
		/// <exception cref="ArgumentException"><paramref name="value"/> is empty, or an item is empty or holds a space.</exception>
		public Multiple(int tag, string[] value) : base(tag, value)
		{
			if (value is null)
				throw new ArgumentNullException(nameof(value));

			if (value.Length == 0)
				throw new ArgumentException("A list has at least one value.", nameof(value));

			foreach (var item in value)
			{
				if (item is null)
					throw new ArgumentNullException(nameof(value), "A value of the list is null.");

				if (!FixConvert.ToMultipleString(item.AsSpan(), out var words) || words.Length != 1)
					throw new ArgumentException("A value of the list is not empty and holds no space.", nameof(value));
			}
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Multiple(int tag, (bool Valid, string[] Value) value) : base(tag, value)
		{
		}
	}

	/// <summary>
	/// A field whose value is octets: FIX <c>data</c>.
	/// </summary>
	/// <remarks>
	/// The data of a length/data pair is read by the length before it, so embedded separators are
	/// part of the value.
	/// </remarks>
	public sealed class Data : Typed<ReadOnlyMemory<byte>>
	{
		/// <summary>
		/// Initializes a valid field: one a program builds holds a value of its type, and only the
		/// reader makes one whose text did not read as it.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">The value.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="tag"/> is below 1.</exception>
		public Data(int tag, ReadOnlyMemory<byte> value) : base(tag, value)
		{
		}

		/// <summary>
		/// Initializes a field from what a conversion read: whether the text read as the field's type,
		/// and the value it read as; with false the field is not valid and its Value throws.
		/// </summary>
		/// <param name="tag">The FIX tag.</param>
		/// <param name="value">Whether the text read as the field's type, and the value it read as.</param>
		internal Data(int tag, (bool Valid, ReadOnlyMemory<byte> Value) value) : base(tag, value)
		{
		}
	}
}
