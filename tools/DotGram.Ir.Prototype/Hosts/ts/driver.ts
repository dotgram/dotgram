// Reads a batch of inputs with a printed parser and a host, and says of each what the C# side
// says of it: the verdict, the furthest position, what was built or what was expected, and the
// host calls where the host records them.
//
//   node --experimental-strip-types driver.ts <parser.ts> <host.ts> <entry> <batch> [answers] [throwOn]
//
// A batch is a count, then for each input its length in UTF-16 code units and the units, all
// little-endian: the inputs are the code units the C# parser read, lone surrogates included.

import { readFileSync } from "node:fs";
import { pathToFileURL } from "node:url";

import { Runtime, message } from "./runtime.ts";

const [parserPath, hostPath, entry, batchPath, answersPath, throwOn] = process.argv.slice(2);

const parser = await import(pathToFileURL(parserPath).href);
const hosts = await import(pathToFileURL(hostPath).href);

const answers = new Map<string, boolean>();

if (answersPath)
{
	for (const line of readFileSync(answersPath, "utf8").split("\n"))
	{
		const at = line.lastIndexOf("=");

		if (at > 0)
			answers.set(line.substring(0, at), line.substring(at + 1).trim() === "true");
	}
}

const batch = readFileSync(batchPath);
const count = batch.readInt32LE(0);
const out: string[] = [];
const P = new Runtime();
const counting = process.env.IR_COUNTS !== undefined;

const quietFirst = process.env.IR_QUIET_FIRST !== undefined;
const quietOnly = process.env.IR_QUIET_ONLY !== undefined;
const said = process.env.IR_SAID !== undefined;

// The rule a refusal that names nothing says it did not match, where the message is asked for.
const messageOf = process.env.IR_MESSAGE;

P.anyOwner = process.env.IR_ANY_OWNER !== undefined;
P.noCutCheck = process.env.IR_NO_CUT_CHECK !== undefined;

let at = 4;

for (let i = 0; i < count; i++)
{
	const length = batch.readInt32LE(at);

	at += 4;

	let text = "";

	for (let from = 0; from < length; from += 8192)
	{
		const units: number[] = [];

		for (let j = from; j < Math.min(length, from + 8192); j++)
			units.push(batch.readUInt16LE(at + j * 2));

		text += String.fromCharCode(...units);
	}

	at += length * 2;

	const { host, render, takeLog } = hosts.createHost(answers, throwOn || undefined);

	P.begin(text, host);

	try
	{
		// As a published C# parse reads: quietly first, writing down only how far it got, and where that
		// reading refuses, a second time for what the refusal says, with nothing built.
		let end: number;

		if (quietOnly)
		{
			// The quiet reading alone: what it wrote down of a refusal is only how far it got.
			P.silent = true;
			end = parser.parse(P, entry);
			P.silent = false;
		}
		else if (quietFirst)
		{
			P.silent = true;
			end = parser.parse(P, entry);
			P.silent = false;

			if (end < 0)
			{
				P.begin(text, host);
				P.unbuilt = 1;
				end = parser.parse(P, entry);
			}
		}
		else
			end = parser.parse(P, entry);

		out.push(end >= 0
			? "A " + end + " " + render(P.rv)
			: "R " + P.refusedAt + " " + P.refused.slice().sort((a, b) => a - b).join(","));

		// Whether the input ran out where it was refused, as the C# parser tells Incomplete from NoMatch: it stopped at the
		// end, or where a positive look began that ran out.
		const starved = P.outOfInput === P.refusedAt + 1 || P.refusedAt >= text.length;

		// The sets as said, in order, where the reading refused: each by its number, the mark of a cut list as -3; and
		// whether it starved.
		if (end < 0 && said)
		{
			out.push("S " + P.said.filter((one: number) => one !== -2).join(","));
			out.push("O " + (starved ? "1" : "0"));
		}

		// And the words it is said in, as the C# parser says them: the code units in hex, four digits each, for
		// a message quotes the input and may hold half a surrogate pair.
		if (end < 0 && messageOf !== undefined)
		{
			const otherwise = starved ? "Expected more input." : "Input does not match '" + messageOf + "'.";
			const words = message(P.said.filter((one: number) => one !== -2), parser.items, otherwise);

			let units = "";

			for (let j = 0; j < words.length; j++)
				units += words.charCodeAt(j).toString(16).padStart(4, "0");

			out.push("M " + units);
		}
	}
	catch (thrown)
	{
		out.push("T " + (thrown instanceof RangeError ? "stack" : String((thrown as Error).message)));
	}

	const calls = takeLog();

	// Where only the counts are asked for, the calls are counted and not written.
	const peak = P.held();

	P.release(4096);

	if (counting)
		out.push("K " + P.kSteps + " " + P.kEntered + " " + P.retries + " " + P.kJumps + " " + calls.length + " " + peak + " " + P.held());
	else
		for (const call of calls)
			out.push("L " + call);

	out.push(".");
}

process.stdout.write(out.join("\n") + "\n");
