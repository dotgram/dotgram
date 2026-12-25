/* The C runtime of dotgram's parsers: what dotgram.h declares. Hand-written, once for every grammar.
   C11 and the standard library; where the compiler targets SSE2, its intrinsics (<emmintrin.h>) for
   the ASCII of UTF-8 input. */

#include <stdatomic.h>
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

const char *dotgram_text_from_utf16(dotgram_arena *arena, const char16_t *units, size_t length, size_t *size)
{
	/* How long the copy is: no more than three bytes a unit, as a pair is four bytes for two. */
	if (length > (SIZE_MAX - 1) / 3)
		return NULL;

	size_t bytes = 0;

	for (size_t at = 0; at < length; at++)
	{
		char16_t unit = units[at];

		if (unit < 0x80)
			bytes += 1;
		else if (unit < 0x800)
			bytes += 2;
		else if (unit >= 0xD800 && unit <= 0xDBFF && at + 1 < length && units[at + 1] >= 0xDC00 && units[at + 1] <= 0xDFFF)
		{
			bytes += 4;
			at++;
		}
		else
			bytes += 3;
	}

	char *copy = dotgram_arena_alloc(arena, bytes + 1);

	if (copy == NULL)
		return NULL;

	size_t made = 0;

	for (size_t at = 0; at < length; at++)
	{
		uint32_t scalar = units[at];

		if (scalar >= 0xD800 && scalar <= 0xDBFF && at + 1 < length && units[at + 1] >= 0xDC00 && units[at + 1] <= 0xDFFF)
			scalar = 0x10000 + ((scalar - 0xD800) << 10 | (uint32_t)(units[++at] - 0xDC00));
		else if (scalar >= 0xD800 && scalar <= 0xDFFF)
			scalar = 0xFFFD;

		if (scalar < 0x80)
			copy[made++] = (char)scalar;
		else if (scalar < 0x800)
		{
			copy[made++] = (char)(0xC0 | scalar >> 6);
			copy[made++] = (char)(0x80 | (scalar & 0x3F));
		}
		else if (scalar < 0x10000)
		{
			copy[made++] = (char)(0xE0 | scalar >> 12);
			copy[made++] = (char)(0x80 | (scalar >> 6 & 0x3F));
			copy[made++] = (char)(0x80 | (scalar & 0x3F));
		}
		else
		{
			copy[made++] = (char)(0xF0 | scalar >> 18);
			copy[made++] = (char)(0x80 | (scalar >> 12 & 0x3F));
			copy[made++] = (char)(0x80 | (scalar >> 6 & 0x3F));
			copy[made++] = (char)(0x80 | (scalar & 0x3F));
		}
	}

	copy[made] = '\0';
	*size      = made;

	return copy;
}

/* The well-formed character at `in`, with `left` bytes there (one at least): its scalar in *scalar and
   how many bytes it takes; 0 where the text is ill-formed there. The second byte of a longer form is
   narrowed where the shortest form or a surrogate would begin, or past U+10FFFF. */
static size_t decoded(const unsigned char *in, size_t left, uint32_t *scalar)
{
	uint32_t lead = in[0];

	if (lead < 0x80)
	{
		*scalar = lead;
		return 1;
	}

	if (lead >= 0xC2 && lead <= 0xDF)
	{
		if (left < 2 || (in[1] & 0xC0) != 0x80)
			return 0;

		*scalar = (lead & 0x1F) << 6 | (uint32_t)(in[1] & 0x3F);
		return 2;
	}

	if (lead >= 0xE0 && lead <= 0xEF)
	{
		uint32_t low  = lead == 0xE0 ? 0xA0 : 0x80;
		uint32_t high = lead == 0xED ? 0x9F : 0xBF;

		if (left < 3 || in[1] < low || in[1] > high || (in[2] & 0xC0) != 0x80)
			return 0;

		*scalar = (lead & 0x0F) << 12 | (uint32_t)(in[1] & 0x3F) << 6 | (uint32_t)(in[2] & 0x3F);
		return 3;
	}

	if (lead >= 0xF0 && lead <= 0xF4)
	{
		uint32_t low  = lead == 0xF0 ? 0x90 : 0x80;
		uint32_t high = lead == 0xF4 ? 0x8F : 0xBF;

		if (left < 4 || in[1] < low || in[1] > high || (in[2] & 0xC0) != 0x80 || (in[3] & 0xC0) != 0x80)
			return 0;

		*scalar = (lead & 0x07) << 18 | (uint32_t)(in[1] & 0x3F) << 12 | (uint32_t)(in[2] & 0x3F) << 6 | (uint32_t)(in[3] & 0x3F);
		return 4;
	}

	return 0;
}

/* How many bytes of an ill-formed place one U+FFFD stands for: the lead byte and what goes on after it
   as a well-formed character would, short of a whole one (the maximal subpart of Unicode's chapter 3,
   which .NET's decoders replace); a byte that begins nothing alone. */
static size_t illFormedPart(const unsigned char *in, size_t left)
{
	uint32_t lead = in[0];
	size_t   need;
	uint32_t low  = 0x80;
	uint32_t high = 0xBF;

	if (lead >= 0xC2 && lead <= 0xDF)
		need = 2;
	else if (lead >= 0xE0 && lead <= 0xEF)
	{
		need = 3;
		low  = lead == 0xE0 ? 0xA0 : 0x80;
		high = lead == 0xED ? 0x9F : 0xBF;
	}
	else if (lead >= 0xF0 && lead <= 0xF4)
	{
		need = 4;
		low  = lead == 0xF0 ? 0x90 : 0x80;
		high = lead == 0xF4 ? 0x8F : 0xBF;
	}
	else
		return 1;

	size_t part = 1;

	while (part < need && part < left && in[part] >= low && in[part] <= high)
	{
		part++;
		low  = 0x80;
		high = 0xBF;
	}

	return part;
}

/* The fast paths of text that is mostly ASCII, sixteen bytes or eight units at a time with SSE2, eight
   bytes or one unit at a time without: whether the DOTGRAM_RUN bytes at `in` are ASCII, and, where they
   are, the units they make at `out`; whether the DOTGRAM_HALVES units at `units` hold no surrogate. */
#if defined(__SSE2__) || defined(_M_X64) || (defined(_M_IX86_FP) && _M_IX86_FP >= 2)
#include <emmintrin.h>

#define DOTGRAM_RUN    16
#define DOTGRAM_HALVES 8

static int widened(const unsigned char *in, char16_t *out)
{
	__m128i chunk = _mm_loadu_si128((const __m128i *)(const void *)in);

	if (_mm_movemask_epi8(chunk) != 0)
		return 0;

	__m128i zero = _mm_setzero_si128();

	_mm_storeu_si128((__m128i *)(void *)out, _mm_unpacklo_epi8(chunk, zero));
	_mm_storeu_si128((__m128i *)(void *)(out + 8), _mm_unpackhi_epi8(chunk, zero));

	return 1;
}

static int noHalves(const char16_t *units)
{
	__m128i chunk = _mm_loadu_si128((const __m128i *)(const void *)units);
	__m128i top   = _mm_and_si128(chunk, _mm_set1_epi16((short)0xF800));

	return _mm_movemask_epi8(_mm_cmpeq_epi16(top, _mm_set1_epi16((short)0xD800))) == 0;
}
#else
#define DOTGRAM_RUN    8
#define DOTGRAM_HALVES 1

static int widened(const unsigned char *in, char16_t *out)
{
	uint64_t chunk;

	memcpy(&chunk, in, sizeof chunk);

	if ((chunk & UINT64_C(0x8080808080808080)) != 0)
		return 0;

	for (int i = 0; i < 8; i++)
		out[i] = in[i];

	return 1;
}

static int noHalves(const char16_t *units)
{
	return (units[0] & 0xF800) != 0xD800;
}
#endif

int dotgram_internal_convert_utf8_to_utf16(dotgram_arena *arena, const char *bytes, size_t length, dotgram_internal_replaced *replaced)
{
	const unsigned char *in = (const unsigned char *)bytes;

	/* No more units than bytes: n bytes are at most n units, a part replaced one. */
	char16_t *units = length > SIZE_MAX / sizeof(char16_t) ? NULL : dotgram_arena_alloc(arena, (length == 0 ? 1 : length) * sizeof(char16_t));

	if (units == NULL)
		return 0;

	size_t *offsets = NULL;
	size_t  parts   = 0;
	size_t  made    = 0;
	size_t  at      = 0;

	replaced->ill_formed      = length;
	replaced->ill_formed_unit = 0;

	while (at < length)
	{
		uint32_t lead = in[at];

		/* ASCII, a run at a time where it goes on; a letter of two bytes, the most common beyond it, at once. */
		if (lead < 0x80)
		{
			size_t from = at;

			while (length - at >= DOTGRAM_RUN && widened(in + at, units + made))
			{
				made += DOTGRAM_RUN;
				at   += DOTGRAM_RUN;
			}

			if (at == from)
			{
				units[made++] = (char16_t)lead;
				at++;
			}

			continue;
		}

		if (lead >= 0xC2 && lead <= 0xDF && length - at >= 2 && (in[at + 1] & 0xC0) == 0x80)
		{
			units[made++] = (char16_t)((lead & 0x1F) << 6 | (uint32_t)(in[at + 1] & 0x3F));
			at += 2;
			continue;
		}

		uint32_t scalar;
		size_t   width = decoded(in + at, length - at, &scalar);

		if (width > 0 && scalar < 0x10000)
			units[made++] = (char16_t)scalar;
		else if (width > 0)
		{
			units[made++] = (char16_t)(0xD800 + ((scalar - 0x10000) >> 10));
			units[made++] = (char16_t)(0xDC00 + (scalar & 0x3FF));
		}
		else
		{
			/* The first ill-formed part: how many there are from here, so that their offsets are allocated once. */
			if (offsets == NULL)
			{
				size_t count = 0;

				for (size_t ahead = at; ahead < length;)
				{
					size_t part = decoded(in + ahead, length - ahead, &scalar);

					if (part == 0)
					{
						part = illFormedPart(in + ahead, length - ahead);
						count++;
					}

					ahead += part;
				}

				offsets = count > SIZE_MAX / (2 * sizeof(size_t)) ? NULL : dotgram_arena_alloc(arena, count * 2 * sizeof(size_t));

				if (offsets == NULL)
					return 0;

				replaced->ill_formed      = at;
				replaced->ill_formed_unit = made;
			}

			width         = illFormedPart(in + at, length - at);
			units[made++] = 0xFFFD;

			offsets[parts * 2]     = made;
			offsets[parts * 2 + 1] = at + width;
			parts++;
		}

		at += width;
	}

	replaced->text.units  = units;
	replaced->text.length = made;
	replaced->source      = length;
	replaced->offsets     = offsets;
	replaced->count       = parts;

	return 1;
}

size_t dotgram_internal_replaced_source_offset(const dotgram_internal_replaced *replaced, size_t position)
{
	const char16_t *units  = replaced->text.units;
	size_t          length = replaced->text.length;

	/* Every byte one unit: the place is the same. The end is the end. */
	if (position >= length)
		return replaced->source;

	if (length == replaced->source)
		return position;

	/* The last replacement at or before the position: past it each character is read from its own bytes. */
	size_t low  = 0;
	size_t high = replaced->count;

	while (low < high)
	{
		size_t middle = low + (high - low) / 2;

		if (replaced->offsets[middle * 2] <= position)
			low = middle + 1;
		else
			high = middle;
	}

	size_t at    = low == 0 ? 0 : replaced->offsets[(low - 1) * 2];
	size_t bytes = low == 0 ? 0 : replaced->offsets[(low - 1) * 2 + 1];

	while (at < position)
	{
		char16_t unit = units[at];

		/* A pair, the only place two units come from one character; a place between its halves is the character's. */
		if (unit >= 0xD800 && unit <= 0xDBFF)
		{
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

size_t dotgram_internal_utf16_validate(const char16_t *units, size_t length)
{
	for (size_t at = 0; at < length; at++)
	{
		if (length - at >= DOTGRAM_HALVES && noHalves(units + at))
		{
			at += DOTGRAM_HALVES - 1;
			continue;
		}

		char16_t unit = units[at];

		if (unit < 0xD800 || unit > 0xDFFF)
			continue;

		if (unit > 0xDBFF || at + 1 == length || units[at + 1] < 0xDC00 || units[at + 1] > 0xDFFF)
			return at;

		at++;
	}

	return length;
}

const char16_t *dotgram_internal_utf16_to_well_formed(dotgram_arena *arena, const char16_t *units, size_t length)
{
	char16_t *copy = length > SIZE_MAX / sizeof(char16_t) ? NULL : dotgram_arena_alloc(arena, (length == 0 ? 1 : length) * sizeof(char16_t));

	if (copy == NULL)
		return NULL;

	for (size_t at = 0; at < length; at++)
	{
		char16_t unit = units[at];

		if (unit >= 0xD800 && unit <= 0xDBFF && at + 1 < length && units[at + 1] >= 0xDC00 && units[at + 1] <= 0xDFFF)
		{
			copy[at]     = unit;
			copy[at + 1] = units[at + 1];
			at++;
		}
		else
			copy[at] = unit >= 0xD800 && unit <= 0xDFFF ? 0xFFFD : unit;
	}

	return copy;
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
	   where they name nothing; or, for input that is not UTF-8 (notText 8) or not UTF-16 (16), neither. */
	const dotgram_internal_set *sets;
	int32_t           *said;
	size_t             count;
	const char        *rule;
	int                notText;

	/* The sentences, once asked for: built apart from the arena by whichever thread asks first, and
	   published with one compare-and-swap, so that threads asking one match at once are safe. */
	_Atomic(char *) error;
	_Atomic(char *) message;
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
	atomic_init(&match->error, NULL);
	atomic_init(&match->message, NULL);

	match->arena    = arena;
	match->outcome  = outcome;
	match->position = position;
	match->length   = length;
	match->value    = value;

	return match;
}

dotgram_match *dotgram_internal_match_success(dotgram_arena *arena, void *value, size_t position, size_t length)
{
	return made(arena, DOTGRAM_SUCCESS, position, length, value);
}

dotgram_match *dotgram_internal_match_refused(
	dotgram_arena *arena, dotgram_outcome outcome, size_t position,
	const dotgram_internal_set *sets, const int32_t *said, size_t count, const char *rule)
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

dotgram_match *dotgram_internal_match_not_utf8(dotgram_arena *arena, size_t position)
{
	dotgram_match *match = made(arena, DOTGRAM_NO_MATCH, position, 0, NULL);

	if (match != NULL)
		match->notText = 8;

	return match;
}

dotgram_match *dotgram_internal_match_not_utf16(dotgram_arena *arena, size_t position)
{
	dotgram_match *match = made(arena, DOTGRAM_NO_MATCH, position, 0, NULL);

	if (match != NULL)
		match->notText = 16;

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
	if (match == NULL)
		return;

	free(atomic_load_explicit(&match->error, memory_order_acquire));
	free(atomic_load_explicit(&match->message, memory_order_acquire));
	dotgram_arena_free(match->arena);
}

/* -- The sentence ------------------------------------------------------------------------------- */

/* A string being written: malloc'd and grown by doubling, never in the arena, which a thread may not
   write while another reads the match. */
typedef struct words
{
	char   *text;
	size_t  length;
	size_t  capacity;
	int     failed;
} words;

static void say(words *out, const char *text, size_t length)
{
	if (out->failed)
		return;

	if (length > SIZE_MAX / 2 - out->length - 1)
	{
		out->failed = 1;
		return;
	}

	if (out->length + length + 1 > out->capacity)
	{
		size_t capacity = out->capacity == 0 ? 64 : out->capacity;

		while (capacity < out->length + length + 1)
			capacity *= 2;

		char *grown = realloc(out->text, capacity);

		if (grown == NULL)
		{
			out->failed = 1;
			return;
		}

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

/* The string written, or NULL where memory ran out (and nothing kept). */
static char *written(words *out)
{
	if (out->failed || out->text == NULL)
	{
		free(out->text);
		return NULL;
	}

	return out->text;
}

static int same(const dotgram_internal_item *one, const dotgram_internal_item *other)
{
	return one->marks == other->marks && one->length == other->length && memcmp(one->text, other->text, one->length) == 0;
}

static int isGuard(const dotgram_internal_item *item)
{
	return (item->marks & DOTGRAM_INTERNAL_ITEM_GUARD) != 0;
}

static int isCut(const dotgram_internal_item *item)
{
	return (item->marks & DOTGRAM_INTERNAL_ITEM_CUT) != 0;
}

static const dotgram_internal_item cutItem = { "", 0, DOTGRAM_INTERNAL_ITEM_CUT };

/* FNV-1a over an item's marks and text. */
static size_t hashOf(const dotgram_internal_item *item)
{
	uint64_t hash = 14695981039346656037u ^ item->marks;

	for (uint32_t i = 0; i < item->length; i++)
		hash = (hash ^ (unsigned char)item->text[i]) * 1099511628211u;

	return (size_t)hash;
}

/* Of the items picked by `wanted`, each once, in the order they stand, moved to the front; how many.
   A few are compared item by item; past that a hash table keeps it linear, as the C# parser does for
   a refusal where every keyword of a language tied. 0 and *failed where there is no memory. */
static size_t distinct(const dotgram_internal_item **expected, size_t n, int (*wanted)(const dotgram_internal_item *), int *failed)
{
	size_t kept = 0;

	if (n <= 16)
	{
		for (size_t i = 0; i < n; i++)
		{
			if (!wanted(expected[i]))
				continue;

			int seen = 0;

			for (size_t j = 0; j < kept && !seen; j++)
				seen = same(expected[j], expected[i]);

			if (!seen)
				expected[kept++] = expected[i];
		}

		return kept;
	}

	size_t size = 32;

	while (size < n * 2)
		size *= 2;

	const dotgram_internal_item **table = calloc(size, sizeof(dotgram_internal_item *));

	if (table == NULL)
	{
		*failed = 1;
		return 0;
	}

	for (size_t i = 0; i < n; i++)
	{
		if (!wanted(expected[i]))
			continue;

		size_t at   = hashOf(expected[i]) & (size - 1);
		int    seen = 0;

		while (table[at] != NULL && !seen)
		{
			seen = same(table[at], expected[i]);
			at   = (at + 1) & (size - 1);
		}

		if (!seen)
		{
			table[at]        = expected[i];
			expected[kept++] = expected[i];
		}
	}

	free(table);

	return kept;
}

static int isNamed(const dotgram_internal_item *item)
{
	return !isCut(item);
}

/* The sentence a refusal is said in, over the sets recorded where it stopped: what the C# parser's
   Match<T>.Error says over the same items, word for word. NULL where there is no memory. */
static char *spoken(const dotgram_match *match)
{
	words out = { NULL, 0, 0, 0 };

	if (match->notText != 0)
	{
		sayz(&out, match->notText == 8 ? "Input is not UTF-8." : "Input is not UTF-16.");
		return written(&out);
	}

	/* The items of every set said, in order. */
	size_t total = 0;

	for (size_t i = 0; i < match->count; i++)
		total += match->said[i] == DOTGRAM_INTERNAL_CUT_SET ? 1 : match->sets[match->said[i]].count;

	const dotgram_internal_item **expected = total == 0 ? NULL : malloc(total * sizeof(dotgram_internal_item *));

	if (total > 0 && expected == NULL)
		return NULL;

	size_t n = 0;

	for (size_t i = 0; i < match->count; i++)
		if (match->said[i] == DOTGRAM_INTERNAL_CUT_SET)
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
			if (isGuard(expected[i]) && (expected[i]->marks & DOTGRAM_INTERNAL_ITEM_OWN_WORDS) != 0)
			{
				say(&out, expected[i]->text, expected[i]->length);
				free(expected);
				return written(&out);
			}

		size_t said = distinct(expected, n, isGuard, &out.failed);

		for (size_t i = 0; i < said; i++)
		{
			if (i > 0)
				sayz(&out, " or ");

			say(&out, expected[i]->text, expected[i]->length);
		}

		sayz(&out, " said no.");
		free(expected);
		return written(&out);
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

		free(expected);
		return written(&out);
	}

	/* A rule's own words are the whole answer: the author took the wording. */
	for (size_t i = 0; i < n; i++)
		if ((expected[i]->marks & DOTGRAM_INTERNAL_ITEM_OWN_WORDS) != 0)
		{
			say(&out, expected[i]->text, expected[i]->length);
			free(expected);
			return written(&out);
		}

	/* The mark of a cut list is no thing wanted: the sentence says there were more. Each thing once. */
	int cut = 0;

	for (size_t i = 0; i < n && !cut; i++)
		cut = isCut(expected[i]);

	size_t named = distinct(expected, n, isNamed, &out.failed);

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

	free(expected);
	return written(&out);
}

/* A sentence published once: the first thread to finish one keeps it; another frees its own and
   answers with the one kept. */
static const char *published(_Atomic(char *) *slot, char *made)
{
	char *none = NULL;

	if (made == NULL)
		return NULL;

	if (atomic_compare_exchange_strong_explicit(slot, &none, made, memory_order_acq_rel, memory_order_acquire))
		return made;

	free(made);

	return none;
}

const char *dotgram_match_error(dotgram_match *match)
{
	if (match->outcome == DOTGRAM_SUCCESS)
		return NULL;

	char *kept = atomic_load_explicit(&match->error, memory_order_acquire);

	return kept != NULL ? kept : published(&match->error, spoken(match));
}

const char *dotgram_match_message(dotgram_match *match)
{
	char *kept = atomic_load_explicit(&match->message, memory_order_acquire);

	if (kept != NULL)
		return kept;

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

	words out = { NULL, 0, 0, 0 };

	say(&out, error, length);
	sayz(&out, " at ");
	say(&out, digits + at, sizeof digits - at);
	sayz(&out, ".");

	return published(&match->message, written(&out));
}
