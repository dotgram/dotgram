0.5.0 (unreleased)

BREAKING CHANGES, and what to write instead

- A refusal quotes at most 80 characters of the input, the last an ellipsis where it is cut, and names at most 100 things that would have fit (the generator's notes): CookieDate.Parse of 65,536 spaces and an x said all of them, a message of 65,576 characters, and says 119; JsonPatch's messages quote a path, a value or an operation the same way. A message that quoted more changes text.
- The lists the values hold are arrays, where they were IReadOnlyList<T>: MediaType.Parameters, WebLink.Parameters, ContentDisposition.Parameters, SetCookie.Attributes, ForwardedElement.Pairs, EmailAddress.Group.Members, LanguageTag.ExtendedLanguages, Variants, Extensions and PrivateUse, LanguageTag.Extension.Subtags, JsonValue.Array.Items, JsonValue.Object.Members, JsonPointer.Tokens, JsonPatch.Operations, UriTemplate.Parts, UriTemplate.Expression.Variables and InnerList.Items, in the property, the constructor and Deconstruct alike. The array is the one the parse made, not a copy: a foreach over it allocates nothing. x.Count is x.Length; a value built by hand passes an array, which [a, b] makes.
- JsonPatch.Apply and TryApply put in a copy of what they add, replace, copy or move, where they put in the patch's own value or the node at the source: now that the arrays of a value can be written, a write into one result no longer changes the patch or another result. What the patch does not touch is still shared with the document it was applied to, so writing into it there changes that document; patch.Apply(document).DeepClone() is a result that shares nothing. A patch read from a document holds that document's own values, and its ToJson answers them, as before; the arrays being writable, both are said in their docs, and DeepClone on either side separates them.
- string.Join(", ", x) over an array of a class (MediaType.Parameters, StructuredField.ParseList(...), JsonValue.Array.Items and the like) does not compile on net8.0, netstandard2.0 or C# 13 and earlier (CS0121: string.Join(string, params object[]) and Join<T>(string, IEnumerable<T>) both apply); write string.Join(", ", (IEnumerable<T>)x) or x.AsEnumerable(). Arrays of strings are not affected.
- StructuredField.ParseList and TryParseList answer Member[], as every other list entry of the package answers an array, where they answered IReadOnlyList<Member>. WebLink.Relations is string[] and WebLink.HrefLangs is List<string>, the collections each makes, where both were IReadOnlyList<string>.

NEW

- JsonValue.DeepClone(), named as System.Text.Json's JsonNode.DeepClone(): a copy of a value that shares no object or array with it, of any depth; a string, number or literal answers itself.

CHANGED

- A refusal names what was wanted by the grammar's rule, in its order: the spacing allowed at the place is named with the rest, as in
  "Expected ';', ['\t' | ' '] or end of input." of a content type, where it said "Expected ';' or end of input.". What is accepted, the outcome, the position
  and the value are as before.

LEFT OUT OF THE 0.4.0 NOTES

0.4.0 made these changes too, and its notes did not say so; none of them is new in 0.5.0. They are said against 0.3.0.

- BREAKING. The nested enum ForwardedNode.Kinds is now the top-level ForwardedNodeKind; the ForwardedNode.Kind property keeps its name.
- BREAKING. TryParseX(..., out value) is annotated [MaybeNullWhen(false)] in the netstandard2.0 build as in net10.0: nullable analysis may warn where value is used after a failed parse.

0.4.1

No change: the package is built with DotGram 0.4.1, which generates its parsers as 0.4.0 did.

0.4.0

Since 0.3.0. The package's grammars take a limit on nesting that a program sets.

NEW

- WebParsers.Limits sets how many extra stacks any parser of the package may take on deep nesting (WebParserLimits.MaxExtraStacks; int.MaxValue, the default, is no limit, and zero is none), so that JSON nested past it is refused with InsufficientExecutionStackException rather than read for as long as there is memory. Set it before parsing: while it changes, the package's grammars may briefly see different values.

CHANGED

- The package is marked AOT-compatible on net10.0: an application that publishes with PublishAot or trims gets no warning from it.

FASTER

- The URL, date-time and URI-template readers no longer pay, on every input, for the bookkeeping that only explaining a refusal needs: about a tenth of their parse. Values, refusals and messages are as before.

0.3.0

Since 0.2.0. The same formats, read the same way on accepted input; refusals that cost more than linear time are gone, and a few readers follow their RFC more closely.

BREAKING CHANGES, and what to do

- A Link field is refused where a parameter value breaks the syntax RFC 8288 gives it: a rel or rev that is not relation types separated by spaces, each a registered name or an absolute URI; an anchor that is not a URI-Reference; an hreflang that is not a language tag; a type that is not a type and subtype. Of rel and type only the first is asked. There is no option to accept such a field.
- A Forwarded element read from a position stops earlier, or is refused, where a pair's value is invalid (by, for, host, proto) or a name repeats; a Content-Disposition read from a position refuses a parameter name written twice. Migration: read the whole field (ParseField, TryParseField, Parse, TryParse), which is unchanged.
- An Accept refusal may no longer list Token among what could stand at its position ("Expected Token, ';' or end of input" is now "Expected ';' or end of input"), at the same position.
- JsonPointer.ArrayIndex, JsonPointer.IsPastTheEnd and AddrSpec.IsDotAtom are no longer public. Migration: JsonPointer.Resolve reads an array element the way ArrayIndex did; a token is past the end where it is "-"; a local part is a dot-atom where AddrSpec.ToString writes it unquoted.

NEW

- WebLink.ParseStrictField and TryParseStrictField hold a Link field to the ABNF to the letter, and so refuse a registered relation type that is not lowercase (rel=Next), which ParseField takes in any case, as RFC 8288 compares it.

FIXED

- Refusal time. Content-Type, Accept, Forwarded and Link refuse a field with a long run of spaces in linear time, where it was cubic (2.6 seconds for a Content-Type of 1,600 spaces); the Structured Field readers refuse a long key or token in linear time. An email address with an unclosed comment, quoted string or domain literal or a long run of commas, a Content-Type with many empty parameters and a Structured Field Dictionary with many members are refused in linear time, where it was quadratic (1.3 seconds for an address list of 8 KB). Link, Forwarded, Content-Disposition and Accept refuse a long adversarial header in linear time, where each was quadratic. Values, refusals and messages of these are as before.
- A language tag cut after a long run of variants or extensions (en-a-abc-…-a) is refused in linear time, where it was quadratic (856 ms for 8,192 extensions); values, refusals and messages are as before.
- Against the RFCs: an IPvFuture host may write its version flag as V (RFC 3986); a URI Template literal refuses the noncharacters at the end of each supplementary plane and U+E0000 to U+E0FFF (RFC 6570); a Set-Cookie Max-Age within a long's range is read exactly, where the values nearest either end came back as long.MaxValue or long.MinValue; a Forwarded field of semicolons alone (;) is a field with no pairs, where it was refused.

CHANGED

- The URI, cookie-date, Content-Disposition, Forwarded and Link readers are carried immediately, as the JSON, JSON Pointer, URI Template, timestamp and Set-Cookie readers already were. Values, refusals and messages are as before; a text refused part-way allocates more.

FASTER

- Against 0.2.0 on the release benchmark the readers are about 31% faster at the median (a full URL 36%, a JSON object 32%). A full Link field allocates what it did in 0.2.0 (3,000 bytes against 2,968) and parses 37% faster: the default reading no longer reads and builds every link twice, which had made it 16% slower with 1.9 times the bytes. A refused Link field is 11% slower; a refused language tag is 9 to 16% slower, and a few refusals allocate more.