/* The C runtime of dotgram's parsers: what dotgram.h declares. Hand-written, once for every grammar.
   C11, the standard library only. */

#include <stdlib.h>
#include <string.h>

#include "dotgram.h"

/* -- The arena ---------------------------------------------------------------------------------- */

/* A block the arena hands out from: the blocks are a list, the newest first. */
typedef struct dotgram_block
{
	struct dotgram_block *next;
	size_t                used;
	size_t                size;
	max_align_t           data[];
} dotgram_block;

struct dotgram_arena
{
	dotgram_block *blocks;
};

/* What a block holds where nothing bigger is asked for. */
#define DOTGRAM_BLOCK 65536

dotgram_arena *dotgram_arena_new(void)
{
	dotgram_arena *arena = malloc(sizeof(dotgram_arena));

	if (arena != NULL)
		arena->blocks = NULL;

	return arena;
}

void *dotgram_arena_alloc(dotgram_arena *arena, size_t size)
{
	const size_t align = sizeof(max_align_t);

	if (size > SIZE_MAX - align)
		return NULL;

	size = (size + align - 1) / align * align;

	dotgram_block *block = arena->blocks;

	if (block == NULL || block->size - block->used < size)
	{
		size_t room = size > DOTGRAM_BLOCK ? size : DOTGRAM_BLOCK;

		if (room > SIZE_MAX - sizeof(dotgram_block))
			return NULL;

		block = malloc(sizeof(dotgram_block) + room);

		if (block == NULL)
			return NULL;

		block->next   = arena->blocks;
		block->used   = 0;
		block->size   = room;
		arena->blocks = block;
	}

	void *at = (char *)block->data + block->used;

	block->used += size;

	return at;
}

void dotgram_arena_free(dotgram_arena *arena)
{
	if (arena == NULL)
		return;

	dotgram_block *block = arena->blocks;

	while (block != NULL)
	{
		dotgram_block *next = block->next;

		free(block);
		block = next;
	}

	free(arena);
}

int dotgram_list_add(dotgram_arena *arena, dotgram_list *list, void *item)
{
	if (list->count == list->capacity)
	{
		size_t capacity = list->capacity == 0 ? 4 : list->capacity * 2;

		if (capacity > SIZE_MAX / sizeof(void *))
			return 0;

		void **items = dotgram_arena_alloc(arena, capacity * sizeof(void *));

		if (items == NULL)
			return 0;

		if (list->count > 0)
			memcpy(items, list->items, list->count * sizeof(void *));

		list->items    = items;
		list->capacity = capacity;
	}

	list->items[list->count++] = item;

	return 1;
}

/* -- The input ---------------------------------------------------------------------------------- */

int dotgram_text_from_utf8(dotgram_arena *arena, const char *bytes, size_t length, dotgram_text *text, size_t *bad)
{
	const unsigned char *in = (const unsigned char *)bytes;

	/* No more units than bytes: every sequence of n bytes is at most n units. */
	char16_t *units = length > SIZE_MAX / sizeof(char16_t) ? NULL : dotgram_arena_alloc(arena, (length == 0 ? 1 : length) * sizeof(char16_t));

	if (units == NULL)
	{
		*bad = length + 1;
		return 0;
	}

	size_t made = 0;
	size_t at   = 0;

	while (at < length)
	{
		unsigned char first = in[at];

		if (first < 0x80)
		{
			units[made++] = first;
			at++;
			continue;
		}

		/* The trailing bytes a lead byte promises, and the least scalar that may be written so (no overlong form). */
		int      more;
		uint32_t scalar;
		uint32_t least;

		if (first >= 0xC2 && first <= 0xDF)
		{
			more   = 1;
			scalar = first & 0x1F;
			least  = 0x80;
		}
		else if (first >= 0xE0 && first <= 0xEF)
		{
			more   = 2;
			scalar = first & 0x0F;
			least  = 0x800;
		}
		else if (first >= 0xF0 && first <= 0xF4)
		{
			more   = 3;
			scalar = first & 0x07;
			least  = 0x10000;
		}
		else
		{
			*bad = at;
			return 0;
		}

		if (length - at <= (size_t)more)
		{
			*bad = at;
			return 0;
		}

		for (int i = 1; i <= more; i++)
		{
			unsigned char next = in[at + (size_t)i];

			if ((next & 0xC0) != 0x80)
			{
				*bad = at;
				return 0;
			}

			scalar = scalar << 6 | (next & 0x3F);
		}

		if (scalar < least || scalar > 0x10FFFF || (scalar >= 0xD800 && scalar <= 0xDFFF))
		{
			*bad = at;
			return 0;
		}

		if (scalar >= 0x10000)
		{
			scalar -= 0x10000;
			units[made++] = (char16_t)(0xD800 + (scalar >> 10));
			units[made++] = (char16_t)(0xDC00 + (scalar & 0x3FF));
		}
		else
			units[made++] = (char16_t)scalar;

		at += (size_t)more + 1;
	}

	text->units  = units;
	text->length = made;

	return 1;
}

size_t dotgram_utf8_offset(const dotgram_text *text, size_t position)
{
	size_t bytes = 0;
	size_t at    = 0;

	if (position > text->length)
		position = text->length;

	while (at < position)
	{
		char16_t unit = text->units[at];

		if (unit >= 0xD800 && unit <= 0xDBFF && at + 1 < text->length && text->units[at + 1] >= 0xDC00 && text->units[at + 1] <= 0xDFFF)
		{
			/* A position between the two halves of a pair is the character's: where its four bytes begin. */
			if (at + 1 == position)
				break;

			bytes += 4;
			at    += 2;
			continue;
		}

		bytes += unit < 0x80 ? 1 : unit < 0x800 ? 2 : 3;
		at++;
	}

	return bytes;
}

/* -- The match ---------------------------------------------------------------------------------- */

struct dotgram_match
{
	dotgram_arena  *arena;
	dotgram_outcome outcome;
	size_t          position;
	size_t          length;
	void           *value;

	/* A refusal's record: the sets said, by number in the parser's table, and the rule it names
	   where they name nothing; or, for input that is not UTF-8, neither (notText). */
	const dotgram_set *sets;
	int32_t           *said;
	size_t             count;
	const char        *rule;
	int                notText;

	/* The sentences, once asked for. */
	char *error;
	char *message;
};

static dotgram_match *made(dotgram_arena *arena, dotgram_outcome outcome, size_t position, size_t length, void *value)
{
	dotgram_match *match = dotgram_arena_alloc(arena, sizeof(dotgram_match));

	if (match == NULL)
	{
		dotgram_arena_free(arena);
		return NULL;
	}

	memset(match, 0, sizeof(dotgram_match));

	match->arena    = arena;
	match->outcome  = outcome;
	match->position = position;
	match->length   = length;
	match->value    = value;

	return match;
}

dotgram_match *dotgram_match_success(dotgram_arena *arena, void *value, size_t position, size_t length)
{
	return made(arena, DOTGRAM_SUCCESS, position, length, value);
}

dotgram_match *dotgram_match_refused(
	dotgram_arena *arena, dotgram_outcome outcome, size_t position,
	const dotgram_set *sets, const int32_t *said, size_t count, const char *rule)
{
	int32_t *copy = NULL;

	if (count > 0)
	{
		copy = count > SIZE_MAX / sizeof(int32_t) ? NULL : dotgram_arena_alloc(arena, count * sizeof(int32_t));

		if (copy == NULL)
		{
			dotgram_arena_free(arena);
			return NULL;
		}

		memcpy(copy, said, count * sizeof(int32_t));
	}

	dotgram_match *match = made(arena, outcome, position, 0, NULL);

	if (match != NULL)
	{
		match->sets  = sets;
		match->said  = copy;
		match->count = count;
		match->rule  = rule;
	}

	return match;
}

dotgram_match *dotgram_match_not_utf8(dotgram_arena *arena, size_t position)
{
	dotgram_match *match = made(arena, DOTGRAM_NO_MATCH, position, 0, NULL);

	if (match != NULL)
		match->notText = 1;

	return match;
}

dotgram_outcome dotgram_match_outcome(const dotgram_match *match)
{
	return match->outcome;
}

size_t dotgram_match_position(const dotgram_match *match)
{
	return match->position;
}

size_t dotgram_match_length(const dotgram_match *match)
{
	return match->length;
}

void *dotgram_match_value(const dotgram_match *match)
{
	return match->value;
}

void dotgram_match_free(dotgram_match *match)
{
	if (match != NULL)
		dotgram_arena_free(match->arena);
}

/* -- The sentence ------------------------------------------------------------------------------- */

/* A string being written into the arena: grown by doubling, the old copies left to the arena. */
typedef struct words
{
	dotgram_arena *arena;
	char          *text;
	size_t         length;
	size_t         capacity;
	int            failed;
} words;

static void say(words *out, const char *text, size_t length)
{
	if (out->failed)
		return;

	if (out->length + length + 1 > out->capacity)
	{
		size_t capacity = out->capacity == 0 ? 64 : out->capacity;

		while (capacity < out->length + length + 1)
			capacity *= 2;

		char *grown = dotgram_arena_alloc(out->arena, capacity);

		if (grown == NULL)
		{
			out->failed = 1;
			return;
		}

		if (out->length > 0)
			memcpy(grown, out->text, out->length);

		out->text     = grown;
		out->capacity = capacity;
	}

	memcpy(out->text + out->length, text, length);
	out->length += length;
	out->text[out->length] = '\0';
}

static void sayz(words *out, const char *text)
{
	say(out, text, strlen(text));
}

static int same(const dotgram_item *one, const dotgram_item *other)
{
	return one->marks == other->marks && one->length == other->length && memcmp(one->text, other->text, one->length) == 0;
}

static int isGuard(const dotgram_item *item)
{
	return (item->marks & DOTGRAM_ITEM_GUARD) != 0;
}

static int isCut(const dotgram_item *item)
{
	return (item->marks & DOTGRAM_ITEM_CUT) != 0;
}

static const dotgram_item cutItem = { "", 0, DOTGRAM_ITEM_CUT };

/* The sentence a refusal is said in, over the sets recorded where it stopped: what the C# parser's
   Match<T>.Error says over the same items, word for word. NULL where there is no memory. */
static char *spoken(dotgram_match *match)
{
	words out = { match->arena, NULL, 0, 0, 0 };

	if (match->notText)
	{
		sayz(&out, "Input is not UTF-8.");
		return out.failed ? NULL : out.text;
	}

	/* The items of every set said, in order. */
	size_t total = 0;

	for (size_t i = 0; i < match->count; i++)
		total += match->said[i] == DOTGRAM_CUT_SET ? 1 : match->sets[match->said[i]].count;

	const dotgram_item **expected = total == 0 ? NULL : dotgram_arena_alloc(match->arena, total * sizeof(dotgram_item *));

	if (total > 0 && expected == NULL)
		return NULL;

	size_t n = 0;

	for (size_t i = 0; i < match->count; i++)
		if (match->said[i] == DOTGRAM_CUT_SET)
			expected[n++] = &cutItem;
		else
			for (uint32_t j = 0; j < match->sets[match->said[i]].count; j++)
				expected[n++] = &match->sets[match->said[i]].items[j];

	/* What is wanted without the guards that said no, where anything else is; where only guards are,
	   the words of the first that has its own, or that they said no. */
	size_t guards = 0;
	size_t others = 0;

	for (size_t i = 0; i < n; i++)
		if (isGuard(expected[i]))
			guards++;
		else if (!isCut(expected[i]))
			others++;

	if (guards > 0 && others > 0)
	{
		size_t kept = 0;

		for (size_t i = 0; i < n; i++)
			if (!isGuard(expected[i]))
				expected[kept++] = expected[i];

		n = kept;
	}
	else if (guards > 0)
	{
		for (size_t i = 0; i < n; i++)
			if (isGuard(expected[i]) && (expected[i]->marks & DOTGRAM_ITEM_OWN_WORDS) != 0)
			{
				say(&out, expected[i]->text, expected[i]->length);
				return out.failed ? NULL : out.text;
			}

		size_t said = 0;

		for (size_t i = 0; i < n; i++)
		{
			if (!isGuard(expected[i]))
				continue;

			int seen = 0;

			for (size_t j = 0; j < i && !seen; j++)
				seen = isGuard(expected[j]) && same(expected[j], expected[i]);

			if (seen)
				continue;

			if (said++ > 0)
				sayz(&out, " or ");

			say(&out, expected[i]->text, expected[i]->length);
		}

		sayz(&out, " said no.");
		return out.failed ? NULL : out.text;
	}

	if (n == 0)
	{
		if (match->outcome == DOTGRAM_STARVED)
			sayz(&out, "Expected more input.");
		else
		{
			sayz(&out, "Input does not match '");
			sayz(&out, match->rule);
			sayz(&out, "'.");
		}

		return out.failed ? NULL : out.text;
	}

	/* A rule's own words are the whole answer: the author took the wording. */
	for (size_t i = 0; i < n; i++)
		if ((expected[i]->marks & DOTGRAM_ITEM_OWN_WORDS) != 0)
		{
			say(&out, expected[i]->text, expected[i]->length);
			return out.failed ? NULL : out.text;
		}

	/* The mark of a cut list is no thing wanted: the sentence says there were more. Each thing once. */
	int    cut   = 0;
	size_t named = 0;

	for (size_t i = 0; i < n; i++)
	{
		if (isCut(expected[i]))
		{
			cut = 1;
			continue;
		}

		int seen = 0;

		for (size_t j = 0; j < named && !seen; j++)
			seen = same(expected[j], expected[i]);

		if (!seen)
			expected[named++] = expected[i];
	}

	if (named == 0)
		sayz(&out, "Expected many alternatives, among others.");
	else
	{
		sayz(&out, "Expected ");

		for (size_t i = 0; i < named; i++)
		{
			if (i > 0)
				sayz(&out, i == named - 1 ? " or " : ", ");

			say(&out, expected[i]->text, expected[i]->length);
		}

		sayz(&out, cut ? ", among others." : ".");
	}

	return out.failed ? NULL : out.text;
}

const char *dotgram_match_error(dotgram_match *match)
{
	if (match->outcome == DOTGRAM_SUCCESS)
		return NULL;

	if (match->error == NULL)
		match->error = spoken(match);

	return match->error;
}

const char *dotgram_match_message(dotgram_match *match)
{
	if (match->message != NULL)
		return match->message;

	const char *error = dotgram_match_error(match);

	if (error == NULL)
		return NULL;

	size_t length = strlen(error);

	if (length > 0 && error[length - 1] == '.')
		length--;

	/* A position in decimal: at most twenty digits for a 64-bit size. */
	char   digits[24];
	size_t at       = sizeof digits;
	size_t position = match->position;

	do
	{
		digits[--at] = (char)('0' + position % 10);
		position /= 10;
	}
	while (position > 0);

	words out = { match->arena, NULL, 0, 0, 0 };

	say(&out, error, length);
	sayz(&out, " at ");
	say(&out, digits + at, sizeof digits - at);
	sayz(&out, ".");

	match->message = out.failed ? NULL : out.text;

	return match->message;
}
