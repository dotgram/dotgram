0.5.0 (unreleased)

BREAKING CHANGES, and what to write instead

- A dictionary refused by FixDictionary or FixValidator.Load quotes at most 80 characters of each name or value it names, the last an ellipsis where it is cut. A message that quoted more changes text.
- The typed fields - FixField.Character, Boolean, Integer, Decimal, Timestamp, Time, ZonedTime, Date, MonthYear, Multiple and Data - are built from their value, and a field a program builds is valid: new FixField.Integer(38, (true, 100)) is new FixField.Integer(38, 100). The constructor that took a (Valid, Value) pair is internal, as FixField.Invalid's are: a field whose text did not read as its type is made by the reader alone. The constructors refuse what the reader would never make: a tag below 1 is ArgumentOutOfRangeException, a null value or list item ArgumentNullException, and ArgumentException refuses a MonthYear that is not YYYYMM, YYYYMMDD or YYYYMMwN, a Multiple with no item or with an item that is empty or holds a space, and a ZonedTime offset that is not whole minutes or is more than fourteen hours either way.
- new FixField.Text(tag, value) refuses a null value (ArgumentNullException) and a tag below 1 (ArgumentOutOfRangeException), where it took them: pass a tag of 1 or above and a text, which may be empty.
- FixParseError.Reason is FixParseError.Message, as the text of every other error and diagnostic of the packages is named: error.Reason is error.Message.
- FixFinding.Path is FixGroupStep[], the array itself, where it was an IReadOnlyList<FixGroupStep> over a read-only copy: reading it allocates nothing. The findings one Validate makes of one group entry share one array, so writing into it moves them all and nothing else: FixFinding.Missing and FixFinding.Of keep a copy of the array they are given, and Validate answers a copy of each finding reading made, so a write reaches neither a caller's buffer, nor the message, nor a later Validate. path.Count is path.Length.
- FixMessage.Findings is FixFinding[], the message's own array, or the one empty array where reading found nothing, where it was a read-only IReadOnlyList<FixFinding>; FixMessage.Validate(context) answers FixFinding[], a new array or the one empty array, where it answered IReadOnlyList<FixFinding>: findings.Count is findings.Length. Validate(context, findings) is as it was, and adds copies of what reading found.
- string.Join(", ", findings) over a FixFinding[] does not compile on net8.0, netstandard2.0 or C# 13 and earlier (CS0121: string.Join(string, params object[]) and Join<T>(string, IEnumerable<T>) both apply); write string.Join(", ", (IEnumerable<FixFinding>)findings) or findings.AsEnumerable().

NEW

- FixConvert is public again: the conversions the reader reads each FIX type by, for an extension that reads the value of a tag the package does not know as the package would, FixConvert.ToDecimal(raw, out var price). They are plain static methods over ReadOnlySpan<char> and ReadOnlySpan<byte>, no longer extensions, so that a file that imports DotGram.Finance.Fix sees nothing of them on its spans: 0.2.0's raw.ToDecimal() is FixConvert.ToDecimal(raw).

LEFT OUT OF THE 0.4.0 NOTES

0.4.0 made these changes too, and its notes did not say so; none of them is new in 0.5.0. They are said against 0.3.0.

- BREAKING. FixContext.BufferSize is now InitialBufferSize, and FixContext.MaxRetained is now MaxFieldLength (it bounds one field, as MaxMessageLength bounds a message).
- BREAKING. TryParseX(..., out value) is annotated [MaybeNullWhen(false)] in the netstandard2.0 build as in net10.0: nullable analysis may warn where value is used after a failed parse.

0.4.1

No change of its own: the package is built with DotGram 0.4.1, which generates its parsers as 0.4.0 did, and depends on DotGram.ExpressionLanguage 0.4.1.

0.4.0

Since 0.3.0. The package is AOT-compatible on net10.0; applying a dictionary at run time is the part that warns.

BREAKING CHANGES, and what to write instead

- Applying a dictionary at run time - With(FixDictionary), Load and LoadFile of Fix42Context, Fix44Context and Fix50Context - carries [RequiresUnreferencedCode] and [RequiresDynamicCode]: its checks are compiled by DotGram.ExpressionLanguage, by reflection over the message model. A project that runs the trim or AOT analyzers is warned IL2026 and IL3050 where it calls them, which fails its build under warnings as errors: put the same attributes on the calling method, or suppress the warning there with UnconditionalSuppressMessage where the application keeps the model. Reading, building and validating against the checks compiled in reflect on nothing and are not marked.

CHANGED

- The package is marked AOT-compatible on net10.0: reading, building messages and validating with the version's own checks work under Native AOT and trimming with no warning. Applying a dictionary is the part that warns (above).

0.3.0

Since 0.2.0. Validation is a question that keeps nothing, every finding says its way through the groups, the limits are the context's, and the types the reader builds are closed to code outside the package. The README has the whole surface; what follows is what changed and what to write instead.

BREAKING CHANGES, and what to write instead

- Validate keeps nothing. message.Validate(context) returns an IReadOnlyList<FixFinding>, empty when nothing is wrong and new on every call; InvalidFindings and IsValid are gone, and a second Validate asks again of the context it is given (it used to answer what the first call found). `if (!message.Validate(context)) Report(message.InvalidFindings)` -> `var findings = message.Validate(context); if (findings.Count > 0) Report(findings);`. Validate(context, findings) adds to a collection of the caller's and returns how many it added. What reading found is message.Findings, read-only and never null.
- FixFinding is a sealed class made by its factories: new FixFinding(rule, tag, position, field, entryIndex) -> FixFinding.Missing(tag), FixFinding.Of(rule, field) or FixFinding.Of(rule, tag), each with the path after it. EntryIndex -> Path, every group and entry on the way to the finding, outermost first, each a FixGroupStep(CounterTag, Index); a finding prints it (453[1].802[0] tag 803 at 86: DuplicateField). Position is -1 for a field the message does not have, where it was 0. Two findings are the same only if they are one object; a finding has no Deconstruct, and its properties no init, so a with expression over one no longer compiles.
- A custom message: OnValidate(context) -> OnValidate(context, findings), adding to the collection it is given. FixCustomMessage.AddFinding may be called only from Place, on the thread that reads the message; anywhere else it throws InvalidOperationException. FixMessage.AddFinding, SetStandardField and the setters of the standard header's and trailer's properties are the package's own.
- FixMessage.Invalid -> FixMessage.Unknown, the message of a MsgType nothing builds; its finding is UnknownMessageType.
- A group entry is built by the reader alone: the 644 entry classes lose their public constructor, and the entry's first field is a get-only property that is never null.
- FixField, the typed field classes under it and FixContext cannot be derived from outside the package: the constructors FixField(tag, isValid), FixField.Typed<T>(tag, value) and FixField.Typed<T>(tag, parsed) are gone. A field is built by its own class, new FixField.Decimal(tag, (true, value)).
- The limits are the context's. The largest message read from a reader or a stream is the context's MaxMessageLength (16 MiB unless given); the maxMessageLength parameter of ReadMessage, TryReadMessage, ReadMessages and ParseMessages and FixParser.DefaultMaxMessageLength are gone: ReadMessage(input, maxMessageLength: n) -> ReadMessage(input, context with { MaxMessageLength = n }). Fix44Context.WithLogFraming -> Fix44Context.Log, one shared value (likewise Fix42Context and Fix50Context). FixMessageFactory -> MessageFactory. The emitTo parameter of With, Load and LoadFile is gone: Load(text, directory) -> (context with { CheckSourceDirectory = directory }).Load(text). A Framing that is neither Wire nor Log throws ArgumentOutOfRangeException when it is set.
- FixDictionaryField takes its tag in its constructor, and applying a dictionary refuses a field stored under a key other than its tag.
- A null argument throws ArgumentNullException from every Try call; TryParseMessage of a null byte array used to answer false.
- What only the package's own readers use is no longer public: FixConvert, the FixField.Invalid constructors and FixParser.DefaultMaxRetained. A value is converted by reading its field (ParseFields), as its tag's type; FixParser.DefaultMaxRetained -> Fix44Context.Default.MaxRetained (likewise Fix42Context and Fix50Context).

CHANGED

- A coded field whose text does not read as its type (Side 54=XYZ) is an InvalidValue finding; Validate used to throw InvalidOperationException from its Value.
- Every finding inside a group carries its path, and a finding of the whole message about a field inside an entry (a length not followed by its data, an encoded field without MessageEncoding) carries that entry's.
- The Try calls are annotated for nullability: after true the message is not null, after false the error is not null.
- BuildMessage reads a log with padded separators when the context frames a log; TryBuildMessage is public; both take the octets as a ReadOnlyMemory<byte> as well as a string.
- A stream reads a BeginString of any length and accepts another version's BeginString as a buffer does; Validate reports it.
- A tag nothing defines keeps its text in FixField.Invalid.RawText, or its octets in RawBytes.

FASTER

- Against 0.2.0 on the release benchmark, a message reads about 26% faster (an Order 27%, a FIX 5.0 report 28%), with the same allocation; the reader stores every member in a field behind a get-only property. The fields underneath read about 3.5% faster, and a malformed message read from a log about 8% slower. The assembly and the generated sources are smaller.
- A long data field read from a string is narrowed with a vectorized path on .NET.

KNOWN ISSUES

- A stream cannot read a log padded with spaces (read it whole), and a BodyLength that is missing or malformed ends the stream with a diagnostic, since without it there is no telling where the message ends.