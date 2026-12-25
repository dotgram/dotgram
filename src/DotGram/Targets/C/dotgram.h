/* What every C parser dotgram writes answers with: the match a publication returns and the sentence
   a refusal is said in, the arena a reading builds its values in, the input and what reads it.
   Hand-written, once for every grammar; the generator writes it beside the parsers it prints. A C++
   program includes this header as it is.

   The input. A parser reads UTF-16 code units, char16_t: a grammar's elements are UTF-16 units in
   every target (docs/syntax.md, character classes: a character outside the Basic Multilingual Plane
   is two units, its halves), so that what a parser accepts is what the C# parser accepts, unit for
   unit, and every position inside the reading is a unit.

   A publication has two forms. Its _utf16 form reads the caller's units where they lie; every
   position it gives is in units. Its _utf8 form turns the caller's bytes into UTF-16 once, on entry,
   in the reading's arena (ASCII sixteen bytes at a time where the compiler targets SSE2, eight elsewhere), reads that, and
   gives every position back once, at the end of the call, as a byte offset into the caller's bytes:
   a place between the halves of a character of four bytes is where its bytes begin. The copy takes
   two bytes for every byte of input while the match lives. A byte order mark is not skipped: it is
   the character U+FEFF, as it is in a C# string that begins with one, and the parser answers as the
   C# parser answers over that string.

   Text that is not well-formed is the caller's choice (dotgram_options): refused, the default, or each
   ill-formed part read as U+FFFD. The _utf8 form always makes the copy with each maximal ill-formed
   part one U+FFFD, as .NET's UTF8Encoding replaces it, and reads that; replacing, its answer stands.
   Refusing, ill-formed UTF-8 is answered at its first ill-formed byte, unless the grammar refuses in
   front of it: a refusal at a place before that byte's U+FFFD stands, as the C# parser's over the text
   replaced, and every other answer is "Input is not UTF-8." at the byte. So a matched text is
   well-formed in every byte. For the _utf16 form ill-formed text is a lone surrogate: refusing, it is
   answered at the first in the text, before the reading; replacing, the units are copied into the
   arena with each lone surrogate U+FFFD, a unit for a unit, and only where there is one.

   What actions see. A value's text is a slice of UTF-16 units, a dotgram_text: for the _utf16 form
   into the caller's units, good while the call lasts; for the _utf8 form into the arena's copy. Text
   to be kept as UTF-8 is copied into the arena by dotgram_text_from_utf16, so that a match needs
   nothing of the input once the call has returned. A slice may begin or end between the halves of
   a character of four bytes, as a grammar's element is a unit.

   Ownership. A match owns its arena, and the arena holds everything the reading made: the value and
   all it points to, the UTF-16 copy of a UTF-8 input or a well-formed one of a UTF-16 input, the
   sentence of a refusal. One call, dotgram_match_free, releases all of it; nothing a match hands out
   outlives it. The input itself is the caller's and is not kept.

   Threads. A match may be read from several threads at once, error and message included: they are
   built by the first thread that asks and published atomically, so the getters take a pointer that
   is not const only because of that first build. Distinct matches share nothing. Freeing a match
   while another thread reads it is the caller's to prevent, as with any object.

   C11 with its atomics (<stdatomic.h>, in dotgram.c only); no compiler extension in this header. */

#ifndef DOTGRAM_H
#define DOTGRAM_H

#include <stddef.h>
#include <stdint.h>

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

/* The input a parser reads, and a value's text: UTF-16 code units and how many. Not terminated: a NUL
   is a character like any other. */
typedef struct dotgram_text
{
	const char16_t *units;
	size_t          length;
} dotgram_text;

/* What a publication does with text that is not well-formed. */
typedef enum dotgram_ill_formed
{
	DOTGRAM_ILL_FORMED_STRICT  = 0, /* answered NO_MATCH where it stops being so */
	DOTGRAM_ILL_FORMED_REPLACE = 1  /* read with each ill-formed part as U+FFFD */
} dotgram_ill_formed;

/* What a caller may ask of a publication, every call; NULL, or all of it zero, asks for the defaults. */
typedef struct dotgram_options
{
	dotgram_ill_formed ill_formed;
} dotgram_options;

/* A value's text as UTF-8: a copy in the arena with a NUL after it, its length in bytes in *size. A lone
   surrogate (a slice that begins or ends between the halves of a pair holds one) is U+FFFD. NULL where
   there is no memory, as for a length above SIZE_MAX / 3 units, whose UTF-8 a size_t could not measure. */
const char *dotgram_text_from_utf16(dotgram_arena *arena, const char16_t *units, size_t length, size_t *size);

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

/* Not for calling by hand: what the generator's parsers are printed against, which may change with
   any version. */

/* The marks an expected item may carry: a rule's own words (`on fail "…"`), a guard that said no
   (with OWN_WORDS too where the guard has its own), the mark of a list cut at its cap. */
enum
{
	DOTGRAM_INTERNAL_ITEM_OWN_WORDS = 1,
	DOTGRAM_INTERNAL_ITEM_GUARD     = 2,
	DOTGRAM_INTERNAL_ITEM_CUT       = 4
};

/* One thing a refusal can say was expected, in UTF-8, as the C# parser's tables hold it. */
typedef struct dotgram_internal_item
{
	const char *text;
	uint32_t    length;
	uint32_t    marks;
} dotgram_internal_item;

/* A set of them: what one place in the grammar expects. A parser prints its sets as a table. */
typedef struct dotgram_internal_set
{
	const dotgram_internal_item *items;
	uint32_t                     count;
} dotgram_internal_set;

/* The number a reading records for the mark of a list cut at its cap. */
#define DOTGRAM_INTERNAL_CUT_SET (-3)

/* A success, taking the arena. NULL where there is no memory; the arena is freed then. */
dotgram_match *dotgram_internal_match_success(dotgram_arena *arena, void *value, size_t position, size_t length);

/* What these trust, being called by printed parsers only: the table of sets and the rule outlive the
   match (they are the printed parser's own constants), every number said is in the table or is
   DOTGRAM_INTERNAL_CUT_SET, and the rule is not NULL. Nothing here checks it.

   A refusal as the reading recorded it, taking the arena: where it stopped (in the caller's units),
   whether it ran out of input there, the sets said there by number in the parser's table (the
   numbers are copied; DOTGRAM_INTERNAL_CUT_SET for the mark of a cut list), and the rule a refusal
   that names nothing is said not to match (a string that outlives the match: a literal of the printed
   parser). NULL where there is no memory; the arena is freed then. */
dotgram_match *dotgram_internal_match_refused(
	dotgram_arena *arena, dotgram_outcome outcome, size_t position,
	const dotgram_internal_set *sets, const int32_t *said, size_t count, const char *rule);

/* A refusal of input that is not UTF-8, at the byte where it stops being so, taking the arena. */
dotgram_match *dotgram_internal_match_not_utf8(dotgram_arena *arena, size_t position);

/* A refusal of input that is not UTF-16, at its first lone surrogate, taking the arena. */
dotgram_match *dotgram_internal_match_not_utf16(dotgram_arena *arena, size_t position);

/* The units a _utf8 form reads: its caller's bytes turned into UTF-16, each maximal ill-formed part one
   U+FFFD, with what gives a position in them back in those bytes. */
typedef struct dotgram_internal_replaced
{
	dotgram_text  text;            /* the units, in the arena */
	size_t        source;          /* how many bytes they were made from */
	size_t        ill_formed;      /* the offset of the first ill-formed byte, or `source` where there is none */
	size_t        ill_formed_unit; /* where the U+FFFD of that byte stands in the units */
	const size_t *offsets;         /* after each replacement, a pair: the offset in the units, the offset in the bytes */
	size_t        count;           /* how many replacements */
} dotgram_internal_replaced;

/* UTF-8 (RFC 3629: no overlong form, no surrogate, nothing past U+10FFFF, no character cut short)
   turned into UTF-16 in the arena, ill-formed parts replaced. 1, or 0 where there is no memory. */
int dotgram_internal_convert_utf8_to_utf16(dotgram_arena *arena, const char *bytes, size_t length, dotgram_internal_replaced *replaced);

/* A position in the units, in the bytes they were made from: where the character that holds it
   begins, so a place between the halves of a pair is where its four bytes begin. At once where every
   byte made one unit or where the position is the end; otherwise a walk from the last replacement in
   front of it. */
size_t dotgram_internal_replaced_source_offset(const dotgram_internal_replaced *replaced, size_t position);

/* Where UTF-16 stops being well-formed: the offset of its first lone surrogate, or length where it
   has none. */
size_t dotgram_internal_utf16_validate(const char16_t *units, size_t length);

/* A copy of UTF-16 in the arena with each lone surrogate U+FFFD; NULL where there is no memory. */
const char16_t *dotgram_internal_utf16_to_well_formed(dotgram_arena *arena, const char16_t *units, size_t length);

#ifdef __cplusplus
}
#endif

#endif
