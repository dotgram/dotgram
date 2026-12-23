// A printed parser answered through the product's JavaScript runtime (src/DotGram/Targets/JavaScript,
// copied beside this file as dotgram-runtime.js): the reading as the prototype reads it, its answer
// made the Match and the ParseError a published JavaScript parser returns and throws. The entry here
// is written by hand as the printer will write it; TargetRuntimeTests holds what it says to the C#
// parser's Match and FormatException.
//
//   node <strip types> target.ts <parser.ts> <host.ts> <entry> <rule> <batch>
//
// Of each input: O the outcome, P the position, N the length, then V the value as the host writes
// it, or E the error, W what the prototype's own renderer says over the same sets, and X the thrown
// message - each text as its UTF-16 code units in hex.

import { readFileSync } from "node:fs";
import { pathToFileURL } from "node:url";

import { Runtime, message } from "./runtime.ts";

const [parserPath, hostPath, entry, rule, batchPath] = process.argv.slice(2);

const parser = await import(pathToFileURL(parserPath).href);
const hosts  = await import(pathToFileURL(hostPath).href);
const target = await import(pathToFileURL(process.cwd() + "/dotgram-runtime.js").href);

const P = new Runtime();

// What the prototype's own renderer says of the last refusal: the words the runtime's are held to.
let prototypeWords = "";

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

	prototypeWords = message(said, parser.items, starved ? "Expected more input." : "Input does not match '" + rule + "'.");

	return target.refusal(P.refusedAt, starved, said, parser.items, rule);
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

for (let i = 0; i < count; i++)
{
	const length = batch.readInt32LE(at);

	at += 4;

	let text = "";

	for (let j = 0; j < length; j++)
		text += String.fromCharCode(batch.readUInt16LE(at + j * 2));

	at += length * 2;

	const match = tryParse(text);

	out.push("O " + match.outcome, "P " + match.position, "N " + match.length);

	if (match.isSuccess)
		out.push("V " + hex(render(match.value)));
	else
	{
		out.push("E " + hex(match.error), "W " + hex(prototypeWords));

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

// The door: anything but a string is a TypeError, before any reading.
try
{
	tryParse(null);
	out.push("D none");
}
catch (thrown)
{
	out.push("D " + (thrown instanceof TypeError ? "TypeError" : "wrong"));
}

process.stdout.write(out.join("\n") + "\n");
