// The types of runtime.js that a user of a parser dotgram writes in JavaScript holds: the match a
// publication answers with and the error its throwing form throws. A parser's own .d.ts imports
// these and names its publications over them, for example
//
//     export function parseJson(text: string): Json;              // throws ParseError
//     export function tryParseJson(text: string): Match<Json>;
//
// and, once the printer writes a UTF-8 form, will declare it so too:
//
//     export function parseJsonUtf8(bytes: Uint8Array, options?: Utf8Options): Json;
//     export function tryParseJsonUtf8(bytes: Uint8Array, options?: Utf8Options): Match<Json>;
//
// runtime.js exports more, for the printed parsers that import it; that is not declared here and is
// no contract with users.

/** What kind of answer a publication gave: the value, input that did not fit, or input that ran out. */
export type Outcome = "Success" | "NoMatch" | "Incomplete";

/**
 * How a publication's UTF-8 form takes bytes that are not UTF-8: refused (where it is not said), a refusal
 * "Input is not UTF-8." at the first such byte; or replaced, each ill-formed part one U+FFFD, as TextDecoder
 * replaces it. Its answers are in bytes; a byte order mark is read as text.
 */
export interface Utf8Options
{
	readonly illFormed?: "refuse" | "replace";
}

/**
 * A match with a value: what was recognized, where it began and how many UTF-16 code units it took (bytes, from
 * a UTF-8 form, where a place between the two units of a character of four bytes is where its bytes begin).
 */
export interface Success<T>
{
	readonly outcome: "Success";
	readonly isSuccess: true;
	readonly value: T;
	readonly position: number;
	readonly length: number;
	readonly error: null;
	toString(): string;
}

/** A match without one: where the input stopped fitting, in UTF-16 code units (bytes, from a UTF-8 form), and why. */
export interface Refusal
{
	readonly outcome: "NoMatch" | "Incomplete";
	readonly isSuccess: false;
	readonly value: undefined;
	readonly position: number;
	readonly length: 0;

	/** Why nothing was recognized, as the C# parser says it; built on the first ask. */
	readonly error: string;
	toString(): string;
}

/** What a publication answers with: the value, or why there is none. `isSuccess` or `outcome` tells which, and narrows `value`. */
export type Match<T> = Success<T> | Refusal;

/** The class of every match: `m instanceof Match` holds for what a publication answers. Not constructed by users. */
export declare const Match: {
	readonly prototype: Match<unknown>;
	[Symbol.hasInstance](value: unknown): value is Match<unknown>;
};

/** What a publication's throwing form throws: the refusal's sentence, with where it was said. */
export declare class ParseError extends SyntaxError
{
	private constructor();
	readonly name: "ParseError";
	readonly outcome: "NoMatch" | "Incomplete";
	readonly position: number;
}
