using System.IO;
using System.Linq;

using DotGram.Examples.Formats;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The documents under <c>tests/Corpus/Xml</c> are accepted by the XML example: an accepted corpus for the grammar
/// whose refusal series are in <c>RefusalLadders</c>, since the XML files found elsewhere in the repository are all
/// in a dialect the example does not read.
/// </summary>
public sealed class XmlCorpusTests
{
	[Fact]
	public void Every_document_of_the_corpus_is_accepted()
	{
		var directory = Path.Combine(SourceRoot.Directory, "tests", "Corpus", "Xml");
		var files     = Directory.GetFiles(directory, "*.xml").OrderBy(static one => one, System.StringComparer.Ordinal).ToList();

		Assert.True(files.Count >= 50, $"{files.Count} documents, fifty at least are expected.");

		var refused = files.Where(static file => !XmlParser.TryParseXml(File.ReadAllText(file)).IsSuccess).Select(Path.GetFileName).ToList();

		Assert.True(refused.Count == 0, "Refused: " + string.Join(", ", refused));
	}
}
