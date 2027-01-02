---
name: dotgram-markdown
description: Read Markdown (CommonMark, optionally the GitHub extensions) into a tree and write safe HTML or plain text from it with DotGram.Markdown — MarkdownDocument.Parse, MarkdownOptions.GitHubFlavored, ToHtml, ToPlainText, Walk, and HtmlRenderer with its per-node methods, AddAttributes and IsUrlAllowed. Use when a project references the DotGram.Markdown package, or when asked to render user or agent written Markdown on a .NET server without letting it run script. Not a Markdown writer, not an HTML sanitizer, and not open to new syntax at run time.
---

<!-- Draft: to be completed before the first package. -->

# DotGram.Markdown

A text is read into an immutable tree, and the tree is written as HTML or plain text. Everything
public is in the `DotGram.Markdown` namespace.

The [README][readme] is the overview. This is the order to decide things in, and the mistakes that are
easy to make.

[readme]: https://github.com/dotgram/dotgram/tree/main/src/DotGram.Markdown

## 1. Parse once, render as often as needed

```csharp
using System;

using DotGram.Markdown;

var document = MarkdownDocument.Parse(text, MarkdownOptions.GitHubFlavored);

var html  = document.ToHtml();
var plain = document.ToPlainText();
```

- No text is malformed Markdown, so there is no `TryParse` and no `FormatException`.
- Without options the text is read as CommonMark. Extensions change what a text means (pipes become a
  table), so turn on only what the host wants. `GitHubFlavored` may grow in a later version; set the
  properties of `MarkdownOptions` yourself for a fixed set.
- The tree is immutable and may be shared and cached. A cache key needs the text, the options, the
  package version and the host's own rendering rules.
- Every node has `Start`, `Length` and `End`, in UTF-16 code units of the string passed to `Parse`.

## 2. Handle hostile text

```csharp
string html;

try
{
    html = MarkdownDocument.Parse(text, options).ToHtml();
}
catch (InsufficientExecutionStackException)
{
    html = "<pre>" + WebUtility.HtmlEncode(text) + "</pre>";   // the source, escaped
}
```

## 3. Keep the safe defaults

- Raw HTML is escaped (`RawHtml.Escape`). Use `RawHtml.PassThrough` only for text the host trusts.
- `javascript:`, `vbscript:`, `file:` and `data:` addresses are refused (`data:` PNG, GIF, JPEG and
  WebP images are allowed); a refused link keeps its text without the link. It is a deny-list. For an
  allow-list override `IsUrlAllowed`.
- `SoftBreaksAsLineBreaks = true` turns a line break in the source into `<br />`.

## 4. Change the HTML through the renderer

Subclass `HtmlRenderer`. Each kind of node has a `Write…` method (`WriteHeading`, `WriteLink`,
`WriteCodeBlock` and so on), called on entering and leaving a node with children and once for a leaf.
`AddAttributes` adds attributes to an element; `IsUrlAllowed` decides what an address may lead to.

```csharp
class PageRenderer : HtmlRenderer
{
    protected override void AddAttributes(MarkdownNode node, HtmlAttributes attributes)
    {
        if (node is Heading heading)
            attributes.Set("id", "user-content-" + HeadingId(heading.ToPlainText()));

        base.AddAttributes(node, attributes);
    }

    protected override bool IsUrlAllowed(MarkdownNode node, string url)
    {
        if (node is Image)
            return url.StartsWith("https:", StringComparison.OrdinalIgnoreCase);

        return base.IsUrlAllowed(node, url);
    }
}
```

- `HeadingId` is the host's own: repeated headings need a numbered suffix. Prefix ids taken from user
  text, as above, so that they cannot shadow names the page's scripts read.
- Write through `Html`: `Write` for constant markup only, `WriteEscaped` for text, `WriteUrl` for
  addresses. Never join user text into a string of HTML.
- In `WriteLink` and `WriteImage`, ask `IsUrlAllowedHere(node)` for the decision already made; do not
  call `IsUrlAllowed` again.
- **One renderer, one render.** A second `Render` throws. Never register a renderer as a singleton;
  register a factory.

## 5. Walk, do not recurse

`node.Walk()` yields each node and its descendants in document order as `WalkEvent` (`Node`,
`Entering`). Recursion of your own over `Children` can overflow the stack on nested emphasis.

## 6. Mistakes worth avoiding

- Rendering untrusted text with `RawHtml.PassThrough`.
- Reusing a renderer, or sharing one between requests.
- Treating the deny-list as a policy for what may be linked to.
- Caching HTML by text alone.
