/* A printed parser answered through the product's C runtime (src/DotGram/Targets/C, copied beside
   this file): the reading as the prototype reads it, its answer made the dotgram_match a published
   C parser returns, through the two forms a publication has. The forms are written here by hand as
   the printer will write them, publication_utf8 and publication_utf16 standing for a publication's
   own names; TargetRuntimeTests holds what they say to the C# parser.

     target <entry> <rule> <batch>

   A batch is a count, then for each input: the forms to read it through (a bit each: 1 UTF-8, 2 UTF-8
   with ill-formed parts replaced, 4 UTF-16, 8 UTF-16 with lone surrogates replaced), its length in
   bytes and its bytes, its length in units and its units, all little-endian. Of each form, under its
   mark ("", R, U, W): O the outcome, P the position, N the length (in bytes for UTF-8, in units for
   UTF-16), then V the value as the host writes it, or E the error and X the message, each as its
   bytes in hex, and S the sets the reading said there, by number. A line "." ends the input.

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

/* The prototype's reading, which the forms share: they are called one at a time. */
static Parser parser;

/* How a reading ended: where it stopped or how far it read, whether it ran out of input, the sets it
   said there, and where it met text that is not UTF-8 (-1 where it did not). */
typedef struct reading
{
	int32_t end;
	int32_t at;
	int     starved;
	size_t  count;
	int32_t notUtf8;
} reading;

/* Whether the reading stopped on text that is not UTF-8: its answer is that, not what it read. */
static int stopped(Parser *P, reading *r)
{
	r->notUtf8 = P->illFormed;

	return r->notUtf8 >= 0;
}

static int32_t said[RT_TIE_CAP + 2];

/* What the printed entry of a publication does: a quiet reading, and where it refuses a second
   reading for what the refusal says, with nothing built. A reading that met text that is not UTF-8
   stopped there, whatever it then answered; one that refused for its own reasons has the place of the
   refusal decoded once, which may be where the text stops being UTF-8. */
static reading readOnce(Parser *P, const char *bytes, size_t length)
{
	reading r = { 0, 0, 0, 0, -1 };

	rt_begin(P, bytes, (int32_t)length);
	host_begin(P, NULL, NULL);
	P->silent = true;
	r.end     = parse(P, entry);
	P->silent = false;

	if (stopped(P, &r) || r.end >= 0)
		return r;

	rt_begin(P, bytes, (int32_t)length);
	P->unbuilt = 1;
	parse(P, entry);

	if (stopped(P, &r))
		return r;

	r.at      = P->refusedAt;
	r.starved = P->outOfInput == P->refusedAt + 1 || P->refusedAt >= (int32_t)length;

	for (int32_t j = 0; j < P->saidCount && r.count < sizeof said / sizeof said[0]; j++)
		if (P->said[j] != RT_NOTHING)
			said[r.count++] = P->said[j];

	uint32_t unit;

	if ((size_t)r.at < length && dotgram_utf8_step(bytes, length, (size_t)r.at, &unit) == 0)
		r.notUtf8 = r.at;

	return r;
}

/* The reading made a match, at a position and over a length in the units of the input given. */
static dotgram_match *answer(Parser *P, dotgram_arena *arena, reading r, size_t position, size_t length)
{
	if (r.end >= 0)
		return dotgram_match_success(arena, P->rv.ptr, position, length);

	return dotgram_match_refused(arena, r.starved ? DOTGRAM_STARVED : DOTGRAM_NO_MATCH, position, target_sets, said, r.count, rule);
}

static dotgram_ill_formed illFormed(const dotgram_options *options)
{
	return options == NULL ? DOTGRAM_ILL_FORMED_REFUSE : options->ill_formed;
}

/* The UTF-8 form: the caller's bytes read where they lie, positions in bytes. Replaced, ill-formed text
   is read from a repaired copy in the match's arena, and positions are given back in the caller's bytes.
   Refused, text that is not UTF-8 is answered so at its first ill-formed byte, unless the grammar refuses
   in front of it: a reading that came to the byte stopped there, though it may have come only in a look
   that would have failed, so the text is then read again repaired, and a refusal in front of the byte
   stands. Well-formed text is read once, with no pass over it before. */
static dotgram_match *publication_utf8(const char *bytes, size_t length, const dotgram_options *options)
{
	dotgram_arena   *arena    = dotgram_arena_new();
	dotgram_repaired repaired = { { bytes, length }, NULL, 0 };

	if (arena == NULL)
		return NULL;

	if (illFormed(options) == DOTGRAM_ILL_FORMED_REPLACE && dotgram_utf8_check(bytes, length) < length && !dotgram_utf8_repair(arena, bytes, length, &repaired))
	{
		dotgram_arena_free(arena);
		return NULL;
	}

	reading r     = readOnce(&parser, repaired.text.bytes, repaired.text.length);
	size_t  stops = length;

	if (r.notUtf8 >= 0)
	{
		stops = dotgram_utf8_check(bytes, length);

		if (!dotgram_utf8_repair(arena, bytes, length, &repaired))
		{
			dotgram_arena_free(arena);
			return NULL;
		}

		r = readOnce(&parser, repaired.text.bytes, repaired.text.length);
	}

	/* A place between the halves of a character of four bytes is given where the character begins. */
	const char *read     = repaired.text.bytes;
	size_t      size     = repaired.text.length;
	size_t      position = dotgram_repaired_offset(&repaired, dotgram_utf8_character_start(read, size, (size_t)(r.end >= 0 ? r.end : r.at)));

	if (stops < length && (r.end >= 0 || position >= stops))
		return dotgram_match_not_utf8(arena, stops);

	if (r.end >= 0)
		return answer(&parser, arena, r, 0, position);

	return answer(&parser, arena, r, position, 0);
}

/* The UTF-16 form: the units turned into UTF-8 in the match's arena and read so, positions in units. */
static dotgram_match *publication_utf16(const char16_t *units, size_t length, const dotgram_options *options)
{
	dotgram_arena *arena = dotgram_arena_new();
	dotgram_text   text;
	size_t         bad;

	if (arena == NULL)
		return NULL;

	if (!dotgram_text_from_utf16(arena, units, length, illFormed(options), &text, &bad))
	{
		if (bad == SIZE_MAX)
		{
			dotgram_arena_free(arena);
			return NULL;
		}

		return dotgram_match_not_utf16(arena, bad);
	}

	reading r = readOnce(&parser, text.bytes, text.length);

	if (r.end >= 0)
		return answer(&parser, arena, r, 0, dotgram_utf8_units(text.bytes, (size_t)r.end));

	return answer(&parser, arena, r, dotgram_utf8_units(text.bytes, (size_t)r.at), 0);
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
		printf("\n%sS ", prefix);

		/* The sets of the last reading's refusal; none for input that is not text. */
		if (strncmp(dotgram_match_error(match), "Input is not UTF-", 17) != 0)
			for (size_t j = 0; j < (size_t)P->saidCount; j++)
				if (P->said[j] != RT_NOTHING)
					printf(j == 0 ? "%d" : ",%d", P->said[j]);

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

	int32_t  count;
	uint8_t *at = batch + 4;

	memcpy(&count, batch, 4);

	static const dotgram_options replace = { DOTGRAM_ILL_FORMED_REPLACE };
	static const char *const     marks[] = { "", "R", "U", "W" };

	for (int32_t i = 0; i < count; i++)
	{
		int32_t forms, bytes, units;

		memcpy(&forms, at, 4);
		memcpy(&bytes, at + 4, 4);
		at += 8;

		const char *text = (const char *)at;

		at += bytes > 0 ? bytes : 0;
		memcpy(&units, at, 4);
		at += 4;

		/* The units may stand at any byte: copied where they are aligned for char16_t. */
		char16_t *wide = malloc(sizeof(char16_t) * (size_t)(units > 0 ? units : 1));

		if (wide == NULL)
			return 3;

		memcpy(wide, at, sizeof(char16_t) * (size_t)(units > 0 ? units : 0));
		at += (size_t)(units > 0 ? units : 0) * 2;

		for (int form = 0; form < 4; form++)
		{
			if ((forms & 1 << form) == 0)
				continue;

			const dotgram_options *options = form % 2 == 1 ? &replace : NULL;
			dotgram_match         *match   = form < 2 ? publication_utf8(text, (size_t)bytes, options) : publication_utf16(wide, (size_t)units, options);

			if (match == NULL)
				return 3;

			say(&parser, match, marks[form]);
			dotgram_match_free(match);
			host_end(&parser);
		}

		free(wide);
		printf(".\n");
	}

	free(batch);

	return 0;
}
