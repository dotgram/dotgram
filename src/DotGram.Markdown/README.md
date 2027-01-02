<!--
  Agents: the skill for this package is skills/dotgram-markdown/SKILL.md in the package
  directory — how to call it, what is safe by default and what the host still owns. Read it before
  writing code against the package.
-->
<!-- Draft: to be completed before the first package. -->

# DotGram.Markdown

A CommonMark parser for .NET that reads text into a tree and writes HTML from it, safe for text
you did not write: raw HTML is shown as text and script-carrying addresses are refused.

```csharp
using System;

using DotGram.Markdown;

var html = MarkdownDocument.Parse("# Hello, *world*").ToHtml();
```

The default is [CommonMark 0.31.2](https://spec.commonmark.org/0.31.2/). The GitHub extensions are
off until asked for, each by its own property of `MarkdownOptions`, or all at once:

```csharp
var document = MarkdownDocument.Parse(text, MarkdownOptions.GitHubFlavored);

var html   = document.ToHtml();          // HTML with the default renderer
var search = document.ToPlainText();     // the words alone, for a search index
```

`GitHubFlavored` may grow as extensions are added; a host that wants a fixed set sets the
properties itself.

Conformance: _to be filled in (CommonMark examples and GitHub extension examples passed, and what is
not read yet)._

## Safe by default

- Raw HTML is escaped, so it is read, not run. `new HtmlRenderer { RawHtml = RawHtml.PassThrough }`
  passes it through, for text you trust.
- Links and images whose address is `javascript:`, `vbscript:`, `file:` or `data:` (other than PNG,
  GIF, JPEG and WebP images) are written without the link; the address is read as a browser would
  read it. This is a list of refused schemes, not of allowed ones: override `IsUrlAllowed` for a
  stricter rule.
- Hostile, deeply nested input may make `Parse` throw. Catch it and show the source escaped.

## Your own HTML

`HtmlRenderer` has one method for each kind of node, and hooks for attributes and addresses. A host
that opens every link in a new tab:

```csharp
class PageRenderer : HtmlRenderer
{
    protected override void AddAttributes(MarkdownNode node, HtmlAttributes attributes)
    {
        if (node is Link)
        {
            attributes.Set("target", "_blank");
            attributes.Set("rel", "noopener noreferrer");
        }

        base.AddAttributes(node, attributes);
    }
}

var html = new PageRenderer().Render(MarkdownDocument.Parse(text));
```

A renderer renders one document, once: make a new one for each render, and never register one as a
shared service. To look through a tree, use `Walk()` rather than recursing over `Children`: emphasis
may nest as deep as the text is long.

## Licence

MIT. The packaged notices (`THIRD-PARTY-NOTICES.txt`) name the third-party data the library
carries.
