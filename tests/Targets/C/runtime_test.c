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

/* Bytes in a block of exactly their length, so that the address sanitizer sees any read past it. */
static char *exactly(const char *bytes, size_t length)
{
	char *copy = malloc(length == 0 ? 1 : length);

	if (copy != NULL && length > 0)
		memcpy(copy, bytes, length);

	return copy;
}

/* Every well-formed form at the edges of its length, and every ill-formed form of RFC 3629. */
static const struct
{
	const char *bytes;
	size_t      length;
	uint32_t    width; /* 0: ill-formed at the first byte */
	uint32_t    unit;
} forms[] =
{
	{ "\x00",             1, 1, 0x0000 },
	{ "A",                1, 1, 0x0041 },
	{ "\x7F",             1, 1, 0x007F },
	{ "\xC2\x80",         2, 2, 0x0080 },
	{ "\xC3\xA9",         2, 2, 0x00E9 },
	{ "\xDF\xBF",         2, 2, 0x07FF },
	{ "\xE0\xA0\x80",     3, 3, 0x0800 },
	{ "\xE2\x82\xAC",     3, 3, 0x20AC },
	{ "\xED\x9F\xBF",     3, 3, 0xD7FF },
	{ "\xEE\x80\x80",     3, 3, 0xE000 },
	{ "\xEF\xBF\xBD",     3, 3, 0xFFFD },
	{ "\xEF\xBF\xBF",     3, 3, 0xFFFF },
	{ "\xF0\x90\x80\x80", 4, 2, 0xD800 }, /* U+10000: its high half first */
	{ "\xF0\x9F\x98\x80", 4, 2, 0xD83D }, /* U+1F600 */
	{ "\xF4\x8F\xBF\xBF", 4, 2, 0xDBFF }, /* U+10FFFF */
	{ "\x80",             1, 0, 0 },      /* a trailing byte alone */
	{ "\xBF",             1, 0, 0 },
	{ "\xC0\x80",         2, 0, 0 },      /* overlong NUL */
	{ "\xC1\xBF",         2, 0, 0 },      /* overlong U+007F */
	{ "\xE0\x80\x80",     3, 0, 0 },      /* overlong in three bytes */
	{ "\xE0\x9F\xBF",     3, 0, 0 },
	{ "\xF0\x80\x80\x80", 4, 0, 0 },      /* overlong in four bytes */
	{ "\xF0\x8F\xBF\xBF", 4, 0, 0 },
	{ "\xED\xA0\x80",     3, 0, 0 },      /* a surrogate, U+D800 */
	{ "\xED\xBF\xBF",     3, 0, 0 },      /* U+DFFF */
	{ "\xF4\x90\x80\x80", 4, 0, 0 },      /* past U+10FFFF */
	{ "\xF5\x80\x80\x80", 4, 0, 0 },
	{ "\xF8\x88\x80\x80", 4, 0, 0 },      /* five bytes */
	{ "\xFE",             1, 0, 0 },
	{ "\xFF",             1, 0, 0 },
	{ "\xC3",             1, 0, 0 },      /* cut short by the end */
	{ "\xE2\x82",         2, 0, 0 },
	{ "\xF0\x9F\x98",     3, 0, 0 },
	{ "\xC3\x41",         2, 0, 0 },      /* cut short by another character */
	{ "\xE2\x82\x41",     3, 0, 0 },
	{ "\xF0\x9F\x98\x41", 4, 0, 0 },
	{ "\xE2\xC3\xA9",     3, 0, 0 },
};

static void decoding(void)
{
	for (size_t i = 0; i < sizeof forms / sizeof forms[0]; i++)
	{
		char    *text  = exactly(forms[i].bytes, forms[i].length);
		uint32_t unit  = 0xFFFFFFFF;
		uint32_t width = dotgram_utf8_step(text, forms[i].length, 0, &unit);

		CHECK(width == forms[i].width, "the decode step says how wide a character is, or that it is ill-formed");
		CHECK(width == 0 || unit == forms[i].unit, "and its unit");

		/* A character of four bytes: its low half between the halves, which is no place of its own anywhere else. */
		if (forms[i].length == 4 && width == 2)
		{
			const unsigned char *in  = (const unsigned char *)forms[i].bytes;
			uint32_t             low = 0;

			CHECK(dotgram_utf8_step(text, 4, 2, &low) == 2 && low == (0xDC00 | (uint32_t)(in[2] & 0x0F) << 6 | (uint32_t)(in[3] & 0x3F)), "between its halves the step gives the low half");
			CHECK(dotgram_utf8_between_halves(text, 4, 2) && !dotgram_utf8_between_halves(text, 4, 1) && !dotgram_utf8_between_halves(text, 4, 3), "the place between is two bytes in");
			CHECK(dotgram_utf8_step(text, 4, 1, &low) == 0 && dotgram_utf8_step(text, 4, 3, &low) == 0, "the other bytes inside are no element");
			CHECK(dotgram_utf8_character_start(text, 4, 2) == 0 && dotgram_utf8_character_start(text, 4, 4) == 4, "outward, the place between is where the character begins");
			CHECK(dotgram_utf8_units(text, 2) == 1 && dotgram_utf8_units(text, 4) == 2, "the bytes up to it hold one unit, the whole two");
		}
		else if (forms[i].length == 4)
			CHECK(!dotgram_utf8_between_halves(text, 4, 2), "nothing is between the halves of an ill-formed character");

		CHECK(dotgram_utf8_check(text, forms[i].length) == (forms[i].width == 0 ? 0 : forms[i].length), "the check stops where the step does");
		CHECK(dotgram_utf8_ascii(text, forms[i].length, 0) == (forms[i].width == 1 ? (int32_t)forms[i].unit : -1), "the ASCII test takes a byte that is a character");

		/* The same after well-formed text: the check says where it stops. */
		char  prefixed[16] = "a\xC3\xA9";
		size_t length      = 3 + forms[i].length;

		memcpy(prefixed + 3, forms[i].bytes, forms[i].length);

		char *after = exactly(prefixed, length);

		CHECK(dotgram_utf8_check(after, length) == (forms[i].width == 0 ? 3 : length), "the check says where well-formed text stops being so");
		CHECK(dotgram_utf8_step(after, length, 3, &unit) == forms[i].width, "the step reads at an offset");

		free(after);
		free(text);
	}

	CHECK(dotgram_utf8_check("", 0) == 0, "the empty text is well-formed");
	CHECK(dotgram_utf8_check("a\0b", 3) == 3, "a NUL is a character like any other");
}

/* Characters of four bytes in literals: a pair whose high halves agree parts between them, and a half
   without its pair (in generalized UTF-8) is read by the decode step. */
static void halves(void)
{
	static const char grin[]   = "\xF0\x9F\x98\x80"; /* U+1F600, high half D83D */
	static const char beam[]   = "\xF0\x9F\x98\x81"; /* U+1F601: the same high half */
	static const char alchemy[] = "\xF0\x9F\x9C\x80"; /* U+1F700: D83D too, the third bytes differ in bits that are the low half's */
	static const char face[]   = "\xF0\x9F\xA4\x80"; /* U+1F900: D83E */
	static const char high[]   = "\xED\xA0\xBD";     /* the lone half D83D */
	static const char low[]    = "\xED\xB8\x80";     /* the lone half DE00 */
	static const char aHigh[]  = "a\xED\xA0\xBD";
	size_t            taken    = 99;

	char *text = exactly(beam, 4);

	CHECK(dotgram_utf8_agree(text, 4, 0, grin, 4) == 2, "two emoji with one high half agree up to the place between");
	CHECK(dotgram_utf8_agree_folded(text, 4, 0, grin, grin, grin, 2, &taken) == 1 && taken == 2, "a unit of the literal, two bytes of the text");
	CHECK(dotgram_utf8_agree_folded(text, 4, 0, high, high, high, 1, &taken) == 1 && taken == 2, "a lone high half takes the first half");
	CHECK(dotgram_utf8_agree_folded(text, 4, 2, low, low, low, 1, &taken) == 0, "its low half is DE01, not DE00");
	free(text);

	text = exactly(alchemy, 4);
	CHECK(dotgram_utf8_agree(text, 4, 0, grin, 4) == 2, "the high half is the lead, the second byte and two bits of the third");
	free(text);

	text = exactly(face, 4);
	CHECK(dotgram_utf8_agree(text, 4, 0, grin, 4) == 0, "a different high half parts at the character's start");
	CHECK(dotgram_utf8_agree_folded(text, 4, 0, grin, grin, grin, 2, &taken) == 0 && taken == 0, "and agrees in no unit");
	free(text);

	text = exactly("a\xF0\x9F\x98\x80" "b", 6);
	CHECK(dotgram_utf8_agree_folded(text, 6, 0, aHigh, aHigh, aHigh, 2, &taken) == 2 && taken == 3, "a literal that ends in a high half stands between the halves");
	CHECK(dotgram_utf8_agree_folded(text, 6, 3, low, low, low, 1, &taken) == 1 && taken == 2, "the low half read alone, from between");
	CHECK(dotgram_utf8_agree_folded(text, 6, 0, low, low, low, 1, &taken) == 0, "a low half is never where a character begins");
	CHECK(dotgram_utf8_units(text, 3) == 2 && dotgram_utf8_units(text + 3, 3) == 1, "a slice from between counts its bytes' units; the half it begins with is said apart");
	free(text);

	/* A bound text compared unit to unit where it begins or ends between halves. */
	text = exactly("\xF0\x9F\x98\x80\xF0\x9F\x98\x81", 8);
	CHECK(!dotgram_utf8_same(text, 8, 2, 6, 2), "the low halves DE00 and DE01 differ");
	CHECK(dotgram_utf8_same(text, 8, 0, 4, 2), "the high halves are both D83D, though the bytes differ");
	CHECK(!dotgram_utf8_same(text, 8, 0, 4, 4), "the whole characters differ");
	free(text);

	text = exactly("\xF0\x9F\x98\x80" "x" "\xF0\x9F\x9C\x80", 9);
	CHECK(dotgram_utf8_same(text, 9, 0, 5, 2), "D83D and D83D, the third bytes apart in the low half's bits");
	free(text);
}

/* How far a literal agrees: to the start of the character where it parts from the text, never into it. */
static void literals(void)
{
	static const char key[]   = "\xD0\xBA\xD0\xBB\xD1\x8E\xD1\x87"; /* ключ */
	static const char sh[]    = "\xD0\xBA\xD0\xBB\xD1\x8E\xD1\x88"; /* клюш: the last letters share their first byte */
	static const char k[]     = "\xD0\xBA\xD0\xBB\xD1\x8E\xD0\xBA"; /* клюк: they share none */
	static const char euro[]  = "\xE2\x82\xAC";                     /* € */
	static const char kip[]   = "\xE2\x82\xAD";                     /* ₭: two bytes of three shared */
	static const char short_[] = "\xD0\xBA\xD0\xBB\xD1\x8E\xD1";    /* клю and a cut letter */

	char *text = exactly(sh, 8);

	CHECK(!dotgram_utf8_starts(text, 8, 0, key, 8), "клюш does not begin with ключ");
	CHECK(dotgram_utf8_agree(text, 8, 0, key, 8) == 6, "they agree up to the letter where they part");
	free(text);

	text = exactly(k, 8);
	CHECK(dotgram_utf8_agree(text, 8, 0, key, 8) == 6, "the same where the letters share no byte");
	free(text);

	text = exactly(key, 8);
	CHECK(dotgram_utf8_starts(text, 8, 0, key, 8) && dotgram_utf8_agree(text, 8, 0, key, 8) == 8, "a match agrees in full");
	CHECK(dotgram_utf8_starts(text, 8, 8, "", 0) && !dotgram_utf8_starts(text, 8, 8, "a", 1), "at the end only the empty literal begins");
	CHECK(dotgram_utf8_agree(text, 8, 8, key, 8) == 0, "and nothing agrees");
	free(text);

	text = exactly(kip, 3);
	CHECK(dotgram_utf8_agree(text, 3, 0, euro, 3) == 0, "₭ and € part in their first character");
	free(text);

	text = exactly(short_, 7);
	CHECK(dotgram_utf8_agree(text, 7, 0, key, 8) == 6, "a text that ends inside a letter agrees up to that letter");
	CHECK(!dotgram_utf8_starts(text, 7, 0, key, 8), "and does not match");
	free(text);

	text = exactly("xabd", 4);
	CHECK(dotgram_utf8_agree(text, 4, 1, "abc", 3) == 2, "ASCII agrees byte for byte");
	free(text);

	/* Ignoring case: the spellings of each character, which may differ in length. */
	static const char lower[] = "\xD0\xBA\xD0\xBB\xD1\x8E\xD1\x87"; /* ключ */
	static const char upper[] = "\xD0\x9A\xD0\x9B\xD0\xAE\xD0\xA7"; /* КЛЮЧ */
	size_t            taken   = 99;

	text = exactly("\xD0\x9A\xD0\xBB\xD0\xAE\xD1\x88", 8); /* КлЮш */
	CHECK(dotgram_utf8_agree_folded(text, 8, 0, lower, upper, lower, 4, &taken) == 3 && taken == 6, "КлЮш agrees with ключ ignoring case up to its last letter");
	free(text);

	text = exactly("\xD0\x9A\xD0\x9B\xD0\xAE\xD0\xA7", 8);
	CHECK(dotgram_utf8_agree_folded(text, 8, 0, lower, upper, lower, 4, &taken) == 4 && taken == 8, "КЛЮЧ matches it");
	free(text);

	/* "sk" read as s, S or ſ (two bytes), then k, K or the Kelvin sign (three): the input takes what it holds. */
	static const char one[]   = "sk";
	static const char two[]   = "SK";
	static const char three[] = "\xC5\xBF\xE2\x84\xAA";

	text = exactly("\xC5\xBF\xE2\x84\xAAx", 6);
	CHECK(dotgram_utf8_agree_folded(text, 6, 0, one, two, three, 2, &taken) == 2 && taken == 5, "a spelling longer than the literal is taken whole");
	free(text);

	text = exactly("S\xE2\x84", 3);
	CHECK(dotgram_utf8_agree_folded(text, 3, 0, one, two, three, 2, &taken) == 1 && taken == 1, "a spelling cut short by the end is not taken");
	free(text);

	halves();
}

/* Each ill-formed part one U+FFFD, as .NET's decoder replaces it, and positions given back. */
static void repairs(void)
{
	static const struct
	{
		const char *bytes;
		size_t      length;
		const char *repaired;
		size_t      parts;
	} cases[] =
	{
		{ "abc",                  3, "abc",                                0 },
		{ "a\x80" "b",            3, "a\xEF\xBF\xBD" "b",                  1 },
		{ "\xE0\x80",             2, "\xEF\xBF\xBD\xEF\xBF\xBD",           2 }, /* E0 wants A0 to BF next: two parts */
		{ "\xF0\x9F\x98x",        4, "\xEF\xBF\xBDx",                      1 }, /* three bytes cut short: one part */
		{ "\xED\xA0\x80",         3, "\xEF\xBF\xBD\xEF\xBF\xBD\xEF\xBF\xBD", 3 }, /* a surrogate: three */
		{ "\xC3",                 1, "\xEF\xBF\xBD",                       1 },
		{ "\xF4\x90\x80\x80",     4, "\xEF\xBF\xBD\xEF\xBF\xBD\xEF\xBF\xBD\xEF\xBF\xBD", 4 },
		{ "\xE2\x82\xE2\x82\xAC", 5, "\xEF\xBF\xBD\xE2\x82\xAC",           1 },
		{ "",                     0, "",                                   0 },
	};

	for (size_t i = 0; i < sizeof cases / sizeof cases[0]; i++)
	{
		dotgram_arena   *arena = dotgram_arena_new();
		dotgram_repaired repaired;
		char            *text  = exactly(cases[i].bytes, cases[i].length);

		CHECK(dotgram_utf8_repair(arena, text, cases[i].length, &repaired), "a repair is made");
		CHECK(repaired.text.length == strlen(cases[i].repaired) && memcmp(repaired.text.bytes, cases[i].repaired, repaired.text.length) == 0, "each ill-formed part one U+FFFD");
		CHECK(repaired.count == cases[i].parts, "and as many as there are parts");
		CHECK(dotgram_utf8_check(repaired.text.bytes, repaired.text.length) == repaired.text.length, "the copy is well-formed");
		CHECK(dotgram_repaired_offset(&repaired, 0) == 0, "its start is the text's");
		CHECK(dotgram_repaired_offset(&repaired, repaired.text.length) == cases[i].length, "and its end the text's end");

		free(text);
		dotgram_arena_free(arena);
	}

	/* "a", a bad byte, "é", two bad bytes: each place after a replacement given back in the text's bytes. */
	dotgram_arena   *arena = dotgram_arena_new();
	dotgram_repaired repaired;

	CHECK(dotgram_utf8_repair(arena, "a\xFF\xC3\xA9\xC0\xC1z", 7, &repaired), "a repair is made");

	static const size_t copy[]     = { 0, 1, 4, 6, 9, 12, 13 };
	static const size_t original[] = { 0, 1, 2, 4, 5, 6, 7 };

	for (size_t i = 0; i < sizeof copy / sizeof copy[0]; i++)
		CHECK(dotgram_repaired_offset(&repaired, copy[i]) == original[i], "a place in the copy is the place in the text");

	dotgram_arena_free(arena);
}

static void utf16(void)
{
	dotgram_arena *arena = dotgram_arena_new();
	dotgram_text   text;
	size_t         bad;

	/* "a", "é" (2 bytes), "€" (3), "😀" (4: a surrogate pair). */
	static const char16_t good[]      = { 'a', 0xE9, 0x20AC, 0xD83D, 0xDE00 };
	static const char     goodBytes[] = "a\xC3\xA9\xE2\x82\xAC\xF0\x9F\x98\x80";

	CHECK(dotgram_text_from_utf16(arena, good, 5, DOTGRAM_ILL_FORMED_REFUSE, &text, &bad), "well-formed UTF-16 is turned into UTF-8");
	CHECK(text.length == 10 && memcmp(text.bytes, goodBytes, 10) == 0, "byte for byte");

	/* A position in the copy, in units: where each character begins, and the end. */
	static const size_t bytes[] = { 0, 1, 3, 6, 10 };
	static const size_t units[] = { 0, 1, 2, 3, 5 };

	for (size_t i = 0; i < sizeof bytes / sizeof bytes[0]; i++)
		CHECK(dotgram_utf8_units(text.bytes, bytes[i]) == units[i], "a position in the copy is given back in units");

	CHECK(dotgram_text_from_utf16(arena, good, 0, DOTGRAM_ILL_FORMED_REFUSE, &text, &bad) && text.length == 0, "the empty input is well-formed");

	/* Lone surrogates, refused at the first; replaced, each one U+FFFD. */
	static const struct
	{
		char16_t units[4];
		size_t   length;
		size_t   bad;
		size_t   replacedLength;
	} lone[] =
	{
		{ { 'a', 0xD800 },               2, 1, 4 }, /* a high half at the end */
		{ { 0xDC00, 'a' },               2, 0, 4 }, /* a low half first */
		{ { 0xD83D, 'x', 0xDE00 },       3, 0, 7 }, /* halves apart */
		{ { 0xDE00, 0xD83D },            2, 0, 6 }, /* in the wrong order */
		{ { 'a', 0xD83D, 0xDE00, 0xDFFF }, 4, 3, 8 },
	};

	for (size_t i = 0; i < sizeof lone / sizeof lone[0]; i++)
	{
		size_t at = 99;

		CHECK(!dotgram_text_from_utf16(arena, lone[i].units, lone[i].length, DOTGRAM_ILL_FORMED_REFUSE, &text, &at), "a lone surrogate is refused");
		CHECK(at == lone[i].bad, "at the first");
		CHECK(dotgram_text_from_utf16(arena, lone[i].units, lone[i].length, DOTGRAM_ILL_FORMED_REPLACE, &text, &at), "or replaced");
		CHECK(text.length == lone[i].replacedLength && dotgram_utf8_check(text.bytes, text.length) == text.length, "each by U+FFFD, three bytes");
		CHECK(dotgram_utf8_units(text.bytes, text.length) == lone[i].length, "a unit for a unit");
	}

	/* A length no copy can be made for is no memory, never an offset. */
	CHECK(!dotgram_text_from_utf16(arena, good, SIZE_MAX, DOTGRAM_ILL_FORMED_REFUSE, &text, &bad) && bad == SIZE_MAX, "no memory is SIZE_MAX");

	/* A NUL is a character like any other. */
	static const char16_t nul[] = { 'a', 0, 'b' };

	CHECK(dotgram_text_from_utf16(arena, nul, 3, DOTGRAM_ILL_FORMED_REFUSE, &text, &bad) && text.length == 3 && text.bytes[1] == 0, "NUL is turned too");

	/* A value's text kept: a copy of its own, ended by a NUL. */
	const char *kept = dotgram_text_copy(arena, "a\0bc", 3);

	CHECK(kept != NULL && memcmp(kept, "a\0b", 3) == 0 && kept[3] == '\0', "a value's text is copied into the arena");
	CHECK(dotgram_text_copy(arena, "", SIZE_MAX) == NULL, "a length no copy can be made for is no memory");

	dotgram_arena_free(arena);

	dotgram_match *match = dotgram_match_not_utf16(dotgram_arena_new(), 4);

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
	decoding();
	literals();
	repairs();
	utf16();

	if (failures > 0)
	{
		fprintf(stderr, "%d failed\n", failures);
		return 1;
	}

	printf("the C runtime: every check passed\n");

	return 0;
}
