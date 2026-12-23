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
	dotgram_item items[MOST_SETS][MOST_ITEMS];
	dotgram_set  sets[MOST_SETS];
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
static dotgram_item itemOf(char *text)
{
	dotgram_item item = { NULL, 0, 0 };

	if (strncmp(text, "\\2", 2) == 0)
	{
		item.marks |= DOTGRAM_ITEM_GUARD;
		text += 2;
	}

	if (strncmp(text, "\\0", 2) == 0)
	{
		item.marks |= DOTGRAM_ITEM_OWN_WORDS;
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
				dotgram_match *match = dotgram_match_refused(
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
			one.said[one.saidCount++] = DOTGRAM_CUT_SET;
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

	dotgram_match *match = dotgram_match_success(arena, value, 0, 2);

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
	static const dotgram_item items[] = { { "','", 3, 0 }, { "']'", 3, 0 } };
	static const dotgram_set  sets[]  = { { items, 2 } };
	static const int32_t      said[]  = { 0 };

	dotgram_match *match = dotgram_match_refused(dotgram_arena_new(), DOTGRAM_NO_MATCH, 12345, sets, said, 1, "Json");

	CHECK(strcmp(dotgram_match_message(match), "Expected ',' or ']' at 12345.") == 0, "the message says where, before the full stop");
	CHECK(dotgram_match_position(match) == 12345, "a refusal says where");

	dotgram_match_free(match);

	static const dotgram_item own[]     = { { "a name", 6, DOTGRAM_ITEM_OWN_WORDS } };
	static const dotgram_set  ownSets[] = { { own, 1 } };

	match = dotgram_match_refused(dotgram_arena_new(), DOTGRAM_NO_MATCH, 0, ownSets, said, 1, "Json");

	CHECK(strcmp(dotgram_match_message(match), "a name at 0.") == 0, "own words without a full stop keep all of them");

	dotgram_match_free(match);

	match = dotgram_match_not_utf8(dotgram_arena_new(), 3);

	CHECK(strcmp(dotgram_match_error(match), "Input is not UTF-8.") == 0, "input that is not UTF-8 is said so");
	CHECK(strcmp(dotgram_match_message(match), "Input is not UTF-8 at 3.") == 0, "and where");

	dotgram_match_free(match);
}

/* Past sixteen items each is said once still, in the order first said: the hash table's path. */
static void many(void)
{
	enum { COUNT = 16000 };

	static dotgram_item named[COUNT * 2];
	static dotgram_item guards[COUNT * 2];
	static char         texts[COUNT][16];

	for (int i = 0; i < COUNT; i++)
	{
		int length = snprintf(texts[i], sizeof texts[i], "k%d", i);

		/* Each twice: k0 k0 k1 k1 ..., so every second is a repeat. */
		for (int twice = 0; twice < 2; twice++)
		{
			named[i * 2 + twice]  = (dotgram_item){ texts[i], (uint32_t)length, 0 };
			guards[i * 2 + twice] = (dotgram_item){ texts[i], (uint32_t)length, DOTGRAM_ITEM_GUARD };
		}
	}

	static const int32_t said[] = { 0 };

	for (int kind = 0; kind < 2; kind++)
	{
		dotgram_set    set   = { kind == 0 ? named : guards, COUNT * 2 };
		dotgram_match *match = dotgram_match_refused(dotgram_arena_new(), DOTGRAM_NO_MATCH, 0, &set, said, 1, "R");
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

static int unitsAre(const dotgram_text *text, const char16_t *units, size_t length)
{
	return text->length == length && memcmp(text->units, units, length * sizeof(char16_t)) == 0;
}

static void utf8(void)
{
	dotgram_arena *arena = dotgram_arena_new();
	dotgram_text   text;
	size_t         bad;

	/* "a", "é" (2 bytes), "€" (3), "😀" (4: a surrogate pair). */
	static const char     good[]      = "a\xC3\xA9\xE2\x82\xAC\xF0\x9F\x98\x80";
	static const char16_t goodUnits[] = { 'a', 0xE9, 0x20AC, 0xD83D, 0xDE00 };

	CHECK(dotgram_text_from_utf8(arena, good, sizeof good - 1, &text, &bad), "well-formed UTF-8 is read");
	CHECK(unitsAre(&text, goodUnits, 5), "as its UTF-16 units");

	static const size_t offsets[] = { 0, 1, 3, 6, 6, 10 };

	for (size_t position = 0; position <= 5; position++)
		CHECK(dotgram_utf8_offset(&text, position) == offsets[position], "a unit's position is given back in bytes");

	CHECK(dotgram_text_from_utf8(arena, "", 0, &text, &bad) && text.length == 0, "the empty input is well-formed");

	/* Each ill-formed input, and the byte where it stops being UTF-8. */
	static const struct
	{
		const char *bytes;
		size_t      length;
		size_t      bad;
	} ill[] =
	{
		{ "ab\x80",             3, 2 }, /* a trailing byte alone */
		{ "a\xC0\xAF",          3, 1 }, /* an overlong '/' */
		{ "\xE0\x80\xAF",       3, 0 }, /* overlong in three bytes */
		{ "x\xED\xA0\x80",      4, 1 }, /* a surrogate, U+D800 */
		{ "\xF4\x90\x80\x80",   4, 0 }, /* past U+10FFFF */
		{ "ok\xE2\x82",         4, 2 }, /* cut short */
		{ "\xF8\x88\x80\x80\x80", 5, 0 }, /* five bytes */
		{ "\xFF",               1, 0 },
	};

	for (size_t i = 0; i < sizeof ill / sizeof ill[0]; i++)
	{
		size_t at = 99;

		CHECK(!dotgram_text_from_utf8(arena, ill[i].bytes, ill[i].length, &text, &at), "ill-formed UTF-8 is refused");
		CHECK(at == ill[i].bad, "where it stops being UTF-8");
	}

	/* A length no copy can be made for is no memory, never an offset. */
	CHECK(!dotgram_text_from_utf8(arena, "", SIZE_MAX, &text, &bad) && bad == SIZE_MAX, "no memory is SIZE_MAX");

	/* A NUL is a character like any other: the length is given, not found. */
	CHECK(dotgram_text_from_utf8(arena, "a\0b", 3, &text, &bad) && text.length == 3 && text.units[1] == 0, "NUL is read");

	dotgram_arena_free(arena);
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
	utf8();

	if (failures > 0)
	{
		fprintf(stderr, "%d failed\n", failures);
		return 1;
	}

	printf("the C runtime: every check passed\n");

	return 0;
}
