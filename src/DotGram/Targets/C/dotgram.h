/* What every C parser dotgram writes answers with: the match a publication returns and the sentence
   a refusal is said in, the arena a reading builds its values in, and the input, read as UTF-16
   code units whichever encoding it came in. Hand-written, once for every grammar; the generator
   writes it beside the parsers it prints. A C++ program includes this header as it is.

   The text unit. A grammar's elements are UTF-16 code units in every target (docs/syntax.md,
   character classes: a character outside the Basic Multilingual Plane is two units), so a parser
   reads char16_t, and what it accepts is what the C# parser accepts, unit for unit. A program that
   holds UTF-8 calls a publication's _utf8 form: the text is checked and turned into UTF-16 once, in
   the reading's arena, and every position the match gives is a byte offset into the UTF-8 it was
   given. Ill-formed UTF-8 is refused at the first ill-formed byte the reading reaches: this form
   checks the whole text before the parser reads it, so that is the first in the text; a reading
   that decodes as it goes would refuse at the first it comes to.

   Ownership. A match owns its arena, and the arena holds everything the reading made: the value
   and all it points to, the UTF-16 copy of a UTF-8 input, the sentence of a refusal. One call,
   dotgram_match_free, releases all of it; nothing a match hands out outlives it. The input itself
   is the caller's and is not kept: a value that wants text copies it into the arena.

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

/* The input a parser reads: UTF-16 code units, lone surrogates included, as the C# parser reads a string. */
typedef struct dotgram_text
{
	const char16_t *units;
	size_t          length;
} dotgram_text;

/* UTF-8 turned into UTF-16 in the arena. 1 where it is well-formed (RFC 3629: no overlong form, no
   surrogate, nothing past U+10FFFF); 0 where it is not, with *bad the byte offset where it stops
   being so (always below length), or where there is no memory, with *bad set to SIZE_MAX. */
int dotgram_text_from_utf8(dotgram_arena *arena, const char *bytes, size_t length, dotgram_text *text, size_t *bad);

/* How many bytes the first `position` units of a text take in UTF-8: a position given back to a
   caller that read UTF-8. A position between the halves of a surrogate pair is where the pair's four
   bytes begin; a lone surrogate, which no well-formed UTF-8 holds, counts three. */
size_t dotgram_utf8_offset(const dotgram_text *text, size_t position);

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

#ifdef __cplusplus
}
#endif

#endif
