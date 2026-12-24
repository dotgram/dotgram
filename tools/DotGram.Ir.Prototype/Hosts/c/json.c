/* A hand-written host for the JSON grammar of DotGram.Web (RFC 8259): the ten host functions its
   fragments were lifted into, building a tree, and the tree written back as DotGram.Web writes it.
   The numbers are the fragments' order in the grammar; parser.h says which text each one was.

   Ownership: the tree is the parser's arena's, like every value of a reading - a number points
   into the input, a string is undone into the arena - and it lives until the next reading begins.

   Text is UTF-8, as the reading's slices are. An escape \u of a surrogate is held as generalized
   UTF-8: a pair of escapes as the one character of four bytes the pair stands for, and a lone half
   as the three bytes its code point would take, which no well-formed UTF-8 holds. Two strings are then
   the same bytes exactly where the C# parser's are the same units. */

#include <stdio.h>

#include "runtime.h"
#include "parser.h"
#include "dotgram.h"

enum { J_NULL, J_FALSE, J_TRUE, J_NUMBER, J_STRING, J_ARRAY, J_OBJECT };

struct Member;

typedef struct Json
{
	int             kind;
	int32_t         count;    /* bytes of a number or a string, items of an array, members of an object */
	const char     *bytes;
	struct Json   **items;
	struct Member **members;
} Json;

typedef struct Member
{
	const char *name;
	int32_t     length;
	Json       *value;
} Member;

static Json json_null  = { J_NULL,  0, NULL, NULL, NULL };
static Json json_false = { J_FALSE, 0, NULL, NULL, NULL };
static Json json_true  = { J_TRUE,  0, NULL, NULL, NULL };

static Json *make(Parser *P, int kind)
{
	Json *json = rt_alloc(P, sizeof(Json));

	memset(json, 0, sizeof(Json));
	json->kind = kind;

	return json;
}

static uint32_t hex(char digit)
{
	return (uint32_t)(digit <= '9' ? digit - '0' : (digit | 0x20) - 'a' + 10);
}

/* The four digits of an escape \u at `at`, the backslash's place. */
static uint32_t escapedUnit(const char *text, int32_t at)
{
	return hex(text[at + 2]) << 12 | hex(text[at + 3]) << 8 | hex(text[at + 4]) << 4 | hex(text[at + 5]);
}

/* A code point in (generalized) UTF-8: a surrogate in the three bytes of any other point of the plane. */
static int32_t encoded(char *out, uint32_t point)
{
	if (point < 0x80)
	{
		out[0] = (char)point;
		return 1;
	}

	if (point < 0x800)
	{
		out[0] = (char)(0xC0 | point >> 6);
		out[1] = (char)(0x80 | (point & 0x3F));
		return 2;
	}

	if (point < 0x10000)
	{
		out[0] = (char)(0xE0 | point >> 12);
		out[1] = (char)(0x80 | (point >> 6 & 0x3F));
		out[2] = (char)(0x80 | (point & 0x3F));
		return 3;
	}

	out[0] = (char)(0xF0 | point >> 18);
	out[1] = (char)(0x80 | (point >> 12 & 0x3F));
	out[2] = (char)(0x80 | (point >> 6 & 0x3F));
	out[3] = (char)(0x80 | (point & 0x3F));
	return 4;
}

/* The token as it was read, quotation marks and all, to the text it stands for (section 7). No longer
   than the token: an escape of six bytes stands for three at most, a pair of twelve for four. */
static const char *unescaped(Parser *P, Val token, int32_t *length)
{
	const char *inside = P->text + token.from + 1;
	int32_t     count  = token.to - token.from - 2;
	char       *out    = rt_alloc(P, (size_t)count + 1);
	int32_t     made   = 0;

	for (int32_t at = 0; at < count; at++)
	{
		char unit = inside[at];

		if (unit != '\\')
		{
			out[made++] = unit;
			continue;
		}

		char escaped = inside[at + 1];

		switch (escaped)
		{
			case 'b': out[made++] = '\b'; break;
			case 'f': out[made++] = '\f'; break;
			case 'n': out[made++] = '\n'; break;
			case 'r': out[made++] = '\r'; break;
			case 't': out[made++] = '\t'; break;

			case 'u':
			{
				uint32_t point = escapedUnit(inside, at);

				at += 5;

				/* A high half escaped and a low one escaped after it are one character. */
				if (point >= 0xD800 && point <= 0xDBFF && at + 6 < count && inside[at + 1] == '\\' && inside[at + 2] == 'u')
				{
					uint32_t low = escapedUnit(inside, at + 1);

					if (low >= 0xDC00 && low <= 0xDFFF)
					{
						point = 0x10000 + ((point - 0xD800) << 10 | (low - 0xDC00));
						at   += 6;
					}
				}

				made += encoded(out + made, point);
				continue;
			}

			default:
				out[made++] = escaped;
				break;
		}

		at++;
	}

	*length = made;

	return out;
}

static Val joined(Parser *P, Val first, Val rest)
{
	List *all = NULL;

	if (first.kind != V_NONE)
	{
		List *more = rest.ptr;

		all = list_add(P, NULL, first);

		for (int32_t i = 0; i < more->count; i++)
			all = list_add(P, all, more->items[i]);
	}

	return val_items(P, all);
}

Val host_c0(Parser *P) { (void)P; return val_host(&json_false); }
Val host_c1(Parser *P) { (void)P; return val_host(&json_null); }
Val host_c2(Parser *P) { (void)P; return val_host(&json_true); }

Val host_c3(Parser *P, Val text)
{
	Json *json = make(P, J_NUMBER);

	json->bytes = P->text + text.from;
	json->count = text.to - text.from;

	return val_host(json);
}

Val host_c4(Parser *P, Val text)
{
	Json *json = make(P, J_STRING);

	json->bytes = unescaped(P, text, &json->count);

	return val_host(json);
}

Val host_c5(Parser *P, Val members)
{
	Json *json = make(P, J_OBJECT);
	List *list = members.ptr;

	json->count   = list->count;
	json->members = rt_alloc(P, sizeof(Member *) * (size_t)(list->count + 1));

	for (int32_t i = 0; i < list->count; i++)
		json->members[i] = list->items[i].ptr;

	return val_host(json);
}

Val host_c6(Parser *P, Val first, Val rest)
{
	return joined(P, first, rest);
}

Val host_c7(Parser *P, Val name, Val value)
{
	Member *member = rt_alloc(P, sizeof(Member));

	member->name  = unescaped(P, name, &member->length);
	member->value = value.ptr;

	return val_host(member);
}

Val host_c8(Parser *P, Val items)
{
	Json *json = make(P, J_ARRAY);
	List *list = items.ptr;

	json->count = list->count;
	json->items = rt_alloc(P, sizeof(Json *) * (size_t)(list->count + 1));

	for (int32_t i = 0; i < list->count; i++)
		json->items[i] = list->items[i].ptr;

	return val_host(json);
}

Val host_c9(Parser *P, Val first, Val rest)
{
	return joined(P, first, rest);
}

/* A string as DotGram.Web writes it: every surrogate, of a pair or alone, as an escape of its unit. */
static void quoted(const char *bytes, int32_t length)
{
	putchar('"');

	for (int32_t i = 0, width = 1; i < length; i += width)
	{
		uint32_t unit = 0;

		width = (int32_t)dotgram_utf8_step(bytes, (size_t)length, (size_t)i, &unit);

		if (width == 4)
		{
			uint32_t point = ((uint32_t)bytes[i] & 0x07) << 18 | ((uint32_t)bytes[i + 1] & 0x3F) << 12 | ((uint32_t)bytes[i + 2] & 0x3F) << 6 | ((uint32_t)bytes[i + 3] & 0x3F);

			printf("\\u%04x\\u%04x", 0xD800 + ((point - 0x10000) >> 10), 0xDC00 + ((point - 0x10000) & 0x3FF));
			continue;
		}

		if (width == 0)
		{
			/* A lone half, as unescaped holds it. */
			width = 3;
			printf("\\u%04x", ((uint32_t)bytes[i] & 0x0F) << 12 | ((uint32_t)bytes[i + 1] & 0x3F) << 6 | ((uint32_t)bytes[i + 2] & 0x3F));
			continue;
		}

		if (width > 1)
		{
			fwrite(bytes + i, 1, (size_t)width, stdout);
			continue;
		}

		switch (unit)
		{
			case '"':  fputs("\\\"", stdout); break;
			case '\\': fputs("\\\\", stdout); break;
			case '\b': fputs("\\b", stdout);  break;
			case '\f': fputs("\\f", stdout);  break;
			case '\n': fputs("\\n", stdout);  break;
			case '\r': fputs("\\r", stdout);  break;
			case '\t': fputs("\\t", stdout);  break;

			default:
				if (unit < 0x20)
					printf("\\u%04x", unit);
				else
					putchar((int)unit);

				break;
		}
	}

	putchar('"');
}

/* What is still to be written: a value, a text, or the name of a member with its colon. */
typedef struct Pending
{
	int         kind;
	const void *what;
} Pending;

static Pending *pending;
static size_t   pending_count, pending_room;

static void push(int kind, const void *what)
{
	if (pending_count == pending_room)
	{
		pending_room = pending_room == 0 ? 256 : pending_room * 2;
		pending      = realloc(pending, sizeof(Pending) * pending_room);
	}

	pending[pending_count++] = (Pending){ kind, what };
}

void host_begin(Parser *P, const char *answers, const char *throwOn)
{
	(void)P;
	(void)answers;
	(void)throwOn;
}

/* With a stack of its own: a text the parser read may nest deeper than a call stack goes. */
void host_render(Parser *P, Val value)
{
	(void)P;
	push(0, value.ptr);

	while (pending_count > 0)
	{
		Pending next = pending[--pending_count];

		if (next.kind == 1)
		{
			fputs(next.what, stdout);
			continue;
		}

		if (next.kind == 2)
		{
			const Member *member = next.what;

			quoted(member->name, member->length);
			putchar(':');
			continue;
		}

		const Json *json = next.what;

		switch (json->kind)
		{
			case J_OBJECT:
				putchar('{');
				push(1, "}");

				for (int32_t i = json->count - 1; i >= 0; i--)
				{
					push(0, json->members[i]->value);
					push(2, json->members[i]);

					if (i > 0)
						push(1, ",");
				}

				break;

			case J_ARRAY:
				putchar('[');
				push(1, "]");

				for (int32_t i = json->count - 1; i >= 0; i--)
				{
					push(0, json->items[i]);

					if (i > 0)
						push(1, ",");
				}

				break;

			case J_STRING:
				quoted(json->bytes, json->count);
				break;

			case J_NUMBER:
				fwrite(json->bytes, 1, (size_t)json->count, stdout);

				break;

			case J_TRUE:  fputs("true", stdout);  break;
			case J_FALSE: fputs("false", stdout); break;
			default:      fputs("null", stdout);  break;
		}
	}
}

void host_end(Parser *P)
{
	(void)P;
}
