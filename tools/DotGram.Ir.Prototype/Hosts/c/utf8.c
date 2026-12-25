/* The product runtime's conversion of UTF-8 alone, over texts the caller makes up: the units it makes,
   where it says the text stops being well-formed and every position in the units given back in bytes,
   for TargetRuntimeTests to hold to .NET's decoders.

     utf8 <batch>

   A batch is a count, then for each text its length in bytes and its bytes, little-endian. Of each
   text: C the offset of the first ill-formed byte and the unit its U+FFFD stands at; U the units, in
   hex, four digits each; M every position in the units, from 0 to their end, in the text's bytes. A
   line "." ends the text. */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "dotgram.h"

int main(int argc, char **argv)
{
	if (argc != 2)
		return 2;

	FILE *file = fopen(argv[1], "rb");

	if (file == NULL)
		return 2;

	fseek(file, 0, SEEK_END);

	long           size  = ftell(file);
	unsigned char *batch = malloc((size_t)size);

	fseek(file, 0, SEEK_SET);

	if (batch == NULL || fread(batch, 1, (size_t)size, file) != (size_t)size)
		return 2;

	fclose(file);

	int32_t        count;
	unsigned char *at = batch + 4;

	memcpy(&count, batch, 4);

	for (int32_t i = 0; i < count; i++)
	{
		int32_t length;

		memcpy(&length, at, 4);
		at += 4;

		/* Each text in a block of its own length, so that the sanitizer sees a read past it. */
		char *text = malloc((size_t)(length > 0 ? length : 1));

		if (text == NULL)
			return 3;

		memcpy(text, at, (size_t)length);
		at += length;

		dotgram_arena            *arena = dotgram_arena_new();
		dotgram_internal_replaced replaced;

		if (arena == NULL || !dotgram_internal_convert_utf8_to_utf16(arena, text, (size_t)length, &replaced))
			return 3;

		printf("C %zu %zu\nU ", replaced.ill_formed, replaced.ill_formed_unit);

		for (size_t j = 0; j < replaced.text.length; j++)
			printf("%04x", (unsigned)replaced.text.units[j]);

		printf("\nM");

		for (size_t j = 0; j <= replaced.text.length; j++)
			printf(" %zu", dotgram_internal_replaced_source_offset(&replaced, j));

		printf("\n.\n");

		dotgram_arena_free(arena);
		free(text);
	}

	free(batch);

	return 0;
}
