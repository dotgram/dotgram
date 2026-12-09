using System.Text;

namespace LayoutProbe;

/// <summary>
/// <c>tabs = n</c>: the text a parser reads is the source with every tab spread into the spaces up to its
/// tab stop, and what a capture says is the source's own text again.
/// </summary>
/// <remarks>
/// A column is then a character, and a container's prefix that ends inside a tab ends between two of its
/// spaces. Going back, a tab that was read whole is a tab, and one a prefix cut is the spaces left of it:
/// what CommonMark asks of a tab a block quote marker or a list item's indentation took part of.
/// </remarks>
public sealed class Shadow
{
	public readonly string Source;
	public readonly string Text;

	/// <summary>Each tab: where its spaces begin in <see cref="Text"/>, how many they are, and where it is in <see cref="Source"/>.</summary>
	readonly int[] _at, _wide, _from;

	public Shadow(string source, int tab)
	{
		Source = source;

		if (tab <= 0 || source.IndexOf('\t') < 0)
		{
			Text  = source;
			_at   = [];
			_wide = [];
			_from = [];

			return;
		}

		var text   = new StringBuilder(source.Length + 16);
		var at     = new List<int>();
		var wide   = new List<int>();
		var from   = new List<int>();
		var column = 0;

		for (var index = 0; index < source.Length; index++)
		{
			var one = source[index];

			if (one == '\t')
			{
				var width = tab - column % tab;

				at.Add(text.Length);
				wide.Add(width);
				from.Add(index);
				text.Append(' ', width);

				column += width;
			}
			else
			{
				text.Append(one);

				column = one is '\n' or '\r' ? 0 : column + 1;
			}
		}

		Text  = text.ToString();
		_at   = [.. at];
		_wide = [.. wide];
		_from = [.. from];
	}

	/// <summary>The source's text for a stretch of what was read.</summary>
	public string Said(int start, int length)
	{
		if (_at.Length == 0)
			return Source.Substring(start, length);

		var end   = start + length;
		var index = Array.BinarySearch(_at, start);

		// The first tab that ends after `start`.
		if (index < 0)
		{
			index = ~index;

			if (index > 0 && _at[index - 1] + _wide[index - 1] > start)
				index--;
		}

		if (index >= _at.Length || _at[index] >= end)
			return Source.Substring(SourceOf(start, index), length);

		var said = new StringBuilder(length);
		var read = start;

		for (; index < _at.Length && _at[index] < end; index++)
		{
			var tabStart = _at[index];
			var tabEnd   = tabStart + _wide[index];

			if (tabStart > read)
				said.Append(Source, SourceOf(read, index), tabStart - read);

			var cutStart = Math.Max(read, tabStart);
			var cutEnd   = Math.Min(end, tabEnd);

			// Read whole it is the tab; a part of it is that many spaces.
			if (cutStart == tabStart && cutEnd == tabEnd)
				said.Append('\t');
			else
				said.Append(' ', cutEnd - cutStart);

			read = cutEnd;
		}

		if (read < end)
			said.Append(Source, SourceOf(read, index), end - read);

		return said.ToString();
	}

	/// <summary>Where a place that is in no tab is in the source, given the first tab that ends after it.</summary>
	int SourceOf(int position, int next)
	{
		if (next == 0)
			return position;

		var before = next - 1;

		return _from[before] + 1 + (position - (_at[before] + _wide[before]));
	}
}
