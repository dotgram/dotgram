/* What every C parser dotgram writes answers with: the match a publication returns and the sentence
   a refusal is said in, the arena a reading builds its values in, the input and what reads it.
   Hand-written, once for every grammar; the generator writes it beside the parsers it prints. A C++
   program includes this header as it is.

   The input. A parser reads UTF-8 where it lies: the bytes the caller gave, with no copy, and, where
   ill-formed text is refused, with no pass over them before the reading. A grammar's elements are still UTF-16 code units, as in every
   target (docs/syntax.md, character classes), so that what a parser accepts is what the C# parser
   accepts: a literal is compared as its UTF-8 bytes, a class that holds only ASCII tests the byte,
   and any other class decodes the character where it stands and tests its unit. A character of four
   bytes is two elements, its UTF-16 halves, and a reading may stand between them. Inside the reading
   every position is a byte offset; one between halves is reported where the four bytes begin.

   A publication has two forms. Its _utf8 form reads the caller's bytes; every position it gives is a
   byte offset into them. Its _utf16 form turns the units into UTF-8 in the reading's arena and reads
   that; every position it gives is in units. Text that is not well-formed is the caller's choice
   (dotgram_options): refused, the default, or each ill-formed part read as U+FFFD.

   Refused, ill-formed UTF-8 is answered at the first ill-formed byte the reading reaches: the reading
   decodes as it goes and stops where a decoding fails, and where it refuses for its own reasons it
   decodes the place of the refusal once before answering. Every byte in front of a place the reading
   stands at was taken by a literal, by a class that holds only ASCII or by a decoded character, all
   of them well-formed; so the byte it answers at is the first ill-formed byte of the text. A byte the
   reading never comes to is not looked at: a match that ends before it stands, and a refusal in front
   of it is the grammar's. A matched text is well-formed in every byte. Ill-formed UTF-16, a lone
   surrogate, is found while the units are turned into UTF-8, before the reading: it is answered at
   the first in the text.

   Replaced, ill-formed UTF-8 is found by one pass over the text, which allocates nothing; only where
   it finds something does the reading read a repaired copy, made in the arena, each maximal ill-formed
   part one U+FFFD (as .NET's UTF8Encoding replaces it), with every position given back in the
   caller's bytes. A lone surrogate of the _utf16 form is replaced while the units are turned into
   UTF-8. The reading itself, and every action, sees well-formed text only.

   What actions see. A value's text is a slice of UTF-8, a pointer and a length: for the _utf8 form
   into the caller's bytes, good while the call lasts; for the _utf16 form into the arena's copy. A
   value that keeps text copies it into the arena (dotgram_text_copy), so that a match needs nothing
   of the input once the call has returned.

   Ownership. A match owns its arena, and the arena holds everything the reading made: the value and
   all it points to, the UTF-8 copy of a UTF-16 input or a repaired one, the sentence of a refusal.
   One call, dotgram_match_free, releases all of it; nothing a match hands out outlives it. The input
   itself is the caller's and is not kept.

   Threads. A match may be read from several threads at once, error and message included: they are
   built by the first thread that asks and published atomically, so the getters take a pointer that
   is not const only because of that first build. Distinct matches share nothing. Freeing a match
   while another thread reads it is the caller's to prevent, as with any object.

   C11 with its atomics (<stdatomic.h>, in dotgram.c only); no compiler extension in this header. */

#ifndef DOTGRAM_H
#define DOTGRAM_H

#include <stddef.h>
#include <stdint.h>
#include <string.h>

#ifdef __cplusplus
extern "C" {
#else
#include <uchar.h>
#endif

/* What kind of answer a publication gave. NO_MATCH is zero, so a match nobody made is not a success. */
typedef enum dotgram_outcome
{
	DOTGRAM_NO_MATCH = 0, /* the input was there and did not fit */
	DOTGRAM_SUCCESS  = 1, /* the input matched; the value is what it built */
	DOTGRAM_STARVED  = 2  /* the input ran out where more was needed */
} dotgram_outcome;

/* -- The arena ---------------------------------------------------------------------------------- */

/* Memory a reading allocates from and gives back all at once. */
typedef struct dotgram_arena dotgram_arena;

/* A new, empty arena; NULL where there is no memory. */
dotgram_arena *dotgram_arena_new(void);

/* size bytes, aligned for any object; NULL where there is no memory. Never given back one by one. */
void *dotgram_arena_alloc(dotgram_arena *arena, size_t size);

/* Everything the arena gave out, given back, and the arena with it. NULL is allowed. */
void dotgram_arena_free(dotgram_arena *arena);

/* The values a repetition gathers, in the order read: an array in the arena that grows by doubling. */
typedef struct dotgram_list
{
	void  **items;
	size_t  count;
	size_t  capacity;
} dotgram_list;

/* item added at the end; 0 where there is no memory (the list is then as it was), 1 otherwise. */
int dotgram_list_add(dotgram_arena *arena, dotgram_list *list, void *item);

/* -- The input ---------------------------------------------------------------------------------- */

/* The input a parser reads, and a value's text: UTF-8 bytes and how many. Not terminated: a NUL is a
   character like any other. */
typedef struct dotgram_text
{
	const char *bytes;
	size_t      length;
} dotgram_text;

/* What a publication does with text that is not well-formed. */
typedef enum dotgram_ill_formed
{
	DOTGRAM_ILL_FORMED_REFUSE  = 0, /* answered NO_MATCH where it stops being so */
	DOTGRAM_ILL_FORMED_REPLACE = 1  /* read with each ill-formed part as U+FFFD */
} dotgram_ill_formed;

/* What a caller may ask of a publication, every call; NULL, or all of it zero, asks for the defaults. */
typedef struct dotgram_options
{
	dotgram_ill_formed ill_formed;
} dotgram_options;

/* Where UTF-8 stops being well-formed (RFC 3629: no overlong form, no surrogate, nothing past
   U+10FFFF, no character cut short): the offset of the first ill-formed byte, or length where there
   is none. One pass; nothing is allocated. */
size_t dotgram_utf8_check(const char *bytes, size_t length);

/* UTF-8 read with each maximal ill-formed part as one U+FFFD: the copy, and the seams that give a
   position in it back in the bytes it was made from. */
typedef struct dotgram_repaired
{
	dotgram_text  text;
	const size_t *seams; /* after each replacement, a pair: the offset in the copy, the offset in the original */
	size_t        count; /* how many replacements */
} dotgram_repaired;

/* The repaired copy of ill-formed UTF-8, made in the arena. 1, or 0 where there is no memory. */
int dotgram_utf8_repair(dotgram_arena *arena, const char *bytes, size_t length, dotgram_repaired *repaired);

/* A position in a repaired copy, in the bytes the copy was made from. */
size_t dotgram_repaired_offset(const dotgram_repaired *repaired, size_t position);

/* UTF-16 turned into UTF-8 in the arena. 1 where it is well-formed or where its lone surrogates are
   replaced; 0 where a lone surrogate is refused, with *bad the offset of the first, in units, or where
   there is no memory, with *bad set to SIZE_MAX. A length above SIZE_MAX / 3 units, whose UTF-8 could
   not be measured in a size_t, is taken as no memory. */
int dotgram_text_from_utf16(
	dotgram_arena *arena, const char16_t *units, size_t length, dotgram_ill_formed ill_formed, dotgram_text *text, size_t *bad);

/* How many UTF-16 units well-formed UTF-8 stands for: a position in a copy made from UTF-16 given back
   in units, or the length of a slice in a grammar's elements. Where the bytes end between the halves of
   a character of four bytes, its first half is counted; a slice that begins between them holds the
   second half too, which its bytes do not show (dotgram_utf8_between_halves says where). */
size_t dotgram_utf8_units(const char *bytes, size_t length);

/* A value's text kept: a copy in the arena, with a NUL after it; NULL where there is no memory. */
const char *dotgram_text_copy(dotgram_arena *arena, const char *bytes, size_t length);

/* -- The match ---------------------------------------------------------------------------------- */

/* What a publication answers with: the value, or why there is none. Owns its arena. */
typedef struct dotgram_match dotgram_match;

dotgram_outcome dotgram_match_outcome(const dotgram_match *match);

/* Where the match began, or where the input stopped fitting: in the units of the input given. */
size_t dotgram_match_position(const dotgram_match *match);

/* How much was matched, in the units of the input given; 0 for a refusal. */
size_t dotgram_match_length(const dotgram_match *match);

/* What was built; NULL for a refusal. Lives as long as the match. */
void *dotgram_match_value(const dotgram_match *match);

/* Why nothing was recognized, in UTF-8, as the C# parser's Match<T>.Error says it; NULL for a
   success, or where there is no memory. Built on the first ask and kept by the match. */
const char *dotgram_match_error(dotgram_match *match);

/* The error with where it was said before its full stop ("Expected ',' or ']' at 7."), as the C#
   parser's FormatException says it; NULL for a success, or where there is no memory. */
const char *dotgram_match_message(dotgram_match *match);

/* The match, its value and everything else of its reading, given back. NULL is allowed. */
void dotgram_match_free(dotgram_match *match);

/* -- What printed parsers call ------------------------------------------------------------------ */

/* The marks an expected item may carry: a rule's own words (`on fail "…"`), a guard that said no
   (with OWN_WORDS too where the guard has its own), the mark of a list cut at its cap. */
enum
{
	DOTGRAM_ITEM_OWN_WORDS = 1,
	DOTGRAM_ITEM_GUARD     = 2,
	DOTGRAM_ITEM_CUT       = 4
};

/* One thing a refusal can say was expected, in UTF-8, as the C# parser's tables hold it. */
typedef struct dotgram_item
{
	const char *text;
	uint32_t    length;
	uint32_t    marks;
} dotgram_item;

/* A set of them: what one place in the grammar expects. A parser prints its sets as a table. */
typedef struct dotgram_set
{
	const dotgram_item *items;
	uint32_t            count;
} dotgram_set;

/* The number a reading records for the mark of a list cut at its cap. */
#define DOTGRAM_CUT_SET (-3)

/* A success, taking the arena. NULL where there is no memory; the arena is freed then. */
dotgram_match *dotgram_match_success(dotgram_arena *arena, void *value, size_t position, size_t length);

/* What these trust, being called by printed parsers only: the table of sets and the rule outlive the
   match (they are the printed parser's own constants), every number said is in the table or is
   DOTGRAM_CUT_SET, and the rule is not NULL. Nothing here checks it.

   A refusal as the reading recorded it, taking the arena: where it stopped (in the caller's units),
   whether it ran out of input there, the sets said there by number in the parser's table (the
   numbers are copied; DOTGRAM_CUT_SET for the mark of a cut list), and the rule a refusal that names
   nothing is said not to match (a string that outlives the match: a literal of the printed parser).
   NULL where there is no memory; the arena is freed then. */
dotgram_match *dotgram_match_refused(
	dotgram_arena *arena, dotgram_outcome outcome, size_t position,
	const dotgram_set *sets, const int32_t *said, size_t count, const char *rule);

/* A refusal of input that is not UTF-8, at the byte where it stops being so, taking the arena. */
dotgram_match *dotgram_match_not_utf8(dotgram_arena *arena, size_t position);

/* A refusal of input that is not UTF-16, at its first lone surrogate, taking the arena. */
dotgram_match *dotgram_match_not_utf16(dotgram_arena *arena, size_t position);


/* The text primitives a printed parser reads with. Each takes the text from its start, its length and
   a byte offset no greater than the length (below it, for the decode step and the ASCII test), reads
   nothing at or past the length, and is called once an element, so each is here to be inlined. The
   text may be ill-formed (the _utf8 form reads the caller's bytes as they are).

   A grammar's element is a UTF-16 unit, so a character of four bytes is two elements, its halves (a
   high surrogate, then a low one), and a reading may stand between them: at the byte two into the
   character, a place that is no character's start. Only a reading comes there, by taking the first
   half, so the primitives know it by the character in front of it; outward it is reported where the
   four bytes begin. A literal is UTF-8, except that a half it holds without its pair is written in
   the three bytes a surrogate would take (generalized UTF-8): no text holds those, and such a half is
   compared by the decode step, unit to unit. */

/* The code point of the well-formed character of four bytes at `in`, with `left` bytes there; 0 where
   there is none. */
static inline uint32_t dotgram_utf8_pair(const unsigned char *in, size_t left)
{
	if (left < 4)
		return 0;

	uint32_t lead = in[0];

	if (lead < 0xF0 || lead > 0xF4)
		return 0;

	/* The second byte is narrowed where the shortest form would begin, or past U+10FFFF. */
	uint32_t low  = lead == 0xF0 ? 0x90 : 0x80;
	uint32_t high = lead == 0xF4 ? 0x8F : 0xBF;

	if (in[1] < low || in[1] > high || (in[2] & 0xC0) != 0x80 || (in[3] & 0xC0) != 0x80)
		return 0;

	return (lead & 0x07) << 18 | (uint32_t)(in[1] & 0x3F) << 12 | (uint32_t)(in[2] & 0x3F) << 6 | (uint32_t)(in[3] & 0x3F);
}

/* Whether `at` stands between the halves of a character of four bytes. */
static inline int dotgram_utf8_between_halves(const char *text, size_t length, size_t at)
{
	return at >= 2 && at < length && ((unsigned char)text[at] & 0xC0) == 0x80 && dotgram_utf8_pair((const unsigned char *)text + at - 2, length - at + 2) != 0;
}

/* Where the character that holds `at` begins, as a position is reported outward: two bytes before a
   place between halves, `at` itself anywhere else. */
static inline size_t dotgram_utf8_character_start(const char *text, size_t length, size_t at)
{
	return dotgram_utf8_between_halves(text, length, at) ? at - 2 : at;
}

/* The decode step: the element at `at`, its unit in *unit and how many bytes it takes; 0 where the
   text is ill-formed there. A character of one to three bytes is its unit; a character of four bytes
   gives its high half where it begins and its low half between its halves, two bytes each. */
static inline uint32_t dotgram_utf8_step(const char *text, size_t length, size_t at, uint32_t *unit)
{
	const unsigned char *in   = (const unsigned char *)text + at;
	size_t               left = length - at;
	uint32_t             lead = in[0];

	if (lead < 0x80)
	{
		*unit = lead;
		return 1;
	}

	if (lead < 0xC2)
	{
		if (lead < 0xC0 && dotgram_utf8_between_halves(text, length, at))
		{
			*unit = 0xDC00 | (dotgram_utf8_pair(in - 2, left + 2) & 0x3FF);
			return 2;
		}

		return 0;
	}

	if (lead < 0xE0)
	{
		if (left < 2 || (in[1] & 0xC0) != 0x80)
			return 0;

		*unit = (lead & 0x1F) << 6 | (uint32_t)(in[1] & 0x3F);
		return 2;
	}

	/* The second byte of a longer form is narrowed where the shortest form or a surrogate would begin. */
	uint32_t second = left < 2 ? 0 : in[1];

	if (lead < 0xF0)
	{
		uint32_t low  = lead == 0xE0 ? 0xA0 : 0x80;
		uint32_t high = lead == 0xED ? 0x9F : 0xBF;

		if (left < 3 || second < low || second > high || (in[2] & 0xC0) != 0x80)
			return 0;

		*unit = (lead & 0x0F) << 12 | (second & 0x3F) << 6 | (uint32_t)(in[2] & 0x3F);
		return 3;
	}

	uint32_t point = dotgram_utf8_pair(in, left);

	if (point == 0)
		return 0;

	*unit = 0xD800 + ((point - 0x10000) >> 10);
	return 2;
}

/* The byte at `at` where it is a character of its own, ASCII; -1 where it begins or continues a longer
   one, or is ill-formed. What a class that holds only ASCII is tested on. */
static inline int32_t dotgram_utf8_ascii(const char *text, size_t length, size_t at)
{
	uint32_t byte = (unsigned char)text[at];

	(void)length;

	return byte < 0x80 ? (int32_t)byte : -1;
}

/* Whether the text at `at` begins with a literal of `size` bytes. */
static inline int dotgram_utf8_starts(const char *text, size_t length, size_t at, const char *literal, size_t size)
{
	return size <= length - at && memcmp(text + at, literal, size) == 0;
}

/* Whether the characters of four bytes at `one` and `other` share their high half: the same lead and
   second byte, and the same top two bits of the third (the code point's bits 10 and 11). */
static inline int dotgram_utf8_same_high_half(const unsigned char *one, const unsigned char *other)
{
	return one[0] == other[0] && one[1] == other[1] && ((one[2] ^ other[2]) & 0x30) == 0;
}

/* How many bytes of a literal the text at `at` agrees with: the whole of it where it matches, otherwise
   up to the start of the character where they part, never into it; or, where they part inside a
   character of four bytes whose high halves are the same, up to the place between its halves. A
   position the C# parser has: it counts the units that agree. */
static inline size_t dotgram_utf8_agree(const char *text, size_t length, size_t at, const char *literal, size_t size)
{
	size_t agreed = 0;

	while (agreed < size && at + agreed < length && text[at + agreed] == literal[agreed])
		agreed++;

	if (agreed == size)
		return size;

	size_t start = agreed;

	while (start > 0 && ((unsigned char)literal[start] & 0xC0) == 0x80)
		start--;

	const unsigned char *in = (const unsigned char *)text + at + start;

	if ((unsigned char)literal[start] >= 0xF0 && agreed >= start + 2 && dotgram_utf8_pair(in, length - at - start) != 0 &&
		dotgram_utf8_same_high_half(in, (const unsigned char *)literal + start))
		return start + 2;

	return start;
}

/* How many bytes the character a well-formed lead byte begins takes. */
static inline size_t dotgram_utf8_width(char lead)
{
	uint32_t byte = (unsigned char)lead;

	return byte < 0x80 ? 1 : byte < 0xE0 ? 2 : byte < 0xF0 ? 3 : 4;
}

/* How many units of a literal the text at `at` agrees with, a character at a time: one, two and three
   are the literal as the three spellings each of its characters may be read in (for a literal that
   ignores case, the generator says which, and they may differ in length; otherwise the literal three
   times), and the text agrees with a character where it begins with any of them. A character of four
   bytes is two units: where only its high half agrees, one, and the reading stands between the halves.
   A half the literal holds without its pair, in generalized UTF-8, is read by the decode step. The bytes
   the agreeing units took, in *taken: where the result is `units`, the literal was matched and *taken
   is how far. */
static inline size_t dotgram_utf8_agree_folded(
	const char *text, size_t length, size_t at, const char *one, const char *two, const char *three, size_t units, size_t *taken)
{
	size_t agreed = 0;
	size_t read   = 0;

	while (agreed < units)
	{
		const unsigned char *spelled = (const unsigned char *)one;
		size_t               place   = at + read;

		/* A half without its pair: the same in every spelling, as a surrogate has no case. */
		if (spelled[0] == 0xED && spelled[1] >= 0xA0)
		{
			uint32_t unit  = 0;
			uint32_t width = place < length ? dotgram_utf8_step(text, length, place, &unit) : 0;

			if (width == 0 || unit != (0xD000 | (uint32_t)(spelled[1] & 0x3F) << 6 | (uint32_t)(spelled[2] & 0x3F)))
				break;

			read  += width;
			one   += 3;
			two   += 3;
			three += 3;
			agreed++;
			continue;
		}

		size_t first  = dotgram_utf8_width(*one);
		size_t second = dotgram_utf8_width(*two);
		size_t third  = dotgram_utf8_width(*three);

		if (dotgram_utf8_starts(text, length, place, one, first))
			read += first;
		else if (dotgram_utf8_starts(text, length, place, two, second))
			read += second;
		else if (dotgram_utf8_starts(text, length, place, three, third))
			read += third;
		else
		{
			/* A pair whose high half agrees: one unit, and the reading between the halves. */
			if (first == 4 && place < length && dotgram_utf8_pair((const unsigned char *)text + place, length - place) != 0 &&
				dotgram_utf8_same_high_half((const unsigned char *)text + place, spelled))
			{
				read += 2;
				agreed++;
			}

			break;
		}

		agreed += first == 4 ? 2 : 1;
		one    += first;
		two    += second;
		three  += third;
	}

	*taken = read;

	return agreed;
}

/* Whether the text at `at` holds the same units as the text between `from` and `from + size`, which is
   in front of it (a reference to a bound text): byte for byte, unless the bound text begins or ends
   between halves, where its halves are compared unit to unit. */
static inline int dotgram_utf8_same(const char *text, size_t length, size_t from, size_t at, size_t size)
{
	if (at > length || size > length - at)
		return 0;

	if (!dotgram_utf8_between_halves(text, length, from) && !dotgram_utf8_between_halves(text, length, from + size))
		return memcmp(text + from, text + at, size) == 0;

	for (size_t read = 0; read < size;)
	{
		uint32_t one   = 0;
		uint32_t other = 0;
		uint32_t width = dotgram_utf8_step(text, length, from + read, &one);

		if (width == 0 || dotgram_utf8_step(text, length, at + read, &other) != width || one != other)
			return 0;

		read += width;
	}

	return 1;
}

#ifdef __cplusplus
}
#endif

#endif
