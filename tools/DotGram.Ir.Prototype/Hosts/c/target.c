/* A printed parser answered through the product's C runtime (src/DotGram/Targets/C, copied beside
   this file): the reading as the prototype reads it, its answer made the dotgram_match a published
   C parser returns, from UTF-8 input and from UTF-16. The entries here are written by hand as the
   printer will write them; TargetRuntimeTests holds what they say to the C# parser.

     target <entry> <rule> <batch>

   A batch is a count, then for each input its length in bytes and its UTF-8 bytes, little-endian.
   Of each input, read as UTF-8 and again as the UTF-16 it decodes to: O the outcome, P the position,
   N the length (in bytes for UTF-8, in units for UTF-16), then V the value as the host writes it, or
   E the error and X the message, each as its bytes in hex. U what the UTF-16 reading answered, where
   it differs in anything but its units.

   The value lives in the prototype parser's own arena, until the next reading: this printer's
   parsers allocate there. A printer of the product allocates from the match's arena. */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "runtime.h"
#include "parser.h"
#include "dotgram.h"
#include "sets.h"

static const char *entry;
static const char *rule;

/* How a reading ended: where it stopped or how far it read, whether it ran out of input, and the
   sets it said there. */
typedef struct reading
{
	int32_t end;
	int32_t at;
	int     starved;
	size_t  count;
} reading;

static int32_t said[RT_TIE_CAP + 2];

/* What the printed entry of a publication does: a quiet reading, and where it refuses a second
   reading for what the refusal says, with nothing built. */
static reading readOnce(Parser *P, const char16_t *units, size_t length)
{
	reading r = { 0, 0, 0, 0 };

	rt_begin(P, units, (int32_t)length);
	host_begin(P, NULL, NULL);
	P->silent = true;
	r.end     = parse(P, entry);
	P->silent = false;

	if (r.end >= 0)
		return r;

	rt_begin(P, units, (int32_t)length);
	P->unbuilt = 1;
	parse(P, entry);

	r.at      = P->refusedAt;
	r.starved = P->outOfInput == P->refusedAt + 1 || P->refusedAt >= (int32_t)length;

	for (int32_t j = 0; j < P->saidCount && r.count < sizeof said / sizeof said[0]; j++)
		if (P->said[j] != RT_NOTHING)
			said[r.count++] = P->said[j];

	return r;
}

/* The reading made a match, at a position and over a length in the units of the input given. */
static dotgram_match *answer(Parser *P, dotgram_arena *arena, reading r, size_t position, size_t length)
{
	if (r.end >= 0)
		return dotgram_match_success(arena, P->rv.ptr, position, length);

	return dotgram_match_refused(arena, r.starved ? DOTGRAM_STARVED : DOTGRAM_NO_MATCH, position, json_sets, said, r.count, rule);
}

/* Over UTF-16: positions in units. */
static dotgram_match *try_parse_utf16(Parser *P, dotgram_arena *arena, const char16_t *units, size_t length)
{
	reading r = readOnce(P, units, length);

	return r.end >= 0 ? answer(P, arena, r, 0, (size_t)r.end) : answer(P, arena, r, (size_t)r.at, 0);
}

/* Over UTF-8: the text checked and turned into UTF-16 in the match's arena, positions in bytes. */
static dotgram_match *try_parse_utf8(Parser *P, const char *bytes, size_t length)
{
	dotgram_arena *arena = dotgram_arena_new();
	dotgram_text   text;
	size_t         bad;

	if (arena == NULL)
		return NULL;

	if (!dotgram_text_from_utf8(arena, bytes, length, &text, &bad))
	{
		if (bad == SIZE_MAX)
		{
			dotgram_arena_free(arena);
			return NULL;
		}

		return dotgram_match_not_utf8(arena, bad);
	}

	reading r = readOnce(P, text.units, text.length);

	if (r.end >= 0)
		return answer(P, arena, r, 0, dotgram_utf8_offset(&text, (size_t)r.end));

	return answer(P, arena, r, dotgram_utf8_offset(&text, (size_t)r.at), 0);
}

static void hex(const char *text)
{
	for (const unsigned char *at = (const unsigned char *)text; *at != '\0'; at++)
		printf("%02x", *at);
}

static void say(Parser *P, dotgram_match *match, const char *prefix)
{
	printf("%sO %s\n", prefix, dotgram_match_outcome(match) == DOTGRAM_SUCCESS ? "Success" : dotgram_match_outcome(match) == DOTGRAM_STARVED ? "Starved" : "NoMatch");
	printf("%sP %zu\n%sN %zu\n", prefix, dotgram_match_position(match), prefix, dotgram_match_length(match));

	if (dotgram_match_outcome(match) == DOTGRAM_SUCCESS)
	{
		/* The host writes the value to the output as text: a value of the reading just made. */
		Val value = { V_HOST, 0, 0, dotgram_match_value(match) };

		printf("%sV ", prefix);
		host_render(P, value);
		printf("\n");
	}
	else
	{
		printf("%sE ", prefix);
		hex(dotgram_match_error(match));
		printf("\n%sX ", prefix);
		hex(dotgram_match_message(match));
		printf("\n");
	}
}

int main(int argc, char **argv)
{
	if (argc != 4)
	{
		fprintf(stderr, "usage: target <entry> <rule> <batch>\n");
		return 2;
	}

	entry = argv[1];
	rule  = argv[2];

	FILE *file = fopen(argv[3], "rb");

	if (file == NULL)
		return 2;

	fseek(file, 0, SEEK_END);

	long     size  = ftell(file);
	uint8_t *batch = malloc((size_t)size);

	fseek(file, 0, SEEK_SET);

	if (batch == NULL || fread(batch, 1, (size_t)size, file) != (size_t)size)
		return 2;

	fclose(file);

	Parser   P     = { 0 };
	int32_t  count;
	uint8_t *at    = batch + 4;

	memcpy(&count, batch, 4);

	for (int32_t i = 0; i < count; i++)
	{
		int32_t length;

		memcpy(&length, at, 4);
		at += 4;

		dotgram_match *match = try_parse_utf8(&P, (const char *)at, (size_t)length);

		if (match == NULL)
			return 3;

		say(&P, match, "");

		/* The same text as UTF-16, where it is UTF-8 at all: the same answer, in units. */
		dotgram_arena *arena = dotgram_arena_new();
		dotgram_text   text;
		size_t         bad;

		if (dotgram_text_from_utf8(arena, (const char *)at, (size_t)length, &text, &bad))
		{
			dotgram_match *units = try_parse_utf16(&P, arena, text.units, text.length);

			if (units == NULL)
				return 3;

			say(&P, units, "U");
			dotgram_match_free(units);
		}
		else
			dotgram_arena_free(arena);

		dotgram_match_free(match);
		at += length;
		printf(".\n");
	}

	free(batch);

	return 0;
}
