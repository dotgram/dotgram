// @ts-check
//
// A user of a parser's answers in plain JavaScript with JSDoc types, as a TypeScript-checked project
// would write one, using only what runtime.d.ts declares. Two checks hold runtime.d.ts to runtime.js
// through it: tsc reads it against the .d.ts (run.sh, where a pinned tsc is given), and
// runtime.test.js runs it over matches and an error runtime.js made, asserting that every field the
// .d.ts declares is there and of the kind it says.

import { Match, ParseError } from "../../../src/DotGram/Targets/JavaScript/runtime.js";

/** @typedef {import("../../../src/DotGram/Targets/JavaScript/runtime.js").Match<number[]>} Numbers */
/** @typedef {import("../../../src/DotGram/Targets/JavaScript/runtime.js").Outcome} Outcome */
/** @typedef {import("../../../src/DotGram/Targets/JavaScript/runtime.js").Utf8Options} Utf8Options */

/**
 * @param {(condition: boolean, what: string) => void} ok
 * @param {Numbers[]} matches a success and a refusal, as a publication answers
 * @param {() => number[]} parse a throwing form that throws
 */
export function consume(ok, matches, parse)
{
	/** @type {Outcome[]} */
	const outcomes = ["Success", "NoMatch", "Incomplete"];

	/** @type {Utf8Options[]} */
	const forms = [{}, { illFormed: "refuse" }, { illFormed: "replace" }];

	ok(forms.every(form => form.illFormed === undefined || form.illFormed === "refuse" || form.illFormed === "replace"), "a UTF-8 form refuses or replaces");

	for (const match of matches)
	{
		ok(match instanceof Match, "a match is a Match");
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
			ok(match.outcome === "NoMatch" || match.outcome === "Incomplete", "a refusal says which");
		}
	}

	try
	{
		parse();
		ok(false, "a refusal is thrown");
	}
	catch (thrown)
	{
		ok(thrown instanceof ParseError && thrown instanceof SyntaxError, "a ParseError, a SyntaxError");

		if (thrown instanceof ParseError)
		{
			/** @type {number} */
			const at = thrown.position;

			/** @type {"NoMatch" | "Incomplete"} */
			const outcome = thrown.outcome;

			ok(typeof at === "number" && (outcome === "NoMatch" || outcome === "Incomplete") && thrown.name === "ParseError" && typeof thrown.message === "string", "it says where and why");
		}
	}
}
