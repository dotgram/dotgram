using System;

namespace DotGram.Finance.Fix.Fix50;

// Written by generate.cs from the FIX 5.0 SP2 repository; not edited by hand. From Templates/FixParser.cs.in.
// Derived from the FIX Protocol specification (FIX Unified Repository, 2010 edition), Copyright FIX Protocol Limited, https://www.fixtrading.org.

/// <summary>
/// Reads FIX fields and messages from a string, octets, a reader or a stream.
/// </summary>
/// <remarks>
/// <para>
/// The name of a method says what comes back and where the input is. <c>Parse</c> takes a buffer
/// whole; <c>Read</c> consumes a reader or a stream and leaves it open; the plural says how many
/// come back. So <c>ParseFields</c> and <c>ReadFields</c>, <c>ParseMessage</c> and
/// <c>ReadMessage</c>, <c>ParseMessages</c> and <c>ReadMessages</c>; <c>BuildMessage</c> makes a
/// message of fields already read.
/// </para>
/// <para>
/// Reading does not hold a message to a schema: that is asked of the message once it is read.
/// </para>
/// </remarks>
public static partial class FixParser
{
	#region ParseFields

	/// <summary>
	/// The <see cref="FixContext.MaxFieldLength"/> a context has unless it is given one: 16 Mi characters
	/// from a reader, 16 MiB from a stream.
	/// </summary>
	/// <remarks>
	/// It bounds one field, from its tag through the separator that ends it, or a whole length/data
	/// pair; it does not bound the input, which is read and let go field by field. A reader's
	/// characters take two bytes each, so a field at the limit holds up to 32 MiB of buffer. A reading
	/// that needs more gives its context a larger one.
	/// </remarks>
	internal static int DefaultMaxFieldLength => FixGrammar.DefaultMaxBufferedInputLength;

	/// <summary>
	/// Reads wire fields separated by SOH.
	/// </summary>
	public static FixField[] ParseFields(string input, Fix50Context? context = null)
	{
		if (input == null)
			throw new ArgumentNullException(nameof(input));

		var settings = context ?? Fix50Context.Default;
		var reading  = new FixGrammar.FixReading(settings);

		return settings.Framing == FixFraming.Log
			? FixGrammar.ParseLogFields(input, reading)
			: FixGrammar.ParseFields   (input, reading);
	}

	/// <summary>
	/// Lazily reads fields through a reusable buffer; leaves the input open.
	/// </summary>
	/// <param name="input">The reader to consume; it is left open.</param>
	/// <param name="context">
	/// Null uses the standard length/data dictionary; its <see cref="FixContext.InitialBufferSize"/> and
	/// <see cref="FixContext.MaxFieldLength"/> say how the reader is read.
	/// </param>
	/// <exception cref="IOException">A field needs more than <see cref="FixContext.MaxFieldLength"/> characters.</exception>
	/// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
	public static IEnumerable<FixField> ReadFields(TextReader input, Fix50Context? context = null)
	{
		if (input == null) throw new ArgumentNullException(nameof(input));

		var settings = context ?? Fix50Context.Default;
		var reading  = new FixGrammar.FixReading(settings);

		foreach (var field in settings.Framing == FixFraming.Log
			? FixGrammar.ReadLogFields(input, reading, settings.InitialBufferSize, settings.MaxFieldLength)
			: FixGrammar.ReadFields   (input, reading, settings.InitialBufferSize, settings.MaxFieldLength))
			yield return field;
	}

	/// <summary>
	/// Lazily reads fields through a reusable buffer; leaves the input open.
	/// </summary>
	/// <param name="input">The stream to consume; it is left open.</param>
	/// <param name="context">
	/// Null uses the standard length/data dictionary; its <see cref="FixContext.InitialBufferSize"/> and
	/// <see cref="FixContext.MaxFieldLength"/> say how the stream is read.
	/// </param>
	/// <exception cref="IOException">A field needs more than <see cref="FixContext.MaxFieldLength"/> bytes.</exception>
	/// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
	public static IEnumerable<FixField> ReadFields(Stream input, Fix50Context? context = null)
	{
		if (input == null) throw new ArgumentNullException(nameof(input));

		var settings = context ?? Fix50Context.Default;
		var reading  = new FixGrammar.FixReading(settings);

		foreach (var field in settings.Framing == FixFraming.Log
			? FixGrammar.ReadLogFields(input, reading, settings.InitialBufferSize, settings.MaxFieldLength)
			: FixGrammar.ReadFields   (input, reading, settings.InitialBufferSize, settings.MaxFieldLength))
			yield return field;
	}

	/// <summary>
	/// Reads wire fields separated by SOH from an array of octets.
	/// </summary>
	/// <remarks>
	/// The array is read where it lies, with no copy; being whole, it is not bounded by
	/// <see cref="FixContext.MaxFieldLength"/>.
	/// </remarks>
	public static FixField[] ParseFields(byte[] input, Fix50Context? context = null)
	{
		if (input == null)
			throw new ArgumentNullException(nameof(input));

		return ParseFields(new ReadOnlyMemory<byte>(input), context);
	}

	/// <summary>
	/// Reads wire fields separated by SOH from octets the caller already holds.
	/// </summary>
	/// <remarks>
	/// The octets are read where they lie, with no copy; being whole, they are not bounded by
	/// <see cref="FixContext.MaxFieldLength"/>. No field refers to them once the call returns: a binary
	/// field's value is a copy of its own octets.
	/// </remarks>
	public static FixField[] ParseFields(ReadOnlyMemory<byte> input, Fix50Context? context = null)
	{
		var settings = context ?? Fix50Context.Default;
		var reading  = new FixGrammar.FixReading(settings);

		return settings.Framing == FixFraming.Log
			? FixGrammar.ParseLogFields(input, reading)
			: FixGrammar.ParseFields   (input, reading);
	}

	#endregion
}
