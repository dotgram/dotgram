// What every JavaScript parser dotgram writes answers with, and the checks at its door: the match
// a publication returns, the sentence a refusal is said in, and the error its throwing form throws.
// Hand-written, once for every grammar; the generator writes it beside the parsers it prints.
//
// The input is a JavaScript string, read as its UTF-16 code units: the unit the grammar's elements
// are tested on in every target (docs/syntax.md, character classes), so a position here is the
// same number the C# parser gives for the same text.
//
// Plain JavaScript, an ES module, no dependency and no top-level await: it loads in a browser from
// a <script type="module">, and in node by import or by require. runtime.d.ts says the types of what
// a user holds: Match, its outcomes and ParseError. The rest is exported for the printed parsers
// beside it, which import it, and is not declared there: no contract with users.
//
// In node, a .js ES module under a package.json without "type": "module" loads with a warning, and
// under "type": "commonjs" not at all; there the generator writes the same files as .mjs.

// The marks an expected item may carry, as the C# parser's tables write them: characters no grammar
// can write. A rule's own words (`on fail "…"`) begin with OWN_WORDS; a guard that said no begins
// with GUARD, and a guard with its own words with GUARD then OWN_WORDS; CUT stands alone, last, for
// a list cut at its cap.
const OWN_WORDS = "\u0000";
const CUT       = "\u0001";
const GUARD     = "\u0002";

/**
 * What a publication answers with: the value, or why there is none. The value where `isSuccess`;
 * otherwise where the input stopped fitting and, built where it is asked for, why.
 */
export class Match
{
	// The sets recorded where the reading stopped, each an array of items, in the order they were said.
	#sets;

	// What `error` says where the sets name nothing.
	#otherwise;

	// The sentence, once asked for: a frozen match keeps it here.
	#error = null;

	constructor(outcome, value, position, length, sets, otherwise)
	{
		this.outcome    = outcome;
		this.value      = value;
		this.position   = position;
		this.length     = length;
		this.#sets      = sets;
		this.#otherwise = otherwise;

		Object.freeze(this);
	}

	/** A value, read from `position` over `length` code units. */
	static success(value, position, length)
	{
		return new Match("Success", value, position, length, null, null);
	}

	/**
	 * A refusal at `position`: `outcome` "NoMatch" or "Starved"; the sets recorded there, each an
	 * array of the items it expected; and what is said where they name nothing.
	 */
	static refused(outcome, position, sets, otherwise)
	{
		return new Match(outcome, undefined, position, 0, sets, otherwise);
	}

	/** Whether there is a value. */
	get isSuccess()
	{
		return this.outcome === "Success";
	}

	/** Why nothing was recognized, or null: built on the first ask, so a caller that only tests pays for none of it. */
	get error()
	{
		if (this.isSuccess)
			return null;

		if (this.#error === null)
			this.#error = refusalWords(this.#sets, this.#otherwise);

		return this.#error;
	}

	/**
	 * The outcome and where, then the value or why there is none: `Success at 0: …`, `NoMatch at 7: Expected …`.
	 * The value is written as JavaScript's String writes it (`true`, `1e+21`), not as C# formats it (`True`, `1E+21`).
	 */
	toString()
	{
		const said = this.outcome + " at " + this.position;

		if (this.isSuccess)
			return said + ": " + (this.value === null || this.value === undefined ? "null" : String(this.value));

		return said + ": " + this.error;
	}
}

/**
 * What a publication's throwing form throws: the refusal's sentence with where it was said before
 * its full stop, as the C# parser's FormatException says it. A SyntaxError, as JSON.parse throws.
 */
export class ParseError extends SyntaxError
{
	constructor(match)
	{
		const error = match.error;

		super((error.endsWith(".") ? error.substring(0, error.length - 1) : error) + " at " + match.position + ".");

		this.name     = "ParseError";
		this.outcome  = match.outcome;
		this.position = match.position;
	}
}

/** The value of a match, or the refusal thrown: what a publication's throwing form returns. */
export function valueOrThrow(match)
{
	if (match.isSuccess)
		return match.value;

	throw new ParseError(match);
}

/** The input at a publication's door: a string, or a TypeError, as the C# parser throws for null. */
export function textOf(input)
{
	if (typeof input !== "string")
		throw new TypeError("The input is not a string.");

	return input;
}

/**
 * A refusal as the reading recorded it, made a match: where it stopped, whether it ran out of input
 * there, the sets said there by number (CUT_SET for the mark of a cut list), the parser's sets by
 * number, and the rule a refusal that names nothing is said not to match. Trusts its caller, a
 * printed parser: every number is in the table or is CUT_SET.
 */
export function refusal(position, starved, said, sets, rule)
{
	const recorded = [];

	for (const one of said)
		recorded.push(one === CUT_SET ? CUT_ITEMS : sets[one]);

	return Match.refused(
		starved ? "Starved" : "NoMatch", position, recorded,
		starved ? "Expected more input." : "Input does not match '" + rule + "'.");
}

/** The number a reading records for the mark of a list cut at its cap. */
export const CUT_SET = -3;

const CUT_ITEMS = Object.freeze([CUT]);

/**
 * The sentence a refusal is said in, over the sets recorded where it stopped: what the C# parser's
 * Match<T>.Error says over the same items, word for word.
 */
export function refusalWords(sets, otherwise)
{
	let expected = [];

	for (const set of sets ?? [])
		for (const item of set)
			expected.push(item);

	expected = unguarded(expected);

	if (expected.length === 0)
		return otherwise;

	// A rule's own words are the whole answer: the author took the wording.
	for (const item of expected)
		if (item.length > 0 && item[0] === OWN_WORDS)
			return item.substring(1);

	// The mark of a cut list is no thing wanted: the sentence says there were more.
	// Each thing once, in the order first said; a Set keeps it linear, as the C# parser's hash set does
	// for a refusal where every keyword of a language tied.
	const cut   = expected.includes(CUT);
	const named = [...new Set(expected.filter(item => item !== CUT))];

	if (named.length === 0)
		return "Expected many alternatives, among others.";

	const among = cut ? ", among others." : ".";

	if (named.length === 1)
		return "Expected " + named[0] + among;

	return "Expected " + named.slice(0, named.length - 1).join(", ") + " or " + named[named.length - 1] + among;
}

// What is wanted without the guards that said no, where anything else is; where only guards are, the
// words of the first that has its own, or that they said no.
function unguarded(expected)
{
	let guards = 0;
	let others = 0;

	for (const item of expected)
		if (item.length > 0 && item[0] === GUARD)
			guards++;
		else if (item !== CUT)
			others++;

	if (guards === 0)
		return expected;

	if (others > 0)
		return expected.filter(item => item.length === 0 || item[0] !== GUARD);

	for (const item of expected)
		if (item.length > 1 && item[0] === GUARD && item[1] === OWN_WORDS)
			return [item.substring(1)];

	const seen = [...new Set(expected.filter(item => item.length > 0 && item[0] === GUARD))];

	return [OWN_WORDS + seen.map(item => item.substring(1)).join(" or ") + " said no."];
}
