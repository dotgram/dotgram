using System.Diagnostics.CodeAnalysis;

namespace Demo;

// The owner's third example: a layout in a C# string. The names in the picture are this class's
// fields, and a check at build time says so for each one, on the character.
public sealed class NoteView
{
	Label l = new();
	Text text = new();
	Component component = new();

	public void Build()
	{
		component.Layout = """
			l < | text <>
			""";
	}
}

// The same with [StringSyntax("layout")] on a property: the extension colours it, the check reads it.
public sealed class ExplorerView
{
	Tree tree = new();
	Toolbar bar = new();
	Editor editor = new();
	StatusLine status = new();

	[StringSyntax("layout")]
	public string Layout { get; } = """
		bar <>
		-----------------------
		tree < 200..400 : editor <>
		                : <>
		-----------------------
		status <>
		""";
}
