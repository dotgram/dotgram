// A printed parser answered through the product's JavaScript runtime (src/DotGram/Targets/JavaScript,
// copied beside this file as dotgram-runtime.js): the reading as the prototype reads it, its answer
// made the Match and the ParseError a published JavaScript parser returns and throws. The entry here
// is written by hand as the printer will write it; TargetRuntimeTests holds what it says to the C#
// parser's Match and FormatException.
//
//   node <strip types> target.ts <parser.ts> <host.ts> <entry> <rule> <batch> [utf8]
//
// Of each input: O the outcome, P the position, N the length, then V the value as the host writes
// it, or E the error, S the sets said by number (the mark of a cut list as -3), and X the thrown
// message - each text as its UTF-16 code units in hex. With utf8 the batch holds bytes, each input
// read through the UTF-8 form twice, refusing and then replacing, an answer each, in bytes.

import { readFileSync } from "node:fs";
import { pathToFileURL } from "node:url";

import { Runtime } from "./runtime.ts";

const [parserPath, hostPath, entry, rule, batchPath, form] = process.argv.slice(2);

const parser = await import(pathToFileURL(parserPath).href);
const hosts  = await import(pathToFileURL(hostPath).href);
const target = await import(pathToFileURL(process.cwd() + "/dotgram-runtime.js").href);

const P = new Runtime();

// The sets the last refusal said, by number: TargetRuntimeTests has the C# parser's renderer say them.
let lastSaid: number[] = [];

// What the printed entry of a publication does: the door, a quiet reading, and where it refuses a
// second reading for what the refusal says, with nothing built.
function tryParse(input: unknown): any
{
	const text = target.textOf(input);
	const { host } = hosts.createHost();

	P.begin(text, host);
	P.silent = true;

	let end = parser.parse(P, entry);

	P.silent = false;

	if (end >= 0)
		return target.Match.success(P.rv, 0, end);

	P.begin(text, host);
	P.unbuilt = 1;
	end = parser.parse(P, entry);

	const starved = P.outOfInput === P.refusedAt + 1 || P.refusedAt >= text.length;
	const said    = P.said.filter((one: number) => one !== -2);

	lastSaid = said;

	return target.refusal(P.refusedAt, starved, said, parser.items, rule);
}

// The UTF-8 form, as the printer will write it: the string form over the text the bytes hold, the answer in bytes.
function tryParseUtf8(bytes: unknown, options?: { illFormed?: "refuse" | "replace" }): any
{
	const match = target.readUtf8(bytes, options, tryParse);

	if (match.error === "Input is not UTF-8.")
		lastSaid = [];

	return match;
}

function hex(text: string): string
{
	let units = "";

	for (let i = 0; i < text.length; i++)
		units += text.charCodeAt(i).toString(16).padStart(4, "0");

	return units;
}

const batch = readFileSync(batchPath);
const count = batch.readInt32LE(0);
const out: string[] = [];
const { render } = hosts.createHost();

let at = 4;

function answered(match: any): void
{
	out.push("O " + match.outcome, "P " + match.position, "N " + match.length);

	if (match.isSuccess)
		out.push("V " + hex(render(match.value)));
	else
	{
		out.push("E " + hex(match.error), "S " + lastSaid.join(","));

		try
		{
			target.valueOrThrow(match);
			out.push("X none");
		}
		catch (thrown)
		{
			out.push("X " + (thrown instanceof target.ParseError && thrown instanceof SyntaxError ? hex((thrown as Error).message) : "wrong"));
		}
	}

	out.push(".");
}

for (let i = 0; i < count; i++)
{
	const length = batch.readInt32LE(at);

	at += 4;

	if (form === "utf8")
	{
		const bytes = new Uint8Array(batch.subarray(at, at + length));

		at += length;
		answered(tryParseUtf8(bytes));
		answered(tryParseUtf8(bytes, { illFormed: "replace" }));
		continue;
	}

	let text = "";

	for (let j = 0; j < length; j++)
		text += String.fromCharCode(batch.readUInt16LE(at + j * 2));

	at += length * 2;

	answered(tryParse(text));
}

// The door: anything but a string is a TypeError, before any reading; of the UTF-8 form, anything but a
// Uint8Array, and an option it does not know, a RangeError.
for (const [door, wanted] of [[() => tryParse(null), TypeError], [() => tryParseUtf8("text"), TypeError], [() => tryParseUtf8(new Uint8Array(0), { illFormed: "keep" } as any), RangeError]] as const)
{
	try
	{
		door();
		out.push("D none");
	}
	catch (thrown)
	{
		out.push("D " + (thrown instanceof wanted ? wanted.name : "wrong"));
	}
}

process.stdout.write(out.join("\n") + "\n");
