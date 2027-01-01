// A probe's hand-written host for the parts of a link the Markdown inline grammar reads on their
// own: a title, a label and a literal text with its escapes and references resolved. The numbers
// are the fragments' order in the grammar, which the probe checks before it reads anything.
//
// The named references come from markdown-entities.json, which the probe writes out of the C#
// table beside this file: name without '&' and ';', then what it stands for.

import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const table: Record<string, string> = JSON.parse(
	readFileSync(join(dirname(fileURLToPath(import.meta.url)), "markdown-entities.json"), "utf8"));

const REPLACEMENT = "\uFFFD";

function numeric(digits: string, radix: number): string
{
	let code = 0;

	for (const digit of digits)
	{
		code = code * radix + parseInt(digit, radix);

		if (code > 0x10ffff)
			return REPLACEMENT;
	}

	if (code === 0 || (code >= 0xd800 && code <= 0xdfff))
		return REPLACEMENT;

	return String.fromCodePoint(code);
}

// What follows a reference's '&' through its ';' stands for, or undefined where it names nothing.
function reference(body: string): string | undefined
{
	if (body.length < 2)
		return undefined;

	if (body[0] !== "#")
		return Object.prototype.hasOwnProperty.call(table, body.substring(0, body.length - 1))
			? table[body.substring(0, body.length - 1)]
			: undefined;

	return body[1] === "x" || body[1] === "X"
		? numeric(body.substring(2, body.length - 1), 16)
		: numeric(body.substring(1, body.length - 1), 10);
}

function isLabel(label: string): boolean
{
	if (label.length > 999)
		return false;

	for (const unit of label)
		if (unit !== " " && unit !== "\t" && unit !== "\n")
			return true;

	return false;
}

const concat = (parts: string[]): string => parts.join("");

export const host = {
	c20: concat,
	c21: concat,
	c22: concat,
	g23: (label: string): boolean => isLabel(label),
	c24: concat,
	c25: (c: string): string => c.length === 0 ? "\\" : c,
	c26: (body: string): string => reference(body) ?? "&" + body,
};

// As the probe's C# side spells a string: quoted, with quotes, backslashes and anything outside
// printable ASCII as \u and four hexadecimal digits.
function quoted(text: string): string
{
	let out = "\"";

	for (let i = 0; i < text.length; i++)
	{
		const unit = text.charCodeAt(i);

		if (unit === 0x22 || unit === 0x5c || unit < 0x20 || unit > 0x7e)
			out += "\\u" + unit.toString(16).padStart(4, "0");
		else
			out += text[i];
	}

	return out + "\"";
}

export function createHost()
{
	return { host, render: (value: string) => quoted(value), takeLog: (): string[] => [] };
}
