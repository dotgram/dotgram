// The JavaScript runtime's own tests, with node's test runner and nothing else:
//
//     node --test tests/Targets/JavaScript/
//
// What a printed parser answers with is held to the C# parser by the differential over the JSON
// corpus (tools/DotGram.Ir.Prototype, TargetRuntimeTests); here, the runtime on its own.

import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { runInNewContext } from "node:vm";

import { CUT_SET, Match, ParseError, readUtf8, refusal, refusalWords, textOf, valueOrThrow } from "../../../src/DotGram/Targets/JavaScript/runtime.js";

import { consume } from "./consumer.js";

// The cases both runtimes read: refusal-words.txt beside this directory.
function cases()
{
	const text  = readFileSync(new URL("../refusal-words.txt", import.meta.url), "utf8").replace(/\r\n/g, "\n");
	const all   = [];
	let   start = 1;
	let   one   = null;

	text.split("\n").forEach((line, index) =>
	{
		if (line.startsWith("#"))
			return;

		if (line === "")
		{
			if (one !== null)
				all.push(one);

			one = null;
			return;
		}

		if (one === null)
		{
			start = index + 1;
			one   = { line: start, sets: [], said: [], rule: null, starved: false, words: null };
		}

		const [kind, ...rest] = line.split("\t");

		switch (kind)
		{
			case "set":
				one.said.push(one.sets.length);
				one.sets.push(rest.map(item => item.replace("\\2", "\u0002").replace("\\0", "\u0000")));
				break;

			case "cut":     one.said.push(CUT_SET);  break;
			case "rule":    one.rule    = rest[0];   break;
			case "starved": one.starved = true;      break;
			case "words":   one.words   = rest[0];   break;
			default:        throw new Error("refusal-words.txt line " + (index + 1) + ": " + line);
		}
	});

	if (one !== null)
		all.push(one);

	return all;
}

test("a refusal says what the C# parser says over the same sets", () =>
{
	const all = cases();

	assert.ok(all.length >= 17);

	for (const one of all)
	{
		const match = refusal(7, one.starved, one.said, one.sets, one.rule);

		assert.equal(match.error, one.words, "refusal-words.txt line " + one.line);
		assert.equal(match.outcome, one.starved ? "Incomplete" : "NoMatch");
	}
});

test("refusalWords says the otherwise where nothing was recorded", () =>
{
	assert.equal(refusalWords(null, "Expected more input."), "Expected more input.");
	assert.equal(refusalWords([], "Input does not match 'X'."), "Input does not match 'X'.");
});

test("a success holds its value and says nothing", () =>
{
	const match = Match.success({ kind: "null" }, 0, 4);

	assert.equal(match.isSuccess, true);
	assert.equal(match.outcome, "Success");
	assert.deepEqual(match.value, { kind: "null" });
	assert.equal(match.position, 0);
	assert.equal(match.length, 4);
	assert.equal(match.error, null);
	assert.equal(Match.success(null, 0, 4).toString(), "Success at 0: null");
	assert.equal(Match.success(12, 0, 2).toString(), "Success at 0: 12");
	assert.ok(Object.isFrozen(match));
});

test("a refusal has no value, and says where and why", () =>
{
	const match = refusal(5, false, [0], [["','", "']'"]], "Json");

	assert.equal(match.isSuccess, false);
	assert.equal(match.value, undefined);
	assert.equal(match.length, 0);
	assert.equal(match.position, 5);
	assert.equal(match.toString(), "NoMatch at 5: Expected ',' or ']'.");
	assert.equal(refusal(9, true, [], [], "Json").toString(), "Incomplete at 9: Expected more input.");
});

test("the throwing form throws the sentence with where, before its full stop", () =>
{
	const match = refusal(5, false, [0], [["','", "']'"]], "Json");

	assert.throws(() => valueOrThrow(match), error =>
	{
		assert.ok(error instanceof ParseError);
		assert.ok(error instanceof SyntaxError);
		assert.equal(error.name, "ParseError");
		assert.equal(error.message, "Expected ',' or ']' at 5.");
		assert.equal(error.outcome, "NoMatch");
		assert.equal(error.position, 5);

		return true;
	});

	// A rule's own words without a full stop keep all of them.
	assert.throws(() => valueOrThrow(refusal(3, false, [0], [["\u0000a name"]], "Json")), { message: "a name at 3." });
	assert.equal(valueOrThrow(Match.success(42, 0, 2)), 42);
});

test("the door takes a string and nothing else", () =>
{
	assert.equal(textOf("[1]"), "[1]");
	assert.equal(textOf(""), "");

	for (const wrong of [null, undefined, 1, {}, ["["], new String("[")])
		assert.throws(() => textOf(wrong), TypeError);
});

// A publication's string form for readUtf8 to call: it matches the whole text, or refuses at `at` units.
function whole(text)
{
	return Match.success(text, 0, text.length);
}

function refusingAt(at)
{
	return () => refusal(at, false, [0], [["']'"]], "Json");
}

test("the UTF-8 door takes a Uint8Array and the options it knows, and nothing else", () =>
{
	assert.equal(readUtf8(new Uint8Array([0x5B, 0x31, 0x5D]), undefined, whole).value, "[1]");
	assert.equal(readUtf8(new Uint8Array(0), { illFormed: "replace" }, whole).value, "");
	assert.equal(readUtf8(Buffer.from("ж", "utf8"), {}, whole).value, "ж", "a Buffer is a Uint8Array");
	assert.equal(readUtf8(runInNewContext("new Uint8Array([0x61])"), {}, whole).value, "a", "and one of another realm");

	for (const wrong of [null, undefined, "[1]", [0x5B], new ArrayBuffer(1), new Uint16Array(1), new Int8Array(1), new Uint8ClampedArray(1), new DataView(new ArrayBuffer(1))])
		assert.throws(() => readUtf8(wrong, undefined, whole), TypeError);

	for (const wrong of ["keep", "Refuse", 1, false])
		assert.throws(() => readUtf8(new Uint8Array(0), { illFormed: wrong }, whole), RangeError);
});

// Bytes from their hex.
function bytes(hex)
{
	return new Uint8Array(hex.match(/../g)?.map(one => parseInt(one, 16)) ?? []);
}

test("text that is not UTF-8 is refused at the first byte that begins no character, or replaced as TextDecoder does", () =>
{
	const cases =
	[
		["61C328", 1],          // a lead byte without its continuation
		["6180", 1],            // a stray continuation byte
		["C0AF", 0],            // an overlong form
		["E08080", 0],
		["F08FBFBF", 0],
		["EDA080", 0],          // an encoded surrogate
		["F4908080", 0],        // past U+10FFFF
		["F5", 0], ["FF", 0],
		["E282", 0],            // a text that ends inside a character
		["F09F98", 0],
		["61F09F9880E2", 5],    // after a character of four bytes
	];

	for (const [hex, at] of cases)
	{
		const input   = bytes(hex);
		const refused = readUtf8(input, undefined, whole);

		assert.equal(refused.toString(), "NoMatch at " + at + ": Input is not UTF-8.", hex);
		assert.throws(() => valueOrThrow(refused), { message: "Input is not UTF-8 at " + at + "." });

		const replaced = readUtf8(input, { illFormed: "replace" }, whole);

		assert.equal(replaced.value, new TextDecoder().decode(input), hex);
		assert.deepEqual([replaced.position, replaced.length], [0, input.length], hex);
	}

	// Where the grammar refuses in front of the first ill-formed byte, its refusal stands: the reading never came to it.
	assert.equal(readUtf8(bytes("61626364C3"), undefined, refusingAt(2)).toString(), "NoMatch at 2: Expected ']'.");
	assert.equal(readUtf8(bytes("61626364C3"), undefined, refusingAt(4)).toString(), "NoMatch at 4: Input is not UTF-8.");
	assert.equal(readUtf8(bytes("61626364C3"), undefined, refusingAt(5)).toString(), "NoMatch at 4: Input is not UTF-8.");

	// A byte order mark is text: kept, as the C target keeps it.
	assert.equal(readUtf8(bytes("EFBBBF61"), undefined, whole).value, "\uFEFFa");
	assert.equal(readUtf8(bytes("EFBBBF61"), { illFormed: "replace" }, whole).value, "\uFEFFa");
});

test("an answer is given in bytes, a place between halves where the character begins", () =>
{
	const input = new TextEncoder().encode("aж€😀b");   // bytes 0, 1, 3, 6, 10; units 0, 1, 2, 3 and 4, 5
	const at    = unit => readUtf8(input, undefined, () => Match.success(null, unit, 0)).position;

	assert.deepEqual([0, 1, 2, 3, 4, 5, 6].map(at), [0, 1, 3, 6, 6, 10, 11]);
	assert.deepEqual([readUtf8(input, undefined, whole).length, readUtf8(input, undefined, () => Match.success(7, 1, 3)).length], [11, 5], "the whole, and from ж to between the halves of 😀");

	// A refusal keeps its sets, said again over the new place.
	const moved = readUtf8(input, undefined, refusingAt(5));

	assert.equal(moved.toString(), "NoMatch at 10: Expected ']'.");
	assert.ok(moved instanceof Match && Object.isFrozen(moved));

	// Replaced, an ill-formed part is one unit, however many bytes it took.
	const broken = bytes("61E282F09F98806162");   // a, a cut €, 😀, a, b
	const place  = unit => readUtf8(broken, { illFormed: "replace" }, () => Match.success(null, unit, 0)).position;

	assert.equal(readUtf8(broken, { illFormed: "replace" }, whole).value, "a\uFFFD😀ab");
	assert.deepEqual([0, 1, 2, 3, 4, 5, 6].map(place), [0, 1, 3, 3, 7, 8, 9]);
});

test("a cut mark is one per said, and the table is not changed by a refusal", () =>
{
	const sets  = [["'a'"], ["'b'"]];
	const match = refusal(1, false, [0, 1, CUT_SET], sets, "Json");

	assert.equal(match.error, "Expected 'a' or 'b', among others.");
	assert.equal(match.error, "Expected 'a' or 'b', among others.");
	assert.deepEqual(sets, [["'a'"], ["'b'"]]);
});

test("what runtime.d.ts declares is there, of the kind it says", () =>
{
	const refused = refusal(3, false, [0, CUT_SET], [["','"]], "Numbers");

	consume((condition, what) => assert.ok(condition, what), [Match.success([1, 2], 0, 5), refused], () => valueOrThrow(refused));
});

test("past sixteen items each is said once, in the order first said, in linear time", () =>
{
	const texts  = Array.from({ length: 16000 }, (_, i) => "k" + i);
	const twice  = texts.flatMap(text => [text, text]);
	const named  = refusal(0, false, [0], [twice], "R").error;
	const guards = refusal(0, false, [0], [twice.map(text => "\u0002" + text)], "R").error;

	assert.equal(named, "Expected " + texts.slice(0, -1).join(", ") + " or " + texts[texts.length - 1] + ".");
	assert.equal(guards, texts.join(" or ") + " said no.");
});
