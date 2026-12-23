using System;

namespace DotGram.Finance.Fix;

[Gram("""
	@using DotGram.Finance.Fix;

	parse Fields                                 as ParseFields    stream bytes
	parse Fields                                 as ReadFields     stream bytes yield : @FixField
	parse Fields with (Separator = LogSeparator) as ParseLogFields stream bytes
	parse Fields with (Separator = LogSeparator) as ReadLogFields  stream bytes yield : @FixField

	context : @FixReading

	Separator    = ['\u0001']
	LogSeparator = ' '* & '|' & ' '*
	Text         = (?!Separator & any)+

	Tag  : @int = value: { ['1'..'9'] & ['0'..'9']* } => @(value.ToTag())
	Size : @int = value: { ['0'..'9']+ }              => @(value.ToTag())

	Field : @FixField =
		wire: (tag: Tag & '=' & switch @(context.Kind(tag)) {
			case 0: Text
			case 1: Size
			case 2: @ReadData
		}) & end: (Separator | eof)
		=> @(context.Field(tag, wire).WithTerminator(end.Length))

	Fields : @FixField[] =
		Field*
		recover Separator => @(new FixField.Invalid(parserText, parserSpan.Start, parserMessage))
	""",
	LocationType           = typeof(IFixLocation),
	UseSpanCaptures        = true,
	BufferedText           = true,
	MaxBufferedInputLength = 16 * 1024 * 1024,
	ExportGrammar          = false,
	// Field's switch selector (context.Kind(tag)) reads the state the previous field's own
	// => wrote (FixReading._expected/Size, a length-and-data pair's binding). A selector
	// always runs immediately, while => runs immediately only under this carrier; on the
	// tape every => is deferred and replayed after the parse is accepted, so the next
	// field's selector would read that state before it was written. Pinned rather than left
	// to Auto so a change to the generator's own follow analysis cannot move this grammar
	// onto the tape and silently misread every RawDataLength/RawData pair
	// (FixBinaryPairCarrierTests, DotGram.Tests, is this grammar's shape held to both
	// carriers). Auto already chooses Immediate for it today, so this does not change what
	// is generated. Named, it also has the generator refuse (GRAM5025) a machine it could not
	// carry immediately whose parse would read the pair late; the lazy forms over a string are
	// read by the engine a field a step, each field built before the next, and are not refused.
	Carrier = GramCarrier.Immediate)]
sealed partial class FixGrammar
{
	// The data of a pair: as many as the length before it said, separators included.
	static bool ReadData(ParserInput<char> input, ref int position, FixReading context)
	{
		return input.TryAdvance(ref position, context.Size);
	}

	static bool ReadData(ParserInput<byte> input, ref int position, FixReading context)
	{
		return input.TryAdvance(ref position, context.Size);
	}

	/// <summary>One reading: the context, and the pair a length field has begun.</summary>
	public sealed class FixReading(FixContext context)
	{
		int _expected;

		/// <summary>The length the last length field gave.</summary>
		public int Size { get; private set; }

		/// <summary>
		/// 0 an ordinary value, 1 a length, 2 the data the length before it measures. A data tag
		/// anywhere else is -1, which no case takes: the field is refused and recovered from.
		/// </summary>
		public int Kind(int tag)
		{
			var expected = _expected;

			_expected = 0;

			if (tag == expected)
				return 2;

			return tag <= 0 ? -1 : context.Kind(tag);
		}

		/// <summary>
		/// The field of a tag, from its wire text: what follows the first '='. A length that is a number
		/// makes the next field its data, of that size.
		/// </summary>
		public FixField Field(int tag, ReadOnlySpan<char> wire)
		{
			var value = wire[(wire.IndexOf('=') + 1)..];

			if (context.Kind(tag) > 0)
				Expect(tag, value.ToTag());

			return FixFieldBuilder.Value(tag, context.Type(tag), value);
		}

		public FixField Field(int tag, ReadOnlySpan<byte> wire)
		{
			var value = wire[(wire.IndexOf((byte)'=') + 1)..];

			if (context.Kind(tag) > 0)
				Expect(tag, value.ToTag());

			return FixFieldBuilder.Value(tag, context.Type(tag), value);
		}

		void Expect(int tag, int size)
		{
			if (size >= 0)
			{
				_expected = context.DataTag(tag);
				Size      = size;
			}
		}
	}
}
