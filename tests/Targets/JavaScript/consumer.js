// @ts-check
//
// A user of the runtime in plain JavaScript with JSDoc types, as a TypeScript-checked project would
// write one. Two checks hold runtime.d.ts to runtime.js through it: tsc reads it against the .d.ts
// (run.sh, where a pinned tsc is given), and runtime.test.js runs it against the .js, asserting that
// every field the .d.ts declares is there and of the kind it says.

import { CUT_SET, Match, ParseError, refusal, textOf, valueOrThrow } from "../../../src/DotGram/Targets/JavaScript/runtime.js";

/** @typedef {import("../../../src/DotGram/Targets/JavaScript/runtime.js").Match<number[]>} Numbers */
/** @typedef {import("../../../src/DotGram/Targets/JavaScript/runtime.js").Outcome} Outcome */

/** @param {(condition: boolean, what: string) => void} ok */
export function consume(ok)
{
	/** @type {Numbers} */
	const read = Match.success([1, 2], 0, 5);

	/** @type {Numbers} */
	const refused = refusal(3, false, [0, CUT_SET], [["','"]], "Numbers");

	/** @type {Outcome[]} */
	const outcomes = ["Success", "NoMatch", "Starved"];

	for (const match of [read, refused])
	{
		ok(outcomes.includes(match.outcome), "outcome is one of three");
		ok(typeof match.isSuccess === "boolean", "isSuccess is a boolean");
		ok(typeof match.position === "number", "position is a number");
		ok(typeof match.length === "number", "length is a number");
		ok(typeof match.toString() === "string", "toString is a string");

		if (match.isSuccess)
		{
			/** @type {number[]} */
			const values = match.value;

			ok(Array.isArray(values), "a success's value is what was built");
			ok(match.error === null, "a success's error is null");
			ok(match.outcome === "Success", "a success says so");
		}
		else
		{
			/** @type {string} */
			const error = match.error;

			ok(typeof error === "string", "a refusal's error is a string");
			ok(match.value === undefined, "a refusal's value is undefined");
			ok(match.length === 0, "a refusal's length is 0");
			ok(match.outcome === "NoMatch" || match.outcome === "Starved", "a refusal says which");
		}
	}

	try
	{
		valueOrThrow(refused);
		ok(false, "a refusal is thrown");
	}
	catch (thrown)
	{
		ok(thrown instanceof ParseError && thrown instanceof SyntaxError, "a ParseError, a SyntaxError");

		if (thrown instanceof ParseError)
		{
			/** @type {number} */
			const at = thrown.position;

			/** @type {"NoMatch" | "Starved"} */
			const outcome = thrown.outcome;

			ok(at === 3 && outcome === "NoMatch" && thrown.name === "ParseError" && typeof thrown.message === "string", "it says where and why");
		}
	}

	/** @type {number[]} */
	const values = valueOrThrow(read);

	/** @type {string} */
	const text = textOf("[1, 2]");

	ok(values.length === 2 && text.length === 6, "the throwing form returns the value; the door, the text");
}
