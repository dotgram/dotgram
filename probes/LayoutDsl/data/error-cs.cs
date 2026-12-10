using System.Diagnostics.CodeAnalysis;

namespace Demo;

// Two mistakes a build-time check reports on the character of this file: a name that is not a
// member (with the nearest one), and a boundary one column off.
public sealed class NoteView
{
	Label l = new();
	Text text = new();
	Label hint = new();
	Component component = new();

	public void Build()
	{
		component.Layout = """
			l < | tetx <>
			""";
	}

	public void BuildTwoRows()
	{
		component.Layout = """
			l <   | text <>
			hint < | 
			""";
	}
}
