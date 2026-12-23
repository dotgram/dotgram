// The types of runtime.js: what a JavaScript parser dotgram writes answers with. A parser's own
// .d.ts imports these and names its publications over them, for example
//
//     export function parseJson(text: string): Json;              // throws ParseError
//     export function tryParseJson(text: string): Match<Json>;

/** What kind of answer a publication gave: the value, input that did not fit, or input that ran out. */
export type Outcome = "Success" | "NoMatch" | "Starved";

/** A match with a value: what was recognized, where it began and how many UTF-16 code units it took. */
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

/** A match without one: where the input stopped fitting, in UTF-16 code units, and why. */
export interface Refusal
{
	readonly outcome: "NoMatch" | "Starved";
	readonly isSuccess: false;
	readonly value: undefined;
	readonly position: number;
	readonly length: 0;

	/** Why nothing was recognized, as the C# parser says it; built on each ask. */
	readonly error: string;
	toString(): string;
}

/** What a publication answers with: the value, or why there is none. Tell them apart by `isSuccess` or `outcome`. */
export type Match<T> = Success<T> | Refusal;

export declare const Match: {
	success<T>(value: T, position: number, length: number): Success<T>;
	refused(outcome: "NoMatch" | "Starved", position: number, sets: ReadonlyArray<ReadonlyArray<string>> | null, otherwise: string): Refusal;
};

/** What a publication's throwing form throws: the refusal's sentence, with where it was said. */
export declare class ParseError extends SyntaxError
{
	constructor(match: Refusal);
	readonly name: "ParseError";
	readonly outcome: "NoMatch" | "Starved";
	readonly position: number;
}

/** The value of a match, or the refusal thrown as a ParseError. */
export declare function valueOrThrow<T>(match: Match<T>): T;

/** The input at a publication's door: a string, or a TypeError. */
export declare function textOf(input: unknown): string;

/** The number a reading records for the mark of a list cut at its cap. */
export declare const CUT_SET: -3;

/** A refusal as a reading recorded it, made a match. Called by printed parsers. */
export declare function refusal(position: number, starved: boolean, said: ReadonlyArray<number>, sets: ReadonlyArray<ReadonlyArray<string>>, rule: string): Refusal;

/** The sentence a refusal is said in, over the sets recorded where it stopped. */
export declare function refusalWords(sets: ReadonlyArray<ReadonlyArray<string>> | null, otherwise: string): string;
