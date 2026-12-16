using System.Text;
using Tailnote.Core;

namespace Tailnote.Core.Tests;

public class NoteFileTests
{
    [Fact]
    public void UnchangedNoteRoundTripsByteForByte()
    {
        var texts = new[]
        {
            "---\ncolor: blue\ntags: [launcher, release]\npinned: true\ncreated: 2026-12-15T22:30:00Z\n---\nBody text…\n",
            "---\r\ncolor: red\r\nweird line without colon\r\n---\r\nWindows body\r\n\r\nmore\r\n",
            "no front matter at all\n---\nnot: meta\n",
            "---\nnot closed\nbody\n",
            "---\nx: 1\n---",
            "",
            "   ---\nindented: no\n---\n",
        };
        foreach (var t in texts)
            Assert.Equal(t, NoteFile.Parse(t).ToText());
    }

    [Fact]
    public void ReadsKnownKeys()
    {
        var nf = NoteFile.Parse("---\ncolor: Blue\ntags: [launcher, \"work/release\", bad tag!]\npinned: true\ncreated: 2026-12-15T22:30:00Z\n---\nhi");
        Assert.Equal("blue", nf.Color);
        Assert.Equal(new[] { "launcher", "work/release" }, nf.Tags);
        Assert.True(nf.Pinned);
        Assert.Equal(new DateTime(2026, 12, 15, 22, 30, 0, DateTimeKind.Utc), nf.Created);
        Assert.Equal("hi", nf.Body);
    }

    [Fact]
    public void ChangingMetadataKeepsUnknownKeysOrderAndBody()
    {
        var body = "# Title\r\n\r\nSome *body* with trailing spaces   \n\n\n- [ ] task\n";
        var text = "---\naliases: [x, y]\ncolor: blue\nmystery: {a: 1}\ntags: [one]\n---\n" + body;
        var nf = NoteFile.Parse(text);
        nf.Color = "green";
        nf.Tags = new List<string> { "one", "two" };
        nf.Pinned = true;
        var outText = nf.ToText();
        Assert.Equal("---\naliases: [x, y]\ncolor: green\nmystery: {a: 1}\ntags: [one, two]\npinned: true\n---\n" + body, outText);
        Assert.EndsWith(body, outText, StringComparison.Ordinal);
    }

    [Fact]
    public void BlockIsRemovedWhenNoMetadataIsLeft()
    {
        var nf = NoteFile.Parse("---\ncolor: blue\npinned: true\n---\nBody\n");
        nf.Color = null;
        nf.Pinned = false;
        Assert.Equal("Body\n", nf.ToText());
        Assert.False(nf.HasFrontMatter && nf.HeaderText().Length > 0);
    }

    [Fact]
    public void UnknownKeysAloneKeepTheBlock()
    {
        var nf = NoteFile.Parse("---\ncolor: blue\nfoo: bar\n---\nBody");
        nf.Color = null;
        Assert.Equal("---\nfoo: bar\n---\nBody", nf.ToText());
    }

    [Fact]
    public void AddingMetadataToAPlainNoteAddsABlock()
    {
        var nf = NoteFile.Parse("Just text\n");
        nf.Tags = new List<string> { "a", "A", "b" }; // tags compare case-insensitively
        Assert.Equal("---\ntags: [a, b]\n---\nJust text\n", nf.ToText());
    }

    [Fact]
    public void QuotedScalarsAreUnquoted()
    {
        var nf = NoteFile.Parse("---\ncolor: \"teal\"\n---\n");
        Assert.Equal("teal", nf.Color);
        var nf2 = NoteFile.Parse("---\ncolor: magenta\n---\n");
        Assert.Null(nf2.Color);
    }

    [Fact]
    public void BodyEditPreservesHeaderBytes()
    {
        var text = "---\r\ncolor: red\r\nunknown:   spaced  \r\n---\r\nold";
        var nf = NoteFile.Parse(text);
        nf.Body = "new body\n";
        Assert.Equal("---\r\ncolor: red\r\nunknown:   spaced  \r\n---\r\nnew body\n", nf.ToText());
        Assert.Equal(Encoding.UTF8.GetBytes(nf.ToText()), nf.ToBytes());
    }
}
