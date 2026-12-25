/* The C runtime's own tests: plain C11 and the standard library, built by run.sh beside this file
   with every warning an error and the address and undefined-behaviour sanitizers on.

   What a printed parser answers with is held to the C# parser by the differential over the JSON
   corpus (tools/DotGram.Ir.Prototype, TargetRuntimeTests); here, the runtime on its own. */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "dotgram.h"

static int failures = 0;

#define CHECK(condition, what) \
	do \
	{ \
		if (!(condition)) \
		{ \
			fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, what); \
			failures++; \
		} \
	} \
	while (0)

/* -- The cases both runtimes read --------------------------------------------------------------- */

#define MOST_SETS  16
#define MOST_ITEMS 16

typedef struct refusal_case
{
	int          line;
	dotgram_internal_item items[MOST_SETS][MOST_ITEMS];
	dotgram_internal_set  sets[MOST_SETS];
	int32_t      said[MOST_SETS + 4];
	size_t       saidCount;
	int          setCount;
	char        *rule;
	int          starved;
	char        *words;
	char        *copies[MOST_SETS];
} refusal_case;

/* A copy of a string of its own (strdup is POSIX, not C11). */
static char *duplicate(const char *text)
{
	size_t length = strlen(text) + 1;
	char  *copy   = malloc(length);

	if (copy != NULL)
		memcpy(copy, text, length);

	return copy;
}

/* An item as the cases write it: \0 its own words, \2 a guard, \2\0 a guard with its own. */
static dotgram_internal_item itemOf(char *text)
{
	dotgram_internal_item item = { NULL, 0, 0 };

	if (strncmp(text, "\\2", 2) == 0)
	{
		item.marks |= DOTGRAM_INTERNAL_ITEM_GUARD;
		text += 2;
	}

	if (strncmp(text, "\\0", 2) == 0)
	{
		item.marks |= DOTGRAM_INTERNAL_ITEM_OWN_WORDS;
		text += 2;
	}

	item.text   = text;
	item.length = (uint32_t)strlen(text);

	return item;
}

static void refusalWords(const char *path)
{
	FILE *file = fopen(path, "rb");

	CHECK(file != NULL, "refusal-words.txt is not there");

	if (file == NULL)
		return;

	static char  line[4096];
	refusal_case one;
	int          open   = 0;
	int          number = 0;
	int          cases  = 0;

	for (;;)
	{
		char *read = fgets(line, sizeof line, file);

		number++;

		if (read != NULL)
			line[strcspn(line, "\r\n")] = '\0';

		if (read == NULL || line[0] == '\0')
		{
			if (open)
			{
				dotgram_arena *arena = dotgram_arena_new();
				dotgram_match *match = dotgram_internal_match_refused(
					arena, one.starved ? DOTGRAM_STARVED : DOTGRAM_NO_MATCH, 7, one.sets, one.said, one.saidCount, one.rule);
				const char    *error = dotgram_match_error(match);

				if (error == NULL || one.words == NULL || strcmp(error, one.words) != 0)
				{
					fprintf(stderr, "refusal-words.txt line %d: expected \"%s\", said \"%s\"\n", one.line, one.words, error == NULL ? "(null)" : error);
					failures++;
				}

				CHECK(dotgram_match_error(match) == error, "the sentence is kept once built");
				CHECK(dotgram_match_outcome(match) == (one.starved ? DOTGRAM_STARVED : DOTGRAM_NO_MATCH), "the outcome is the one given");
				CHECK(dotgram_match_value(match) == NULL && dotgram_match_length(match) == 0, "a refusal has no value");

				dotgram_match_free(match);

				for (int i = 0; i < one.setCount; i++)
					free(one.copies[i]);

				free(one.rule);
				free(one.words);

				cases++;
				open = 0;
			}

			if (read == NULL)
				break;

			continue;
		}

		if (line[0] == '#')
			continue;

		if (!open)
		{
			memset(&one, 0, sizeof one);
			one.line = number;
			open     = 1;
		}

		if (strncmp(line, "set\t", 4) == 0)
		{
			/* The set's items, each a string of its own in one copy of the line. */
			char *copy  = duplicate(line + 4);
			int   count = 0;

			for (char *item = copy; item != NULL; count++)
			{
				char *tab = strchr(item, '\t');

				if (tab != NULL)
					*tab = '\0';

				one.items[one.setCount][count] = itemOf(item);
				item = tab == NULL ? NULL : tab + 1;
			}

			one.copies[one.setCount]     = copy;
			one.sets[one.setCount].items = one.items[one.setCount];
			one.sets[one.setCount].count = (uint32_t)count;
			one.said[one.saidCount++]    = one.setCount++;
		}
		else if (strcmp(line, "cut") == 0)
			one.said[one.saidCount++] = DOTGRAM_INTERNAL_CUT_SET;
		else if (strncmp(line, "rule\t", 5) == 0)
			one.rule = duplicate(line + 5);
		else if (strcmp(line, "starved") == 0)
			one.starved = 1;
		else if (strncmp(line, "words\t", 6) == 0)
			one.words = duplicate(line + 6);
		else
		{
			fprintf(stderr, "refusal-words.txt line %d: %s\n", number, line);
			failures++;
		}
	}

	fclose(file);

	CHECK(cases >= 17, "refusal-words.txt holds every case");
}

/* -- The match ---------------------------------------------------------------------------------- */

static void successes(void)
{
	dotgram_arena *arena = dotgram_arena_new();
	int           *value = dotgram_arena_alloc(arena, sizeof(int));

	*value = 42;

	dotgram_match *match = dotgram_internal_match_success(arena, value, 0, 2);

	CHECK(dotgram_match_outcome(match) == DOTGRAM_SUCCESS, "a success says so");
	CHECK(*(int *)dotgram_match_value(match) == 42, "a success holds its value");
	CHECK(dotgram_match_position(match) == 0 && dotgram_match_length(match) == 2, "a success says where and how much");
	CHECK(dotgram_match_error(match) == NULL && dotgram_match_message(match) == NULL, "a success says nothing");

	dotgram_match_free(match);
	dotgram_match_free(NULL);
	dotgram_arena_free(NULL);
}

static void messages(void)
{
	static const dotgram_internal_item items[] = { { "','", 3, 0 }, { "']'", 3, 0 } };
	static const dotgram_internal_set  sets[]  = { { items, 2 } };
	static const int32_t      said[]  = { 0 };

	dotgram_match *match = dotgram_internal_match_refused(dotgram_arena_new(), DOTGRAM_NO_MATCH, 12345, sets, said, 1, "Json");

	CHECK(strcmp(dotgram_match_message(match), "Expected ',' or ']' at 12345.") == 0, "the message says where, before the full stop");
	CHECK(dotgram_match_position(match) == 12345, "a refusal says where");

	dotgram_match_free(match);

	static const dotgram_internal_item own[]     = { { "a name", 6, DOTGRAM_INTERNAL_ITEM_OWN_WORDS } };
	static const dotgram_internal_set  ownSets[] = { { own, 1 } };

	match = dotgram_internal_match_refused(dotgram_arena_new(), DOTGRAM_NO_MATCH, 0, ownSets, said, 1, "Json");

	CHECK(strcmp(dotgram_match_message(match), "a name at 0.") == 0, "own words without a full stop keep all of them");

	dotgram_match_free(match);

	match = dotgram_internal_match_not_utf8(dotgram_arena_new(), 3);

	CHECK(strcmp(dotgram_match_error(match), "Input is not UTF-8.") == 0, "input that is not UTF-8 is said so");
	CHECK(strcmp(dotgram_match_message(match), "Input is not UTF-8 at 3.") == 0, "and where");

	dotgram_match_free(match);
}

/* Past sixteen items each is said once still, in the order first said: the hash table's path. */
static void many(void)
{
	enum { COUNT = 16000 };

	static dotgram_internal_item named[COUNT * 2];
	static dotgram_internal_item guards[COUNT * 2];
	static char         texts[COUNT][16];

	for (int i = 0; i < COUNT; i++)
	{
		int length = snprintf(texts[i], sizeof texts[i], "k%d", i);

		/* Each twice: k0 k0 k1 k1 ..., so every second is a repeat. */
		for (int twice = 0; twice < 2; twice++)
		{
			named[i * 2 + twice]  = (dotgram_internal_item){ texts[i], (uint32_t)length, 0 };
			guards[i * 2 + twice] = (dotgram_internal_item){ texts[i], (uint32_t)length, DOTGRAM_INTERNAL_ITEM_GUARD };
		}
	}

	static const int32_t said[] = { 0 };

	for (int kind = 0; kind < 2; kind++)
	{
		dotgram_internal_set    set   = { kind == 0 ? named : guards, COUNT * 2 };
		dotgram_match *match = dotgram_internal_match_refused(dotgram_arena_new(), DOTGRAM_NO_MATCH, 0, &set, said, 1, "R");
		const char    *error = dotgram_match_error(match);

		/* The sentence, written out the long way. */
		size_t  room     = (size_t)COUNT * 16 + 64;
		char   *expected = malloc(room);
		size_t  at       = (size_t)snprintf(expected, room, "%s", kind == 0 ? "Expected " : "");

		for (int i = 0; i < COUNT; i++)
			at += (size_t)snprintf(expected + at, room - at, "%s%s",
				i == 0 ? "" : kind == 1 || i < COUNT - 1 ? (kind == 1 ? " or " : ", ") : " or ", texts[i]);

		snprintf(expected + at, room - at, "%s", kind == 0 ? "." : " said no.");

		CHECK(error != NULL && strcmp(error, expected) == 0, kind == 0 ? "16,000 things, each once, in order" : "16,000 guards, each once, in order");

		free(expected);
		dotgram_match_free(match);
	}
}

/* -- The arena and lists ------------------------------------------------------------------------ */

static void arenas(void)
{
	dotgram_arena *arena = dotgram_arena_new();
	dotgram_list   list  = { NULL, 0, 0 };
	static int     items[100000];

	for (int i = 0; i < 100000; i++)
	{
		items[i] = i;
		CHECK(dotgram_list_add(arena, &list, &items[i]), "a list grows");
	}

	int same = list.count == 100000;

	for (size_t i = 0; i < list.count; i++)
		same &= *(int *)list.items[i] == (int)i;

	CHECK(same, "a list holds what was added, in order");

	/* Alignment for any object, and a block bigger than the usual one. */
	for (size_t size = 1; size < 200000; size = size * 3 + 1)
	{
		void *at = dotgram_arena_alloc(arena, size);

		CHECK(at != NULL && (uintptr_t)at % sizeof(max_align_t) == 0, "the arena aligns for any object");
		memset(at, 0xAB, size);
	}

	CHECK(dotgram_arena_alloc(arena, SIZE_MAX) == NULL, "a size no block can hold is refused, not wrapped");

	dotgram_arena_free(arena);
}

/* -- The input ---------------------------------------------------------------------------------- */

/* Bytes in a block of exactly their length, so that the address sanitizer sees any read past it. */
static char *exactly(const char *bytes, size_t length)
{
	char *copy = malloc(length == 0 ? 1 : length);

	if (copy != NULL && length > 0)
		memcpy(copy, bytes, length);

	return copy;
}

static int unitsAre(const dotgram_text *text, const char16_t *units, size_t length)
{
	return text->length == length && (length == 0 || memcmp(text->units, units, length * sizeof(char16_t)) == 0);
}

/* Every well-formed form at the edges of its length, and every ill-formed form of RFC 3629, with the units
   each is turned into: an ill-formed part, the maximal subpart of Unicode's chapter 3, one U+FFFD. */
static const struct
{
	const char *bytes;
	size_t      length;
	char16_t    units[4];
	size_t      count;
	size_t      illFormed; /* the first ill-formed byte, or the length */
} forms[] =
{
	{ "\x00",             1, { 0x0000 }, 1, 1 },
	{ "A",                1, { 0x0041 }, 1, 1 },
	{ "\x7F",             1, { 0x007F }, 1, 1 },
	{ "\xC2\x80",         2, { 0x0080 }, 1, 2 },
	{ "\xC3\xA9",         2, { 0x00E9 }, 1, 2 },
	{ "\xDF\xBF",         2, { 0x07FF }, 1, 2 },
	{ "\xE0\xA0\x80",     3, { 0x0800 }, 1, 3 },
	{ "\xE2\x82\xAC",     3, { 0x20AC }, 1, 3 },
	{ "\xED\x9F\xBF",     3, { 0xD7FF }, 1, 3 },
	{ "\xEE\x80\x80",     3, { 0xE000 }, 1, 3 },
	{ "\xEF\xBF\xBD",     3, { 0xFFFD }, 1, 3 },
	{ "\xEF\xBF\xBF",     3, { 0xFFFF }, 1, 3 },
	{ "\xEF\xBB\xBF",     3, { 0xFEFF }, 1, 3 },                         /* a byte order mark is a character */
	{ "\xF0\x90\x80\x80", 4, { 0xD800, 0xDC00 }, 2, 4 },                 /* U+10000 */
	{ "\xF0\x9F\x98\x80", 4, { 0xD83D, 0xDE00 }, 2, 4 },                 /* U+1F600 */
	{ "\xF4\x8F\xBF\xBF", 4, { 0xDBFF, 0xDFFF }, 2, 4 },                 /* U+10FFFF */
	{ "\x80",             1, { 0xFFFD }, 1, 0 },                         /* a trailing byte alone */
	{ "\xBF",             1, { 0xFFFD }, 1, 0 },
	{ "\xC0\x80",         2, { 0xFFFD, 0xFFFD }, 2, 0 },                 /* overlong NUL: C0 begins nothing */
	{ "\xC1\xBF",         2, { 0xFFFD, 0xFFFD }, 2, 0 },
	{ "\xE0\x80\x80",     3, { 0xFFFD, 0xFFFD, 0xFFFD }, 3, 0 },         /* overlong in three bytes: E0 wants A0 to BF */
	{ "\xE0\x9F\xBF",     3, { 0xFFFD, 0xFFFD, 0xFFFD }, 3, 0 },
	{ "\xF0\x80\x80\x80", 4, { 0xFFFD, 0xFFFD, 0xFFFD, 0xFFFD }, 4, 0 }, /* overlong in four bytes */
	{ "\xF0\x8F\xBF\xBF", 4, { 0xFFFD, 0xFFFD, 0xFFFD, 0xFFFD }, 4, 0 },
	{ "\xED\xA0\x80",     3, { 0xFFFD, 0xFFFD, 0xFFFD }, 3, 0 },         /* a surrogate, U+D800 */
	{ "\xED\xBF\xBF",     3, { 0xFFFD, 0xFFFD, 0xFFFD }, 3, 0 },         /* U+DFFF */
	{ "\xF4\x90\x80\x80", 4, { 0xFFFD, 0xFFFD, 0xFFFD, 0xFFFD }, 4, 0 }, /* past U+10FFFF */
	{ "\xF5\x80\x80\x80", 4, { 0xFFFD, 0xFFFD, 0xFFFD, 0xFFFD }, 4, 0 },
	{ "\xF8\x88\x80\x80", 4, { 0xFFFD, 0xFFFD, 0xFFFD, 0xFFFD }, 4, 0 }, /* five bytes */
	{ "\xFE",             1, { 0xFFFD }, 1, 0 },
	{ "\xFF",             1, { 0xFFFD }, 1, 0 },
	{ "\xC3",             1, { 0xFFFD }, 1, 0 },                         /* cut short by the end: one part */
	{ "\xE2\x82",         2, { 0xFFFD }, 1, 0 },
	{ "\xF0\x9F\x98",     3, { 0xFFFD }, 1, 0 },
	{ "\xC3\x41",         2, { 0xFFFD, 0x0041 }, 2, 0 },                 /* cut short by another character */
	{ "\xE2\x82\x41",     3, { 0xFFFD, 0x0041 }, 2, 0 },
	{ "\xF0\x9F\x98\x41", 4, { 0xFFFD, 0x0041 }, 2, 0 },
	{ "\xE2\xC3\xA9",     3, { 0xFFFD, 0x00E9 }, 2, 0 },
};

/* UTF-8 turned into UTF-16: each form alone, after a character of two bytes, and after a run of ASCII
   long enough for the fast path, which must stop where the form begins. */
static void conversions(void)
{
	static const char run[] = "0123456789abcdefghijklmnopqrstu"; /* 31 bytes: a run of 16, and what is left */

	for (size_t i = 0; i < sizeof forms / sizeof forms[0]; i++)
	{
		for (size_t before = 0; before < 3; before++)
		{
			char     prefixed[64];
			char16_t units[40];
			size_t   lead   = before == 0 ? 0 : before == 1 ? 2 : sizeof run - 1;
			size_t   lead16 = before == 0 ? 0 : before == 1 ? 1 : sizeof run - 1;

			if (before == 1)
			{
				memcpy(prefixed, "\xC3\xA9", 2);
				units[0] = 0xE9;
			}
			else
				for (size_t j = 0; j < lead; j++)
				{
					prefixed[j] = run[j];
					units[j]    = (char16_t)run[j];
				}

			memcpy(prefixed + lead, forms[i].bytes, forms[i].length);
			memcpy(units + lead16, forms[i].units, forms[i].count * sizeof(char16_t));

			size_t length = lead + forms[i].length;
			char  *text   = exactly(prefixed, length);

			dotgram_arena            *arena = dotgram_arena_new();
			dotgram_internal_replaced replaced;

			CHECK(dotgram_internal_convert_utf8_to_utf16(arena, text, length, &replaced), "UTF-8 is turned into UTF-16");
			CHECK(unitsAre(&replaced.text, units, lead16 + forms[i].count), "as its units, each ill-formed part one U+FFFD");
			CHECK(replaced.source == length, "the bytes they were made from are counted");

			if (forms[i].illFormed == 0)
			{
				CHECK(replaced.ill_formed == lead && replaced.ill_formed_unit == lead16, "the first ill-formed byte is found, and its U+FFFD");
				CHECK(replaced.count >= 1 && replaced.offsets[replaced.count * 2 - 1] <= length, "each replacement is noted");
			}
			else
				CHECK(replaced.ill_formed == length && replaced.count == 0, "well-formed text is well-formed");

			CHECK(dotgram_internal_replaced_source_offset(&replaced, 0) == 0, "the start is the start");
			CHECK(dotgram_internal_replaced_source_offset(&replaced, lead16) == lead, "the form begins where its bytes do");
			CHECK(dotgram_internal_replaced_source_offset(&replaced, replaced.text.length) == length, "the end is the end");

			dotgram_arena_free(arena);
			free(text);
		}
	}

	/* The empty input, and a length no copy can be made for, which is no memory. */
	dotgram_arena            *arena = dotgram_arena_new();
	dotgram_internal_replaced replaced;

	CHECK(dotgram_internal_convert_utf8_to_utf16(arena, "", 0, &replaced) && replaced.text.length == 0 && replaced.ill_formed == 0, "the empty input is well-formed");
	CHECK(dotgram_internal_replaced_source_offset(&replaced, 0) == 0, "and its end is 0");
	CHECK(!dotgram_internal_convert_utf8_to_utf16(arena, "", SIZE_MAX, &replaced), "no memory is 0");

	/* A NUL is a character like any other: the length is given, not found. */
	CHECK(dotgram_internal_convert_utf8_to_utf16(arena, "a\0b", 3, &replaced) && replaced.text.length == 3 && replaced.text.units[1] == 0, "NUL is read");

	dotgram_arena_free(arena);
}

/* Positions in the units given back in the bytes: a character at a time, between the halves of a pair,
   after each replacement, and at once where every byte made one unit. */
static void positions(void)
{
	static const struct
	{
		const char *bytes;
		size_t      length;
		size_t      offsets[12]; /* of every position in the units, the end included */
		size_t      units;
	} cases[] =
	{
		{ "a\xC3\xA9\xE2\x82\xAC\xF0\x9F\x98\x80", 10, { 0, 1, 3, 6, 6, 10 }, 5 },  /* a, é, €, 😀: between its halves is where it begins */
		{ "a\xFF\xC3\xA9\xC0\xC1z",                7, { 0, 1, 2, 4, 5, 6, 7 }, 6 },  /* a, a bad byte, é, two bad bytes, z */
		{ "\xF0\x9F\x98\x80\xE2\x82x\xF0\x9F\x98", 10, { 0, 0, 4, 6, 7, 10 }, 5 },  /* 😀, a part of two bytes, x, one of three */
		{ "a\xFF" "b",                             3, { 0, 1, 2, 3 }, 3 },           /* a byte replaced by a unit: the places are the same */
		{ "abc",                                   3, { 0, 1, 2, 3 }, 3 },
	};

	for (size_t i = 0; i < sizeof cases / sizeof cases[0]; i++)
	{
		dotgram_arena            *arena = dotgram_arena_new();
		dotgram_internal_replaced replaced;
		char                     *text  = exactly(cases[i].bytes, cases[i].length);

		CHECK(dotgram_internal_convert_utf8_to_utf16(arena, text, cases[i].length, &replaced) && replaced.text.length == cases[i].units, "the text is turned");

		for (size_t position = 0; position <= cases[i].units; position++)
			CHECK(dotgram_internal_replaced_source_offset(&replaced, position) == cases[i].offsets[position], "a position is given back in bytes");

		free(text);
		dotgram_arena_free(arena);
	}

	/* A long text: ASCII runs the fast path takes, a pair, a replacement, and every position after them. */
	char   longer[200];
	size_t length = 0;

	for (int round = 0; round < 3; round++)
	{
		memcpy(longer + length, "the quick brown fox jumps", 25);
		length += 25;
		memcpy(longer + length, "\xF0\x9F\x98\x80\xFF\xD0\xB6", 7);
		length += 7;
	}

	dotgram_arena            *arena = dotgram_arena_new();
	dotgram_internal_replaced replaced;
	char                     *text  = exactly(longer, length);

	CHECK(dotgram_internal_convert_utf8_to_utf16(arena, text, length, &replaced) && replaced.text.length == 3 * 29, "a long text is turned");
	CHECK(replaced.ill_formed == 29 && replaced.ill_formed_unit == 27 && replaced.count == 3, "its first bad byte found, and three replacements");

	for (size_t round = 0; round < 3; round++)
	{
		size_t units = round * 29;
		size_t bytes = round * 32;

		CHECK(dotgram_internal_replaced_source_offset(&replaced, units + 10) == bytes + 10, "inside a run of ASCII");
		CHECK(dotgram_internal_replaced_source_offset(&replaced, units + 26) == bytes + 25, "between the halves of the pair, where it begins");
		CHECK(dotgram_internal_replaced_source_offset(&replaced, units + 27) == bytes + 29, "at the replacement");
		CHECK(dotgram_internal_replaced_source_offset(&replaced, units + 28) == bytes + 30, "after it");
	}

	free(text);
	dotgram_arena_free(arena);
}

static void utf16(void)
{
	dotgram_arena *arena = dotgram_arena_new();
	size_t         size  = 99;

	/* "a", "é" (2 bytes), "€" (3), "😀" (4: a surrogate pair). */
	static const char16_t good[]      = { 'a', 0xE9, 0x20AC, 0xD83D, 0xDE00 };
	static const char     goodBytes[] = "a\xC3\xA9\xE2\x82\xAC\xF0\x9F\x98\x80";

	const char *bytes = dotgram_text_from_utf16(arena, good, 5, &size);

	CHECK(bytes != NULL && size == 10 && memcmp(bytes, goodBytes, 11) == 0, "a value's text is copied as UTF-8, with a NUL after it");
	CHECK(dotgram_internal_utf16_validate(good, 5) == 5, "well-formed UTF-16 is well-formed");

	bytes = dotgram_text_from_utf16(arena, good, 0, &size);

	CHECK(bytes != NULL && size == 0 && bytes[0] == '\0', "the empty text too");

	/* Lone surrogates: found at the first; replaced, each one U+FFFD, a unit for a unit. */
	static const struct
	{
		char16_t units[4];
		size_t   length;
		size_t   lone;
		char16_t replaced[4];
		size_t   bytes;
	} lone[] =
	{
		{ { 'a', 0xD800 },                 2, 1, { 'a', 0xFFFD },                 4 }, /* a high half at the end */
		{ { 0xDC00, 'a' },                 2, 0, { 0xFFFD, 'a' },                 4 }, /* a low half first */
		{ { 0xD83D, 'x', 0xDE00 },         3, 0, { 0xFFFD, 'x', 0xFFFD },         7 }, /* halves apart */
		{ { 0xDE00, 0xD83D },              2, 0, { 0xFFFD, 0xFFFD },              6 }, /* in the wrong order */
		{ { 'a', 0xD83D, 0xDE00, 0xDFFF }, 4, 3, { 'a', 0xD83D, 0xDE00, 0xFFFD }, 8 },
	};

	for (size_t i = 0; i < sizeof lone / sizeof lone[0]; i++)
	{
		const char16_t *copy = dotgram_internal_utf16_to_well_formed(arena, lone[i].units, lone[i].length);

		CHECK(dotgram_internal_utf16_validate(lone[i].units, lone[i].length) == lone[i].lone, "a lone surrogate is found at the first");
		CHECK(copy != NULL && memcmp(copy, lone[i].replaced, lone[i].length * sizeof(char16_t)) == 0, "the copy holds U+FFFD for each");

		bytes = dotgram_text_from_utf16(arena, lone[i].units, lone[i].length, &size);

		CHECK(bytes != NULL && size == lone[i].bytes, "a value's text holds U+FFFD for each, three bytes");
	}

	/* A length no copy can be made for is no memory. */
	CHECK(dotgram_text_from_utf16(arena, good, SIZE_MAX, &size) == NULL, "no memory is NULL");
	CHECK(dotgram_internal_utf16_to_well_formed(arena, good, SIZE_MAX) == NULL, "for the copy too");

	/* A NUL is a character like any other. */
	static const char16_t nul[] = { 'a', 0, 'b' };

	bytes = dotgram_text_from_utf16(arena, nul, 3, &size);

	CHECK(bytes != NULL && size == 3 && bytes[1] == 0 && bytes[2] == 'b', "NUL is copied too");

	dotgram_arena_free(arena);

	dotgram_match *match = dotgram_internal_match_not_utf16(dotgram_arena_new(), 4);

	CHECK(strcmp(dotgram_match_error(match), "Input is not UTF-16.") == 0, "input that is not UTF-16 is said so");
	CHECK(strcmp(dotgram_match_message(match), "Input is not UTF-16 at 4.") == 0, "and where");

	dotgram_match_free(match);
}

int main(int argc, char **argv)
{
	if (argc != 2)
	{
		fprintf(stderr, "usage: runtime_test <refusal-words.txt>\n");
		return 2;
	}

	refusalWords(argv[1]);
	successes();
	messages();
	many();
	arenas();
	conversions();
	positions();
	utf16();

	if (failures > 0)
	{
		fprintf(stderr, "%d failed\n", failures);
		return 1;
	}

	printf("the C runtime: every check passed\n");

	return 0;
}
